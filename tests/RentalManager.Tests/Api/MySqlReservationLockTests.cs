using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Changes to one reservation must run one after the other. A cancel that commits while
/// the same draft is being confirmed must not be overwritten with Confirmed, and a line
/// added to a draft while it is being confirmed must not end up in a confirmed booking
/// without its stock being checked. The races can't be forced, so each scenario is
/// repeated with fresh drafts. Every MySQL test class shares one database, so the tests
/// make their own items and customer, and afterwards cancel their reservations and
/// retire the items.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlReservationLockTests(MySqlApiFactory factory)
{
    private const int Rounds = 10;

    [Fact]
    public async Task ConfirmAndCancelAtTheSameMomentNeverLeaveACancelledDraftConfirmed()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var equipmentId = await CreateEquipmentAsync(client, stock: Rounds);
        var customerId = await CreateCustomerAsync(client);
        var from = new DateTime(2029, 1, 8, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(3);
        var drafts = new List<int>();

        try
        {
            for (var round = 0; round < Rounds; round++)
            {
                var draft = await CreateDraftAsync(client, customerId, equipmentId, from, to);
                drafts.Add(draft);

                var responses = await Task.WhenAll(
                    client.PostAsync($"/api/reservations/{draft}/confirm", null),
                    client.PostAsync($"/api/reservations/{draft}/cancel", null));
                var (confirm, cancel) = (responses[0], responses[1]);

                Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);

                var reservation = await client.GetFromJsonAsync<ReservationDto>($"/api/reservations/{draft}");
                Assert.NotNull(reservation);

                // Run one after the other, cancel always succeeds: after confirm it cancels a
                // confirmed reservation, before it the confirm finds no draft (400).
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
                Assert.Contains(confirm.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
                Assert.Equal("Cancelled", reservation.Status);
            }
        }
        finally
        {
            await CleanUpAsync(client, drafts, equipmentId);
        }
    }

    [Fact]
    public async Task ALineAddedWhileTheDraftIsConfirmedNeverOverbooksTheItem()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var otherId = await CreateEquipmentAsync(client, stock: 1);
        var lastUnitId = await CreateEquipmentAsync(client, stock: 1);
        var customerId = await CreateCustomerAsync(client);
        var drafts = new List<int>();

        try
        {
            for (var round = 0; round < Rounds; round++)
            {
                // Each round has its own week, so earlier rounds never book the unit.
                var from = new DateTime(2029, 3, 5, 0, 0, 0, DateTimeKind.Utc).AddDays(7 * round);
                var to = from.AddDays(3);

                var draft = await CreateDraftAsync(client, customerId, otherId, from, to);
                var rival = await CreateDraftAsync(client, customerId, lastUnitId, from, to);
                drafts.Add(draft);
                drafts.Add(rival);

                var responses = await Task.WhenAll(
                    client.PostAsync($"/api/reservations/{draft}/confirm", null),
                    client.PostAsJsonAsync(
                        $"/api/reservations/{draft}/lines",
                        new CreateReservationLineRequest(lastUnitId, from, to, 1)),
                    client.PostAsync($"/api/reservations/{rival}/confirm", null));

                Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);

                var availability = await client.GetFromJsonAsync<AvailabilityResultDto>(
                    $"/api/reservations/availability?from={from:O}&to={to:O}");
                Assert.NotNull(availability);
                var item = availability.Items.Single(x => x.EquipmentId == lastUnitId);
                Assert.True(
                    item.Booked <= item.Stock,
                    $"Round {round}: {item.Booked} unit(s) booked but stock is {item.Stock}.");
            }
        }
        finally
        {
            await CleanUpAsync(client, drafts, otherId, lastUnitId);
        }
    }

    [Fact]
    public async Task StartingLateAndConfirmingALaterBookingAtTheSameMomentNeverOverbook()
    {
        // A confirmed reservation past its end books nothing until it is started (Q6, Q11).
        // Started at the same moment as a later booking for the last unit is confirmed, one
        // of the two must win and the other get 409, in whichever order they run.
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var customerId = await CreateCustomerAsync(client);
        var today = DateTime.UtcNow.Date;
        var (lateFrom, lateTo) = (today.AddDays(-5), today.AddDays(-2));
        var (laterFrom, laterTo) = (today.AddDays(1), today.AddDays(3));
        var reservations = new List<int>();
        var items = new List<int>();

        try
        {
            for (var round = 0; round < Rounds; round++)
            {
                var equipmentId = await CreateEquipmentAsync(client, stock: 1);
                items.Add(equipmentId);

                var late = await CreateDraftAsync(client, customerId, equipmentId, lateFrom, lateTo);
                var later = await CreateDraftAsync(client, customerId, equipmentId, laterFrom, laterTo);
                reservations.Add(late);
                reservations.Add(later);
                Assert.Equal(HttpStatusCode.OK,
                    (await client.PostAsync($"/api/reservations/{late}/confirm", null)).StatusCode);

                var responses = await Task.WhenAll(
                    client.PostAsync($"/api/reservations/{late}/start", null),
                    client.PostAsync($"/api/reservations/{later}/confirm", null));

                Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);
                Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
                Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));

                var availability = await client.GetFromJsonAsync<AvailabilityResultDto>(
                    $"/api/reservations/availability?from={laterFrom:O}&to={laterTo:O}");
                var item = availability!.Items.Single(x => x.EquipmentId == equipmentId);
                Assert.True(item.Booked <= item.Stock, $"Round {round}: {item.Booked} booked, stock {item.Stock}.");
            }
        }
        finally
        {
            foreach (var id in reservations)
            {
                await client.PostAsync($"/api/reservations/{id}/complete", null);
            }

            await CleanUpAsync(client, reservations, items.ToArray());
        }
    }

    [Fact]
    public async Task EveryReservationChangeSucceedsOnMySql()
    {
        // The locked paths must still do their work, not only avoid races: one draft goes
        // through add-line, confirm, start and complete, and another is cancelled.
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var firstId = await CreateEquipmentAsync(client, stock: 1);
        var secondId = await CreateEquipmentAsync(client, stock: 1);
        var customerId = await CreateCustomerAsync(client);
        var from = new DateTime(2029, 9, 3, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(3);
        var drafts = new List<int>();

        try
        {
            var draft = await CreateDraftAsync(client, customerId, firstId, from, to);
            drafts.Add(draft);

            var added = await client.PostAsJsonAsync(
                $"/api/reservations/{draft}/lines", new CreateReservationLineRequest(secondId, from, to, 1));
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            var withLine = await added.Content.ReadFromJsonAsync<ReservationDto>();
            Assert.Equal(2, withLine!.Lines.Count);

            foreach (var (action, status) in new[] { ("confirm", "Confirmed"), ("start", "Active"), ("complete", "Completed") })
            {
                var response = await client.PostAsync($"/api/reservations/{draft}/{action}", null);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var body = await response.Content.ReadFromJsonAsync<ReservationDto>();
                Assert.Equal(status, body!.Status);
            }

            var other = await CreateDraftAsync(client, customerId, firstId, from, to);
            drafts.Add(other);
            var cancelled = await client.PostAsync($"/api/reservations/{other}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            Assert.Equal("Cancelled", (await cancelled.Content.ReadFromJsonAsync<ReservationDto>())!.Status);

            Assert.Equal(HttpStatusCode.NotFound,
                (await client.PostAsync("/api/reservations/999999/cancel", null)).StatusCode);
        }
        finally
        {
            await CleanUpAsync(client, drafts, firstId, secondId);
        }
    }

    private static async Task CleanUpAsync(HttpClient client, IEnumerable<int> reservations, params int[] equipment)
    {
        foreach (var id in reservations)
        {
            await client.PostAsync($"/api/reservations/{id}/cancel", null);
        }

        foreach (var id in equipment)
        {
            await client.PatchAsJsonAsync(
                $"/api/equipment/{id}/status", new UpdateEquipmentStatusRequest("Retired"));
        }
    }

    private static async Task<int> CreateEquipmentAsync(HttpClient client, int stock)
    {
        // Put it in the same category as seeded equipment 1, which always exists.
        var seeded = await client.GetFromJsonAsync<EquipmentDto>("/api/equipment/1");
        Assert.NotNull(seeded);

        var created = await client.PostAsJsonAsync("/api/equipment", new CreateEquipmentRequest(
            seeded.CategoryId, $"Lock race item {Guid.NewGuid():N}", 50.00m, null, Stock: stock));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var equipment = await created.Content.ReadFromJsonAsync<EquipmentDto>();
        Assert.NotNull(equipment);

        return equipment.Id;
    }

    private static async Task<int> CreateCustomerAsync(HttpClient client)
    {
        var created = await client.PostAsJsonAsync("/api/customers", new CreateCustomerRequest(
            "Lock race customer", $"lock-race-{Guid.NewGuid():N}@example.pl", null, null, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var customer = await created.Content.ReadFromJsonAsync<CustomerDto>();
        Assert.NotNull(customer);

        return customer.Id;
    }

    private static async Task<int> CreateDraftAsync(
        HttpClient client, int customerId, int equipmentId, DateTime from, DateTime to)
    {
        var created = await client.PostAsJsonAsync("/api/reservations", new CreateReservationRequest(
            customerId, from, to, null, new[] { new CreateReservationLineRequest(equipmentId, from, to, 1) }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.NotNull(reservation);

        return reservation.Id;
    }
}
