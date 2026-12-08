using System.Net;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// Proves the real migrations apply to a real MySQL server and that the seeded
/// admin can sign in afterwards. Runs only with Docker available.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlMigrationTests(MySqlApiFactory factory)
{
    [Fact]
    public async Task The_app_starts_on_a_migrated_database_and_the_seeded_admin_can_log_in()
    {
        var client = factory.CreateClient();

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(MySqlApiFactory.AdminEmail, MySqlApiFactory.AdminPassword));

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var body = await login.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.AccessToken));
    }
}
