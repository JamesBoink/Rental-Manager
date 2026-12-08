using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

public class ConfirmAvailabilityTests : IClassFixture<ApiFactory>
{
    private static readonly DateTime From = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly ApiFactory _factory;

    public ConfirmAvailabilityTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CreateReservationLineRequest Line(int equipmentId, int quantity) =>
        new(equipmentId, From, To, quantity);

    private static async Task<ReservationDto> CreateDraftAsync(HttpClient client, int equipmentId)
    {
        var created = await client.PostAsJsonAsync("/api/reservations",
            new CreateReservationRequest(1, From, To, null, new[] { Line(equipmentId, 1) }));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.NotNull(reservation);

        return reservation;
    }

    [Fact]
    public async Task OnlyOneOfTwoDraftsForTheLastUnitCanBeConfirmed()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        // Equipment 1 is the seeded impact wrench with stock 1. Drafts do not count
        // as booked, so both can be created; confirming the second must fail.
        var first = await CreateDraftAsync(client, 1);
        var second = await CreateDraftAsync(client, 1);

        var firstConfirm = await client.PostAsync($"/api/reservations/{first.Id}/confirm", null);
        Assert.Equal(HttpStatusCode.OK, firstConfirm.StatusCode);

        var secondConfirm = await client.PostAsync($"/api/reservations/{second.Id}/confirm", null);
        Assert.Equal(HttpStatusCode.Conflict, secondConfirm.StatusCode);
    }

    [Fact]
    public async Task ConfirmingFailsWhenEquipmentWentIntoMaintenanceAfterTheDraftWasMade()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var reservation = await CreateDraftAsync(client, 7);

        var patched = await client.PatchAsJsonAsync(
            "/api/equipment/7/status", new UpdateEquipmentStatusRequest("Maintenance"));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);

        var confirm = await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null);

        Assert.Equal(HttpStatusCode.Conflict, confirm.StatusCode);
    }
}
