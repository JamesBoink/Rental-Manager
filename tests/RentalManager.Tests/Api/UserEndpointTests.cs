using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

public class UserEndpointTests : IClassFixture<ApiFactory>
{
    private const string AdminEmail = "admin@rentalmanager.local";

    private readonly ApiFactory _factory;

    public UserEndpointTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AnonymousCallersCannotListUsers()
    {
        var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task AdminCanCreateStaffAndManagerAndListThem()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var staff = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("warehouse.staff@rentalmanager.local", "Warehouse staff", "staff-password-1", "Staff"));

        Assert.Equal(HttpStatusCode.Created, staff.StatusCode);
        var staffBody = await staff.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(staffBody);
        Assert.Equal("warehouse.staff@rentalmanager.local", staffBody.Email);
        Assert.Equal("Warehouse staff", staffBody.DisplayName);
        Assert.Equal("Staff", staffBody.Role);
        Assert.True(staffBody.IsActive);

        var manager = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("branch.manager@rentalmanager.local", "Branch manager", "manager-password-1", "manager"));

        Assert.Equal(HttpStatusCode.Created, manager.StatusCode);
        var managerBody = await manager.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(managerBody);
        Assert.Equal("Manager", managerBody.Role);

        var list = await client.GetFromJsonAsync<PagedResult<UserDto>>("/api/users?page=1&pageSize=100");
        Assert.NotNull(list);
        Assert.Contains(list.Items, x => x.Email == AdminEmail && x.Role == "Admin");
        Assert.Contains(list.Items, x => x.Email == "warehouse.staff@rentalmanager.local");
        Assert.Contains(list.Items, x => x.Email == "branch.manager@rentalmanager.local");
    }

    [Fact]
    public async Task CreatedUsersCanLogInButCannotListUsers()
    {
        var admin = await ApiClientHelpers.AdminClientAsync(_factory);
        const string password = "created-user-password-1";

        var users = new[]
        {
            (Email: "Mixed.Case.Staff@rentalmanager.local", Role: "Staff"),
            (Email: "login.manager@rentalmanager.local", Role: "Manager")
        };

        foreach (var user in users)
        {
            var created = await admin.PostAsJsonAsync(
                "/api/users",
                new CreateUserRequest(user.Email, "Created user", password, user.Role));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

            var client = _factory.CreateClient();
            var login = await client.PostAsJsonAsync(
                "/api/auth/login",
                new LoginRequest(user.Email.ToLowerInvariant(), password));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);

            var body = await login.Content.ReadFromJsonAsync<LoginResponse>();
            Assert.NotNull(body);
            Assert.Equal(user.Role, body.User.Role);

            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", body.AccessToken);

            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users")).StatusCode);

            var create = await client.PostAsJsonAsync(
                "/api/users",
                new CreateUserRequest("sneaky@rentalmanager.local", "Sneaky", password, "Admin"));
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        }
    }

    [Fact]
    public async Task UserCreatedWithAMixedCaseEmailCanLogInWithTheEmailAsTyped()
    {
        var admin = await ApiClientHelpers.AdminClientAsync(_factory);
        const string email = "Typed.As.Entered@RentalManager.Local";
        const string password = "mixed-case-password-1";

        var created = await admin.PostAsJsonAsync(
            "/api/users", new CreateUserRequest(email, "Mixed case user", password, "Staff"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var login = await LoginAsync(_factory, email, password);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task DuplicateEmailReturnsConflict()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var first = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("duplicate.user@rentalmanager.local", "First", "duplicate-password-1", "Staff"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var duplicate = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("  DUPLICATE.USER@rentalmanager.local  ", "Second", "duplicate-password-2", "Manager"));

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    // The role and deactivation tests change or remove the seeded admin, so each one
    // builds its own factory and database instead of sharing the fixture above.
    [Fact]
    public async Task DemotingTheOnlyAdminIsRejected()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);

        var response = await client.PatchAsJsonAsync(
            $"/api/users/{await AdminIdAsync(client)}/role",
            new ChangeRoleRequest("Manager"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("At least one active admin is required.", await response.Content.ReadAsStringAsync());
        Assert.Equal("Admin", (await FindUserAsync(client, AdminEmail)).Role);
    }

    [Fact]
    public async Task DeactivatingTheOnlyAdminIsRejected()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);

        var response = await client.PostAsync(
            $"/api/users/{await AdminIdAsync(client)}/deactivate",
            null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("At least one active admin is required.", await response.Content.ReadAsStringAsync());

        var admin = await FindUserAsync(client, AdminEmail);
        Assert.True(admin.IsActive);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, AdminEmail, "integration-test-password")).StatusCode);
    }

    [Fact]
    public async Task AnAdminCanBeDemotedWhenAnotherAdminRemains()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        await CreateSecondAdminAsync(client);

        var response = await client.PatchAsJsonAsync(
            $"/api/users/{await AdminIdAsync(client)}/role",
            new ChangeRoleRequest("manager"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(body);
        Assert.Equal("Manager", body.Role);
        Assert.True(body.IsActive);

        Assert.Equal("Manager", (await FindUserAsync(client, AdminEmail)).Role);
    }

    [Fact]
    public async Task AnAdminCanBeDeactivatedWhenAnotherAdminRemains()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        await CreateSecondAdminAsync(client);

        var response = await client.PostAsync(
            $"/api/users/{await AdminIdAsync(client)}/deactivate",
            null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await FindUserAsync(client, AdminEmail)).IsActive);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await LoginAsync(factory, AdminEmail, "integration-test-password")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await LoginAsync(factory, SecondAdminEmail, SecondAdminPassword)).StatusCode);
    }

    [Fact]
    public async Task DeactivatingAnInactiveUserChangesNothingAndKeepsTheSecondAdmin()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var created = await CreateSecondAdminAsync(client);

        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/users/{created.Id}/deactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/users/{created.Id}/deactivate", null)).StatusCode);

        Assert.False((await FindUserAsync(client, SecondAdminEmail)).IsActive);
        Assert.True((await FindUserAsync(client, AdminEmail)).IsActive);
    }

    [Fact]
    public async Task DeactivatedUserCannotLogIn()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        const string email = "soon.inactive@rentalmanager.local";
        const string password = "soon-inactive-password";

        var created = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(email, "Soon inactive", password, "Staff"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, email, password)).StatusCode);

        var user = await FindUserAsync(client, email);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsync($"/api/users/{user.Id}/deactivate", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, email, password)).StatusCode);
    }

    [Fact]
    public async Task ChangingTheRoleOfAMissingUserReturnsNotFound()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync("/api/users/9999/role", new ChangeRoleRequest("Staff"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync("/api/users/9999/deactivate", null)).StatusCode);
    }

    [Fact]
    public async Task AnUnknownRoleIsRejected()
    {
        using var factory = new ApiFactory();
        var client = await ApiClientHelpers.AdminClientAsync(factory);

        var response = await client.PatchAsJsonAsync(
            $"/api/users/{await AdminIdAsync(client)}/role",
            new ChangeRoleRequest("Owner"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Admin", (await FindUserAsync(client, AdminEmail)).Role);
    }

    [Fact]
    public async Task InvalidUserRequestsAreRejected()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var shortPassword = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("short.password@rentalmanager.local", "Short", "eleven-char", "Staff"));
        Assert.Equal(HttpStatusCode.BadRequest, shortPassword.StatusCode);

        var unknownRole = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("unknown.role@rentalmanager.local", "Unknown", "unknown-role-password", "Owner"));
        Assert.Equal(HttpStatusCode.BadRequest, unknownRole.StatusCode);

        var badEmail = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest("not-an-email", "Bad mail", "bad-email-password", "Staff"));
        Assert.Equal(HttpStatusCode.BadRequest, badEmail.StatusCode);
    }

    private const string SecondAdminEmail = "second.admin@rentalmanager.local";
    private const string SecondAdminPassword = "second-admin-password";

    private static async Task<UserDto> CreateSecondAdminAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(SecondAdminEmail, "Second admin", SecondAdminPassword, "Admin"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = await response.Content.ReadFromJsonAsync<UserDto>();
        Assert.NotNull(created);
        Assert.Equal("Admin", created.Role);

        return created;
    }

    private static async Task<int> AdminIdAsync(HttpClient client) =>
        (await FindUserAsync(client, AdminEmail)).Id;

    private static async Task<UserDto> FindUserAsync(HttpClient client, string email)
    {
        var list = await client.GetFromJsonAsync<PagedResult<UserDto>>("/api/users?page=1&pageSize=100");
        Assert.NotNull(list);

        return list.Items.Single(x => x.Email == email);
    }

    private static async Task<HttpResponseMessage> LoginAsync(
        ApiFactory factory, string email, string password) =>
        await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
}
