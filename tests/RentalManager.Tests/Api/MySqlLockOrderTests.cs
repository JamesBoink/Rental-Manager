using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Deterministic lock tests: another transaction, on a raw connection, holds a change that
/// is not committed yet while the API request runs, and the test decides when it commits.
/// Retiring must wait for a booking that is being committed, and the overdue sweep must
/// take its locks in the same order as the status changes (reservation row first), so a
/// complete that runs while the sweep waits is not a deadlock. Every MySQL test class
/// shares one database, so each test uses its own item and customer and cleans up.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlLockOrderTests(MySqlApiFactory factory)
{
    [Fact]
    public async Task RetiringWaitsForABookingThatIsBeingCommitted()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var equipmentId = await CreateEquipmentAsync(client);
        var customerId = await CreateCustomerAsync(client);
        var from = new DateTime(2028, 10, 2, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(3);
        int? reservationId = null;

        try
        {
            await using var other = new MySqlConnection(ConnectionString());
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();

            // The line's foreign key check holds a shared lock on the equipment row until commit.
            await ExecuteAsync(other, transaction,
                "INSERT INTO reservations (Reference, CustomerId, `From`, `To`, Status) VALUES (@reference, @customer, @from, @to, 'Confirmed')",
                ("@reference", $"R-RETIRE-{Guid.NewGuid():N}"[..20]), ("@customer", customerId), ("@from", from), ("@to", to));
            reservationId = Convert.ToInt32(await ScalarAsync(other, transaction, "SELECT LAST_INSERT_ID()"));
            await ExecuteAsync(other, transaction,
                "INSERT INTO reservation_lines (ReservationId, EquipmentId, `From`, `To`, Quantity, UnitPrice) VALUES (@reservation, @equipment, @from, @to, 1, 50.00)",
                ("@reservation", reservationId), ("@equipment", equipmentId), ("@from", from), ("@to", to));

            var retire = client.PatchAsJsonAsync(
                $"/api/equipment/{equipmentId}/status", new UpdateEquipmentStatusRequest("Retired"));

            await Task.Delay(1500);
            Assert.False(retire.IsCompleted, "Retiring should be waiting for the other transaction's lock.");

            await transaction.CommitAsync();

            Assert.Equal(HttpStatusCode.Conflict, (await retire).StatusCode);
            var item = await client.GetFromJsonAsync<EquipmentDto>($"/api/equipment/{equipmentId}");
            Assert.Equal("Available", item!.Status);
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

    [Fact]
    public async Task ACompleteWhileTheSweepWaitsIsNotADeadlock()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var equipmentId = await CreateEquipmentAsync(client);
        var customerId = await CreateCustomerAsync(client);
        var from = DateTime.UtcNow.Date.AddDays(-5);
        var to = from.AddDays(3);

        var created = await client.PostAsJsonAsync("/api/reservations", new CreateReservationRequest(
            customerId, from, to, null, new[] { new CreateReservationLineRequest(equipmentId, from, to, 1) }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservation!.Id}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservation.Id}/start", null)).StatusCode);

        try
        {
            await using var other = new MySqlConnection(ConnectionString());
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();

            // Like a complete: the reservation row is locked first, the status changed after.
            await ExecuteAsync(other, transaction,
                "SELECT Id FROM reservations WHERE Id = @id FOR UPDATE", ("@id", reservation.Id));

            var sweep = client.PostAsync("/api/reservations/mark-overdue", null);

            await Task.Delay(1500);
            Assert.False(sweep.IsCompleted, "The sweep should be waiting for the reservation row.");

            await ExecuteAsync(other, transaction,
                "UPDATE reservations SET Status = 'Completed' WHERE Id = @id", ("@id", reservation.Id));
            await transaction.CommitAsync();

            Assert.Equal(HttpStatusCode.OK, (await sweep).StatusCode);
            var after = await client.GetFromJsonAsync<ReservationDto>($"/api/reservations/{reservation.Id}");
            Assert.Equal("Completed", after!.Status);
        }
        finally
        {
            await client.PostAsync($"/api/reservations/{reservation.Id}/complete", null);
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

    private static async Task<int> CreateEquipmentAsync(HttpClient client)
    {
        // Put it in the same category as seeded equipment 1, which always exists.
        var seeded = await client.GetFromJsonAsync<EquipmentDto>("/api/equipment/1");
        var created = await client.PostAsJsonAsync("/api/equipment", new CreateEquipmentRequest(
            seeded!.CategoryId, $"Lock order item {Guid.NewGuid():N}", 50.00m, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        return (await created.Content.ReadFromJsonAsync<EquipmentDto>())!.Id;
    }

    private static async Task<int> CreateCustomerAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/api/customers", new CreateCustomerRequest(
            "Lock order customer", $"lock-order-{Guid.NewGuid():N}@example.pl", null, null, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        return (await created.Content.ReadFromJsonAsync<CustomerDto>())!.Id;
    }
}
