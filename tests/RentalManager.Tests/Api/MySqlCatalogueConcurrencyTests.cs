using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Six drafts of one unit each are confirmed while stock is lowered from 2 to 1, all at
/// the same moment. Confirm locks the equipment row; lowering stock must take the same
/// lock, or it can read the bookings before a confirm commits and then save a stock
/// below them. Whatever order the requests run in, the item must end up with no more
/// units booked than it has, and no request may fail with 500. Every MySQL test class
/// shares one database, so the test makes its own item and customer and afterwards
/// cancels its reservations and retires the item.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlCatalogueConcurrencyTests(MySqlApiFactory factory)
{
    private static readonly DateTime From = new(2028, 6, 12, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2028, 6, 15, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task LoweringStockWhileConfirmingNeverLeavesMoreBookedThanInStock()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var name = $"Stock race item {Guid.NewGuid():N}";
        var equipmentId = await CreateEquipmentAsync(client, name, stock: 2);
        var customerId = await CreateCustomerAsync(client);
        var drafts = new List<int>();

        try
        {
            for (var index = 0; index < 6; index++)
            {
                drafts.Add(await CreateDraftAsync(client, customerId, equipmentId));
            }

            var requests = drafts
                .Select(id => client.PostAsync($"/api/reservations/{id}/confirm", null))
                .Append(client.PutAsJsonAsync(
                    $"/api/equipment/{equipmentId}",
                    new UpdateEquipmentRequest(name, 50.00m, null, Stock: 1)));

            var responses = await Task.WhenAll(requests);

            Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);
            Assert.All(responses, x => Assert.Contains(
                x.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));

            var availability = await client.GetFromJsonAsync<AvailabilityResultDto>(
                $"/api/reservations/availability?from={From:O}&to={To:O}");
            Assert.NotNull(availability);
            var item = availability.Items.Single(x => x.EquipmentId == equipmentId);
            Assert.True(item.Booked <= item.Stock, $"{item.Booked} unit(s) booked but stock is {item.Stock}.");
        }
        finally
        {
            foreach (var id in drafts)
            {
                await client.PostAsync($"/api/reservations/{id}/cancel", null);
            }

            await client.PatchAsJsonAsync(
                $"/api/equipment/{equipmentId}/status", new UpdateEquipmentStatusRequest("Retired"));
        }
    }

    [Fact]
    public async Task AStaleStockChangeCannotLowerStockBelowBookingsCommittedMeanwhile()
    {
        // Deterministic: another transaction (a raw connection) raises the stock from 1 to 5
        // and books 4 units, and has not committed when the PUT reads the item. The PUT asks
        // for 2, which looks like a raise from the stock it read. It must wait for that
        // transaction and then refuse, instead of writing 2 over 5 with 4 units booked.
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var name = $"Stale stock item {Guid.NewGuid():N}";
        var equipmentId = await CreateEquipmentAsync(client, name, stock: 1);
        var customerId = await CreateCustomerAsync(client);
        var from = new DateTime(2028, 8, 7, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(3);
        int? reservationId = null;

        try
        {
            await using var other = new MySqlConnection(ConnectionString());
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();

            await ExecuteAsync(other, transaction,
                "UPDATE equipment_items SET Stock = 5 WHERE Id = @equipment", ("@equipment", equipmentId));
            await ExecuteAsync(other, transaction,
                "INSERT INTO reservations (Reference, CustomerId, `From`, `To`, Status) VALUES (@reference, @customer, @from, @to, 'Confirmed')",
                ("@reference", $"R-STALE-{Guid.NewGuid():N}"[..20]), ("@customer", customerId), ("@from", from), ("@to", to));
            reservationId = Convert.ToInt32(await ScalarAsync(other, transaction, "SELECT LAST_INSERT_ID()"));
            await ExecuteAsync(other, transaction,
                "INSERT INTO reservation_lines (ReservationId, EquipmentId, `From`, `To`, Quantity, UnitPrice) VALUES (@reservation, @equipment, @from, @to, 4, 50.00)",
                ("@reservation", reservationId), ("@equipment", equipmentId), ("@from", from), ("@to", to));

            var put = client.PutAsJsonAsync(
                $"/api/equipment/{equipmentId}", new UpdateEquipmentRequest(name, 50.00m, null, Stock: 2));

            await Task.Delay(1500);
            Assert.False(put.IsCompleted, "The PUT should be waiting for the other transaction's row lock.");

            await transaction.CommitAsync();
            var response = await put;

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

            var availability = await client.GetFromJsonAsync<AvailabilityResultDto>(
                $"/api/reservations/availability?from={from:O}&to={to:O}");
            var item = availability!.Items.Single(x => x.EquipmentId == equipmentId);
            Assert.Equal(5, item.Stock);
            Assert.Equal(4, item.Booked);
        }
        finally
        {
            if (reservationId is not null)
            {
                await client.PostAsync($"/api/reservations/{reservationId}/cancel", null);
            }

            await client.PatchAsJsonAsync(
                $"/api/equipment/{equipmentId}/status", new UpdateEquipmentStatusRequest("Retired"));
        }
    }

    private string ConnectionString() =>
        factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("MySql")!;

    private static async Task ExecuteAsync(
        MySqlConnection connection, MySqlTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        foreach (var (parameterName, value) in parameters)
        {
            command.Parameters.AddWithValue(parameterName, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(MySqlConnection connection, MySqlTransaction transaction, string sql)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<int> CreateEquipmentAsync(HttpClient client, string name, int stock)
    {
        // Put it in the same category as seeded equipment 1, which always exists.
        var seeded = await client.GetFromJsonAsync<EquipmentDto>("/api/equipment/1");
        Assert.NotNull(seeded);

        var created = await client.PostAsJsonAsync("/api/equipment", new CreateEquipmentRequest(
            seeded.CategoryId, name, 50.00m, null, Stock: stock));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var equipment = await created.Content.ReadFromJsonAsync<EquipmentDto>();
        Assert.NotNull(equipment);

        return equipment.Id;
    }

    private static async Task<int> CreateCustomerAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/api/customers", new CreateCustomerRequest(
            "Stock race customer", $"stock-race-{Guid.NewGuid():N}@example.pl", null, null, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var customer = await created.Content.ReadFromJsonAsync<CustomerDto>();
        Assert.NotNull(customer);

        return customer.Id;
    }

    private static async Task<int> CreateDraftAsync(HttpClient client, int customerId, int equipmentId)
    {
        var created = await client.PostAsJsonAsync("/api/reservations", new CreateReservationRequest(
            customerId, From, To, null, new[] { new CreateReservationLineRequest(equipmentId, From, To, 1) }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.NotNull(reservation);

        return reservation.Id;
    }
}
