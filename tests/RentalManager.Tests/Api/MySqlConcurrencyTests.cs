using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Ten drafts for the last unit of one item are confirmed at the same moment. Each
/// confirm passes the stock check on its own, so only the equipment row lock taken while
/// confirming makes them run one after the other: exactly one may win, the other nine
/// must be 409, and none may be 500. Every MySQL test class shares one database, so the
/// test makes its own stock-1 item and customer, and afterwards cancels its reservations
/// and retires the item so nothing it booked is left for another test. Ten creates at the
/// same moment must also each get their own reference.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlConcurrencyTests(MySqlApiFactory factory)
{
    private static readonly DateTime From = new(2028, 3, 6, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2028, 3, 9, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SimultaneousConfirmsForTheLastUnitYieldOneConfirmedAndTheRestConflict()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var equipmentId = await CreateEquipmentWithStockOneAsync(client);
        var customerId = await CreateCustomerAsync(client);
        var drafts = new List<int>();

        try
        {
            // Drafts do not count as booked, so all ten can be created for the one unit.
            for (var index = 0; index < 10; index++)
            {
                drafts.Add(await CreateDraftAsync(client, customerId, equipmentId));
            }

            var responses = await Task.WhenAll(drafts.Select(id =>
                client.PostAsync($"/api/reservations/{id}/confirm", null)));

            Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);
            Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
            Assert.Equal(9, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));

            var availability = await client.GetFromJsonAsync<AvailabilityResultDto>(
                $"/api/reservations/availability?from={From:O}&to={To:O}");
            Assert.NotNull(availability);
            Assert.Equal(1, availability.Items.Single(x => x.EquipmentId == equipmentId).Booked);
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
    public async Task SimultaneousCreatesGetDistinctReferences()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var equipmentId = await CreateEquipmentWithStockOneAsync(client);
        var customerId = await CreateCustomerAsync(client);
        var created = new List<ReservationDto>();

        try
        {
            // Drafts do not count as booked, so all ten can ask for the one unit.
            var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
                client.PostAsJsonAsync("/api/reservations", new CreateReservationRequest(
                    customerId, From, To, null, new[] { new CreateReservationLineRequest(equipmentId, From, To, 1) }))));

            foreach (var response in responses.Where(x => x.StatusCode == HttpStatusCode.Created))
            {
                var reservation = await response.Content.ReadFromJsonAsync<ReservationDto>();
                Assert.NotNull(reservation);
                created.Add(reservation);
            }

            Assert.All(responses, x => Assert.Equal(HttpStatusCode.Created, x.StatusCode));
            Assert.Equal(10, created.Select(x => x.Reference).Distinct().Count());
            Assert.All(created, x => Assert.Matches(@"^R-2028-\d{4,}$", x.Reference));
        }
        finally
        {
            foreach (var reservation in created)
            {
                await client.PostAsync($"/api/reservations/{reservation.Id}/cancel", null);
            }

            await client.PatchAsJsonAsync(
                $"/api/equipment/{equipmentId}/status", new UpdateEquipmentStatusRequest("Retired"));
        }
    }

    private static async Task<int> CreateEquipmentWithStockOneAsync(HttpClient client)
    {
        // Put it in the same category as seeded equipment 1, which always exists.
        var seeded = await client.GetFromJsonAsync<EquipmentDto>("/api/equipment/1");
        Assert.NotNull(seeded);

        var created = await client.PostAsJsonAsync("/api/equipment", new CreateEquipmentRequest(
            seeded.CategoryId, $"Race item {Guid.NewGuid():N}", 50.00m, null, Stock: 1));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var equipment = await created.Content.ReadFromJsonAsync<EquipmentDto>();
        Assert.NotNull(equipment);

        return equipment.Id;
    }

    private static async Task<int> CreateCustomerAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/api/customers", new CreateCustomerRequest(
            "Race customer", $"confirm-race-{Guid.NewGuid():N}@example.pl", null, null, null));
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
