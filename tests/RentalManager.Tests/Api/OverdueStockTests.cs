using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Units on a reservation that is out past its end date (Overdue, or Active and not yet
/// swept) have not come back, so they stay booked from the line's start until the
/// reservation is completed: they block new bookings, confirming, retiring and lowering
/// stock. An Active reservation that is still on time keeps its normal period.
/// </summary>
public class OverdueStockTests : IClassFixture<ApiFactory>
{
    private static readonly DateTime D = DateTime.UtcNow.Date;

    private readonly ApiFactory _factory;

    public OverdueStockTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UnitsOnAnOverdueReservationStayBookedUntilItIsCompleted()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Overdue breaker", stock: 1);

        // Made first: once the past reservation is still out, this create is refused too.
        var future = await CreateDraftAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3));
        var past = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        await ConfirmAndStartAsync(client, past.Id);

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync("/api/reservations/mark-overdue", null)).StatusCode);
        var marked = await client.GetFromJsonAsync<ReservationDto>($"/api/reservations/{past.Id}");
        Assert.Equal("Overdue", marked!.Status);

        Assert.Equal(1, await BookedAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3)));

        var another = await client.PostAsJsonAsync("/api/reservations", Request(equipment.Id, D.AddDays(1), D.AddDays(3)));
        Assert.Equal(HttpStatusCode.Conflict, another.StatusCode);

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsync($"/api/reservations/{future.Id}/confirm", null)).StatusCode);

        var retire = await client.PatchAsJsonAsync(
            $"/api/equipment/{equipment.Id}/status", new UpdateEquipmentStatusRequest("Retired"));
        Assert.Equal(HttpStatusCode.Conflict, retire.StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{past.Id}/complete", null)).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{future.Id}/confirm", null)).StatusCode);
    }

    [Fact]
    public async Task UnitsOnAnActiveReservationPastItsEndStayBookedBeforeTheSweep()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Late compactor", stock: 1);

        var future = await CreateDraftAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3));
        var past = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        await ConfirmAndStartAsync(client, past.Id);

        Assert.Equal(1, await BookedAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3)));

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsync($"/api/reservations/{future.Id}/confirm", null)).StatusCode);
    }

    [Fact]
    public async Task UnitsOnAnActiveReservationOnTimeAreFreeAfterItsEnd()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "On-time trencher", stock: 1);

        var current = await CreateDraftAsync(client, equipment.Id, D.AddDays(-1), D.AddDays(2));
        await ConfirmAndStartAsync(client, current.Id);

        var later = await CreateDraftAsync(client, equipment.Id, D.AddDays(3), D.AddDays(5));

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{later.Id}/confirm", null)).StatusCode);
    }

    [Fact]
    public async Task StockCannotBeLoweredBelowUnitsOnAnOverdueReservation()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Overdue scaffold", stock: 2);

        // As above, with stock 2: the unit still out and a confirmed one for [d+1, d+3)
        // are out together, so 2 units are needed until the overdue one comes back.
        var future = await CreateDraftAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3));
        var past = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        await ConfirmAndStartAsync(client, past.Id);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync("/api/reservations/mark-overdue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{future.Id}/confirm", null)).StatusCode);

        var tooLow = await client.PutAsJsonAsync(
            $"/api/equipment/{equipment.Id}",
            new UpdateEquipmentRequest(equipment.Name, equipment.DailyRate, null, Stock: 1));
        Assert.Equal(HttpStatusCode.Conflict, tooLow.StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{past.Id}/complete", null)).StatusCode);

        var fits = await client.PutAsJsonAsync(
            $"/api/equipment/{equipment.Id}",
            new UpdateEquipmentRequest(equipment.Name, equipment.DailyRate, null, Stock: 1));
        Assert.Equal(HttpStatusCode.OK, fits.StatusCode);
    }

    [Fact]
    public async Task StartingAfterTheEndDateIsRefusedWhenTheUnitIsBookedLater()
    {
        // Confirmed and past its end, the reservation books nothing; started, its unit is
        // out until completed (Q6). So starting it must check stock (Q11).
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Late start drill", stock: 1);

        var past = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{past.Id}/confirm", null)).StatusCode);
        var later = await CreateDraftAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3));
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{later.Id}/confirm", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsync($"/api/reservations/{past.Id}/start", null)).StatusCode);

        var unchanged = await client.GetFromJsonAsync<ReservationDto>($"/api/reservations/{past.Id}");
        Assert.Equal("Confirmed", unchanged!.Status);
        Assert.Equal(1, await BookedAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3)));
    }

    [Fact]
    public async Task StartingAfterTheEndDateCountsTheBusiestMomentNotEveryLaterBooking()
    {
        // Stock 2 and three back-to-back later bookings of 1 unit: at most 1 is out at a
        // time, so the late unit fits alongside them (a sum would count 3 and refuse).
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Late start mixer", stock: 2);

        foreach (var start in new[] { 1, 3, 5 })
        {
            var booking = await CreateDraftAsync(client, equipment.Id, D.AddDays(start), D.AddDays(start + 2));
            Assert.Equal(HttpStatusCode.OK,
                (await client.PostAsync($"/api/reservations/{booking.Id}/confirm", null)).StatusCode);
        }

        var past = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        await ConfirmAndStartAsync(client, past.Id);
    }

    [Fact]
    public async Task StartingLateIgnoresBookingsWhosePeriodIsOver()
    {
        // B was confirmed for a period that is over and never started, so it books nothing
        // (Q6): nothing from now on stands in A's way.
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Late start saw", stock: 1);

        var a = await CreateDraftAsync(client, equipment.Id, D.AddDays(-10), D.AddDays(-5));
        var b = await CreateDraftAsync(client, equipment.Id, D.AddDays(-4), D.AddDays(-2));
        foreach (var id in new[] { a.Id, b.Id })
        {
            Assert.Equal(HttpStatusCode.OK,
                (await client.PostAsync($"/api/reservations/{id}/confirm", null)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{a.Id}/start", null)).StatusCode);
    }

    [Fact]
    public async Task StartingLateCountsAnotherReservationStillOut()
    {
        // A is still out (started, past its end) and stock was 2; after A goes out the
        // stock check for B's late start must count A's unit, whatever A's end date.
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Still out planer", stock: 2);

        var a = await CreateDraftAsync(client, equipment.Id, D.AddDays(-10), D.AddDays(-8));
        var b = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        await ConfirmAndStartAsync(client, a.Id);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{b.Id}/confirm", null)).StatusCode);
        var later = await CreateDraftAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3));
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{later.Id}/confirm", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsync($"/api/reservations/{b.Id}/start", null)).StatusCode);
    }

    [Fact]
    public async Task StartingLateCountsTheReservationsOwnLaterLine()
    {
        // One reservation, one item, a line that is over and a line still to come: once
        // started, the first line's unit is out until completion, so both need a unit.
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Two line roller", stock: 1);

        var created = await client.PostAsJsonAsync("/api/reservations", new CreateReservationRequest(
            1, D.AddDays(-5), D.AddDays(3), null, new[]
            {
                new CreateReservationLineRequest(equipment.Id, D.AddDays(-5), D.AddDays(-2), 1),
                new CreateReservationLineRequest(equipment.Id, D.AddDays(1), D.AddDays(3), 1)
            }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservation!.Id}/confirm", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsync($"/api/reservations/{reservation.Id}/start", null)).StatusCode);
    }

    [Fact]
    public async Task StartingLateChecksEveryItemOnTheReservation()
    {
        // The first item is free; the second is booked later by someone else.
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var free = await CreateEquipmentAsync(client, "Free late item", stock: 1);
        var taken = await CreateEquipmentAsync(client, "Taken late item", stock: 1);

        var created = await client.PostAsJsonAsync("/api/reservations", new CreateReservationRequest(
            1, D.AddDays(-5), D.AddDays(-2), null, new[]
            {
                new CreateReservationLineRequest(free.Id, D.AddDays(-5), D.AddDays(-2), 1),
                new CreateReservationLineRequest(taken.Id, D.AddDays(-5), D.AddDays(-2), 1)
            }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservation!.Id}/confirm", null)).StatusCode);
        var later = await CreateDraftAsync(client, taken.Id, D.AddDays(1), D.AddDays(3));
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{later.Id}/confirm", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict,
            (await client.PostAsync($"/api/reservations/{reservation.Id}/start", null)).StatusCode);
    }

    [Fact]
    public async Task RetiringEquipmentOutOnAnOnTimeActiveReservationIsRejected()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "On-time breaker", stock: 1);

        var current = await CreateDraftAsync(client, equipment.Id, D.AddDays(-1), D.AddDays(2));
        await ConfirmAndStartAsync(client, current.Id);

        var retire = await client.PatchAsJsonAsync(
            $"/api/equipment/{equipment.Id}/status", new UpdateEquipmentStatusRequest("Retired"));
        Assert.Equal(HttpStatusCode.Conflict, retire.StatusCode);
    }

    [Fact]
    public async Task StockCannotBeLoweredBelowUnitsOnAnActiveReservationPastItsEnd()
    {
        // Not swept: the reservation is still Active, but past its end its unit is still out.
        var client = await ApiClientHelpers.AdminClientAsync(_factory);
        var equipment = await CreateEquipmentAsync(client, "Late scaffold", stock: 2);

        var future = await CreateDraftAsync(client, equipment.Id, D.AddDays(1), D.AddDays(3));
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{future.Id}/confirm", null)).StatusCode);
        var past = await CreateDraftAsync(client, equipment.Id, D.AddDays(-5), D.AddDays(-2));
        await ConfirmAndStartAsync(client, past.Id);

        var tooLow = await client.PutAsJsonAsync(
            $"/api/equipment/{equipment.Id}",
            new UpdateEquipmentRequest(equipment.Name, equipment.DailyRate, null, Stock: 1));
        Assert.Equal(HttpStatusCode.Conflict, tooLow.StatusCode);
    }

    private static CreateReservationRequest Request(int equipmentId, DateTime from, DateTime to) =>
        new(1, from, to, null, new[] { new CreateReservationLineRequest(equipmentId, from, to, 1) });

    private static async Task<EquipmentDto> CreateEquipmentAsync(HttpClient client, string name, int stock)
    {
        var created = await client.PostAsJsonAsync(
            "/api/equipment", new CreateEquipmentRequest(1, name, 40m, null, Stock: stock));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var equipment = await created.Content.ReadFromJsonAsync<EquipmentDto>();
        Assert.NotNull(equipment);

        return equipment;
    }

    private static async Task<ReservationDto> CreateDraftAsync(
        HttpClient client, int equipmentId, DateTime from, DateTime to)
    {
        var created = await client.PostAsJsonAsync("/api/reservations", Request(equipmentId, from, to));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.NotNull(reservation);

        return reservation;
    }

    private static async Task ConfirmAndStartAsync(HttpClient client, int reservationId)
    {
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservationId}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/reservations/{reservationId}/start", null)).StatusCode);
    }

    private static async Task<int> BookedAsync(HttpClient client, int equipmentId, DateTime from, DateTime to)
    {
        var availability = await client.GetFromJsonAsync<AvailabilityResultDto>(
            $"/api/reservations/availability?from={from:O}&to={to:O}");
        Assert.NotNull(availability);

        return availability.Items.Single(x => x.EquipmentId == equipmentId).Booked;
    }
}
