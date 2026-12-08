using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Ten creates with the same email at the same moment all pass the service's
/// duplicate check, so the unique index is what stops nine of them. That
/// database error must reach the client as 409, not as 500.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlConflictTests(MySqlApiFactory factory)
{
    [Fact]
    public async Task SimultaneousCreatesWithTheSameEmailYieldOneCreatedAndTheRestConflict()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var email = $"race-{Guid.NewGuid():N}@example.pl";

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(index =>
            client.PostAsJsonAsync(
                "/api/customers",
                new CreateCustomerRequest($"Race {index}", email, null, null, null))));

        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);

        var conflicts = responses.Where(x => x.StatusCode == HttpStatusCode.Conflict);
        foreach (var conflict in conflicts)
        {
            var body = await conflict.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Duplicate entry", body, StringComparison.OrdinalIgnoreCase);
        }
    }
}
