using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

public class InactiveCustomerTests : IClassFixture<ApiFactory>
{
    // The tests share one database, so each one books different equipment over
    // different dates: a 409 has to come from the inactive customer, not from stock.
    private static readonly DateTime From = new(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OtherFrom = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime OtherTo = new(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

    private readonly ApiFactory _factory;

    public InactiveCustomerTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DeactivatedCustomerCannotCreateReservation()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var deactivated = await client.PostAsync("/api/customers/2/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var created = await client.PostAsJsonAsync("/api/reservations",
            new CreateReservationRequest(2, From, To, null,
                new[] { new CreateReservationLineRequest(5, From, To, 1) }));

        Assert.Equal(HttpStatusCode.Conflict, created.StatusCode);
    }

    [Fact]
    public async Task DraftOfADeactivatedCustomerCannotBeConfirmed()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var customer = await client.PostAsJsonAsync(
            "/api/customers",
            new CreateCustomerRequest("Dormant Rentals", "dormant@example.pl", null, null, null));
        Assert.Equal(HttpStatusCode.Created, customer.StatusCode);
        var customerBody = await customer.Content.ReadFromJsonAsync<CustomerDto>();
        Assert.NotNull(customerBody);

        var draft = await client.PostAsJsonAsync("/api/reservations",
            new CreateReservationRequest(customerBody.Id, OtherFrom, OtherTo, null,
                new[] { new CreateReservationLineRequest(3, OtherFrom, OtherTo, 1) }));
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var reservation = await draft.Content.ReadFromJsonAsync<ReservationDto>();
        Assert.NotNull(reservation);

        var deactivated = await client.PostAsync($"/api/customers/{customerBody.Id}/deactivate", null);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);

        var confirm = await client.PostAsync($"/api/reservations/{reservation.Id}/confirm", null);

        Assert.Equal(HttpStatusCode.Conflict, confirm.StatusCode);
    }
}
