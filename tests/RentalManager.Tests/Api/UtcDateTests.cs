using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalManager.Infrastructure.Persistence;

namespace RentalManager.Tests.Api;

public class UtcDateTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public UtcDateTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, "application/json");

    internal static async Task<string?> ReadPropertyAsync(HttpResponseMessage response, string name)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);

        return document.RootElement.GetProperty(name).GetString();
    }

    internal static async Task<int> ReadIdAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);

        return document.RootElement.GetProperty("id").GetInt32();
    }

    internal static async Task<List<string>> ReadDatesAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);

        var dates = new List<string>();
        CollectDates(document.RootElement, dates);

        return dates;
    }

    private static void CollectDates(JsonElement element, List<string> dates)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("from") || property.NameEquals("to"))
                    {
                        dates.Add(property.Value.GetString()!);
                    }
                    else
                    {
                        CollectDates(property.Value, dates);
                    }
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectDates(item, dates);
                }

                break;
        }
    }

    [Fact]
    public async Task DatesReadFromTheDatabaseAreReturnedAsUtc()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var created = await client.PostAsync("/api/reservations", Json("""
            {
                "customerId": 1,
                "from": "2027-07-01T00:00:00Z",
                "to": "2027-07-03T00:00:00Z",
                "lines": [
                    {
                        "equipmentId": 1,
                        "from": "2027-07-01T00:00:00Z",
                        "to": "2027-07-03T00:00:00Z",
                        "quantity": 1
                    }
                ]
            }
            """));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var id = await ReadIdAsync(created);

        // Reading it back is the only way through the database, where the kind is lost.
        var response = await client.GetAsync($"/api/reservations/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var dates = await ReadDatesAsync(response);

        Assert.NotEmpty(dates);

        foreach (var date in dates)
        {
            Assert.EndsWith("Z", date);
        }
    }

    [Fact]
    public async Task DateWithAnOffsetInTheBodyIsReturnedAsUtc()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var response = await client.PostAsync("/api/reservations", Json("""
            {
                "customerId": 1,
                "from": "2027-05-10T00:00:00+01:00",
                "to": "2027-05-12T00:00:00+01:00",
                "lines": [
                    {
                        "equipmentId": 1,
                        "from": "2027-05-10T00:00:00+01:00",
                        "to": "2027-05-12T00:00:00+01:00",
                        "quantity": 1
                    }
                ]
            }
            """));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("2027-05-09T23:00:00Z", await ReadPropertyAsync(response, "from"));
        Assert.Equal("2027-05-11T23:00:00Z", await ReadPropertyAsync(response, "to"));
    }

    [Fact]
    public async Task DateWithoutAnOffsetInTheBodyIsTreatedAsUtc()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var response = await client.PostAsync("/api/reservations", Json("""
            {
                "customerId": 1,
                "from": "2027-06-01T00:00:00",
                "to": "2027-06-03T00:00:00",
                "lines": [
                    {
                        "equipmentId": 1,
                        "from": "2027-06-01T00:00:00",
                        "to": "2027-06-03T00:00:00",
                        "quantity": 1
                    }
                ]
            }
            """));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("2027-06-01T00:00:00Z", await ReadPropertyAsync(response, "from"));
    }

    [Fact]
    public async Task DateWithoutAnOffsetInTheQueryStringIsTreatedAsUtc()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var response = await client.GetAsync(
            "/api/reservations/availability?from=2027-06-01&to=2027-06-03");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2027-06-01T00:00:00Z", await ReadPropertyAsync(response, "from"));
        Assert.Equal("2027-06-03T00:00:00Z", await ReadPropertyAsync(response, "to"));
    }

    [Fact]
    public async Task DateWithAnOffsetInTheQueryStringIsReturnedAsUtc()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var response = await client.GetAsync(
            "/api/reservations/availability" +
            "?from=2027-05-10T00:00:00%2B01:00&to=2027-05-11T00:00:00%2B01:00");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2027-05-09T23:00:00Z", await ReadPropertyAsync(response, "from"));
        Assert.Equal("2027-05-10T23:00:00Z", await ReadPropertyAsync(response, "to"));
    }
}

/// <summary>
/// A MySQL <c>datetime</c> column stores no kind, so a value read back is Unspecified.
/// <see cref="UtcDateTimeConverter"/> already writes an Unspecified value as UTC, which is
/// why the JSON tests pass with or without the model converter; what the model converter
/// changes is the kind the rest of the application sees.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlUtcDateTests(MySqlApiFactory factory)
{
    [Fact]
    public async Task DatesReadFromMySqlAreReturnedAsUtc()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var id = await CreateReservationAsync(client);

        var response = await client.GetAsync($"/api/reservations/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var dates = await UtcDateTests.ReadDatesAsync(response);

        Assert.NotEmpty(dates);

        foreach (var date in dates)
        {
            Assert.EndsWith("Z", date);
        }

        Assert.Equal("2027-08-01T00:00:00Z", await UtcDateTests.ReadPropertyAsync(response, "from"));
    }

    [Fact]
    public async Task DatesReadFromMySqlCarryTheUtcKind()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var id = await CreateReservationAsync(client);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RentalDbContext>();

        var reservation = await db.Reservations
            .Include(x => x.Lines)
            .AsNoTracking()
            .SingleAsync(x => x.Id == id);

        Assert.Equal(DateTimeKind.Utc, reservation.From.Kind);
        Assert.Equal(DateTimeKind.Utc, reservation.To.Kind);

        foreach (var line in reservation.Lines)
        {
            Assert.Equal(DateTimeKind.Utc, line.From.Kind);
            Assert.Equal(DateTimeKind.Utc, line.To.Kind);
        }
    }

    private static async Task<int> CreateReservationAsync(HttpClient client)
    {
        var created = await client.PostAsync("/api/reservations", new StringContent("""
            {
                "customerId": 1,
                "from": "2027-08-01T00:00:00Z",
                "to": "2027-08-03T00:00:00Z",
                "lines": [
                    {
                        "equipmentId": 1,
                        "from": "2027-08-01T00:00:00Z",
                        "to": "2027-08-03T00:00:00Z",
                        "quantity": 1
                    }
                ]
            }
            """, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        return await UtcDateTests.ReadIdAsync(created);
    }
}
