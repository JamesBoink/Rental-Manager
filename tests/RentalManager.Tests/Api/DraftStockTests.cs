using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

public class DraftStockTests : IClassFixture<ApiFactory>
{
    private static readonly DateTime From = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly ApiFactory _factory;

    public DraftStockTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CreateReservationLineRequest Line(int equipmentId, int quantity) =>
        new(equipmentId, From, To, quantity);

    [Fact]
    public async Task TwoLinesOfTheSameDraftCannotExceedStock()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        // Equipment 2 is the seeded rotary hammer with stock 3; each line fits on
        // its own, the two together do not.
        var response = await client.PostAsJsonAsync("/api/reservations",
            new CreateReservationRequest(1, From, To, null, new[]
            {
                Line(2, 2),
                Line(2, 2)
            }));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task AddedLineCountsAgainstTheLinesAlreadyOnTheDraft()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var created = await client.PostAsJsonAsync("/api/reservations",
            new CreateReservationRequest(1, From, To, null, new[] { Line(2, 2) }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reservation = await created.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.NotNull(reservation);

        var added = await client.PostAsJsonAsync(
            $"/api/reservations/{reservation.Id}/lines", Line(2, 2));

        Assert.Equal(HttpStatusCode.Conflict, added.StatusCode);
    }
}
