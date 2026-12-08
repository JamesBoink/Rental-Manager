using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using RentalManager.Application.Contracts;
using RentalManager.Application.Interfaces;
using RentalManager.Domain.Entities;

namespace RentalManager.Tests.Api;

/// <summary>
/// Its own MySQL container and database (decision Q8): the test deactivates the seeded
/// admin, which would lock every other MySQL test class out of the shared database.
/// Parallelization is off for the same reason as the "MySql" collection: the factory
/// sets process-wide environment variables.
/// </summary>
[CollectionDefinition("MySqlUsers", DisableParallelization = true)]
public class MySqlUsersCollection : ICollectionFixture<MySqlApiFactory>
{
}

/// <summary>
/// With exactly two active admins, each deactivating the other at the same moment must not
/// leave the system without an active admin: one change wins and the other is refused with
/// 409. The race can't be forced, so it is repeated with fresh admins.
/// </summary>
[Collection("MySqlUsers")]
[Trait("Category", "MySql")]
public class MySqlUserGuardTests(MySqlApiFactory factory)
{
    private const string Password = "guard-race-password-1";

    [Fact]
    public async Task TwoAdminsDeactivatingEachOtherAtTheSameMomentLeaveOneActiveAdmin()
    {
        // Tokens outlive deactivation (E4), so the seeded admin's token keeps working for
        // the whole test even after its account is deactivated in the first round.
        var admin = await ApiClientHelpers.AdminClientAsync(factory);

        for (var round = 0; round < 10; round++)
        {
            var c = await CreateAdminAsync(admin, $"guard-c-{round}-{Guid.NewGuid():N}@rentalmanager.local");
            var d = await CreateAdminAsync(admin, $"guard-d-{round}-{Guid.NewGuid():N}@rentalmanager.local");

            foreach (var other in (await ListUsersAsync(admin))
                         .Where(x => x.IsActive && x.Role == "Admin" && x.Id != c.Id && x.Id != d.Id))
            {
                Assert.Equal(HttpStatusCode.OK,
                    (await admin.PostAsync($"/api/users/{other.Id}/deactivate", null)).StatusCode);
            }

            Assert.Equal(2, (await ListUsersAsync(admin)).Count(x => x.IsActive && x.Role == "Admin"));

            var clientC = await LoggedInClientAsync(c.Email);
            var clientD = await LoggedInClientAsync(d.Email);

            var responses = await Task.WhenAll(
                clientD.PostAsync($"/api/users/{c.Id}/deactivate", null),
                clientC.PostAsync($"/api/users/{d.Id}/deactivate", null));

            Assert.DoesNotContain(responses, x => x.StatusCode == HttpStatusCode.InternalServerError);
            Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
            Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));

            var activeAdmins = (await ListUsersAsync(admin)).Count(x => x.IsActive && x.Role == "Admin");
            Assert.True(activeAdmins == 1, $"Round {round}: {activeAdmins} active admin(s).");
        }
    }

    [Fact]
    public async Task DeactivatingAUserPromotedMeanwhileStillLeavesOneActiveAdmin()
    {
        // Deterministic: another transaction (a raw connection) promotes staff user U to
        // admin and deactivates every other admin, and has not committed when the API reads
        // U as staff. Deactivating U must wait for that transaction and then refuse, because
        // U has become the last active admin.
        var admin = SignedAdminClient();
        var target = await CreateUserAsync(admin, $"guard-u-{Guid.NewGuid():N}@rentalmanager.local", "Staff");
        await CreateUserAsync(admin, $"guard-a-{Guid.NewGuid():N}@rentalmanager.local", "Admin");

        try
        {
            await using var other = new MySqlConnection(ConnectionString());
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();

            await ExecuteAsync(other, transaction,
                "UPDATE users SET Role = 'Admin' WHERE Id = @target", ("@target", target.Id));
            await ExecuteAsync(other, transaction,
                "UPDATE users SET IsActive = 0 WHERE Role = 'Admin' AND IsActive = 1 AND Id <> @target", ("@target", target.Id));

            var deactivate = admin.PostAsync($"/api/users/{target.Id}/deactivate", null);

            await Task.Delay(1500);
            Assert.False(deactivate.IsCompleted, "The deactivation should be waiting for the other transaction's row lock.");

            await transaction.CommitAsync();
            var response = await deactivate;

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

            var activeAdmins = (await ListUsersAsync(admin)).Where(x => x.IsActive && x.Role == "Admin").ToList();
            Assert.Equal(target.Id, Assert.Single(activeAdmins).Id);
        }
        finally
        {
            // Leave the seeded admin able to log in for the other test in this collection.
            await using var cleanup = new MySqlConnection(ConnectionString());
            await cleanup.OpenAsync();
            await using var command = new MySqlCommand(
                "UPDATE users SET IsActive = 1 WHERE Email = @email", cleanup);
            command.Parameters.AddWithValue("@email", MySqlApiFactory.AdminEmail);
            await command.ExecuteNonQueryAsync();
        }
    }

    private HttpClient SignedAdminClient()
    {
        // A token signed by the app for an admin that is not in the database: authorization
        // reads only the token's role, and the seeded admin may already be deactivated here.
        string token;
        using (var scope = factory.Services.CreateScope())
        {
            var generator = scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>();
            token = generator.Generate(new User("guard-test@rentalmanager.local", "hash", "Guard test", UserRole.Admin)).Token;
        }

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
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

    private static async Task<UserDto> CreateUserAsync(HttpClient admin, string email, string role)
    {
        var created = await admin.PostAsJsonAsync(
            "/api/users", new CreateUserRequest(email, "Guard race user", Password, role));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var user = await created.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(user);

        return user;
    }

    private static async Task<UserDto> CreateAdminAsync(HttpClient admin, string email)
    {
        var created = await admin.PostAsJsonAsync(
            "/api/users", new CreateUserRequest(email, "Guard race admin", Password, "Admin"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var user = await created.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(user);

        return user;
    }

    private static async Task<List<UserDto>> ListUsersAsync(HttpClient admin)
    {
        var page = await admin.GetFromJsonAsync<PagedResult<UserDto>>("/api/users?page=1&pageSize=100");
        Assert.NotNull(page);
        Assert.True(page.TotalCount <= page.Items.Count, "More users than one page holds.");

        return page.Items.ToList();
    }

    private async Task<HttpClient> LoggedInClientAsync(string email)
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(body);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", body.AccessToken);

        return client;
    }
}
