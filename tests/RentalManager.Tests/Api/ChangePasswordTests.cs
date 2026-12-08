using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// These tests change the seeded admin password, so each one builds its own factory
/// and database instead of sharing the fixture the other auth tests log in to.
/// </summary>
public class ChangePasswordTests
{
    private const string AdminEmail = "admin@rentalmanager.local";
    private const string AdminPassword = "integration-test-password";
    private const string NewPassword = "a-brand-new-password-1";

    [Fact]
    public async Task WrongCurrentPasswordReturnsBadRequestAndKeepsTheOldPassword()
    {
        using var factory = new ApiFactory();
        var client = await SignedInClientAsync(factory);

        var response = await client.PostAsJsonAsync(
            "/api/auth/change-password",
            new ChangePasswordRequest("definitely-not-the-password", NewPassword));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task CorrectCurrentPasswordReturnsNoContentAndSwapsThePasswordThatLogsIn()
    {
        using var factory = new ApiFactory();
        var client = await SignedInClientAsync(factory);

        var response = await client.PostAsJsonAsync(
            "/api/auth/change-password",
            new ChangePasswordRequest(AdminPassword, NewPassword));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task NewPasswordShorterThanTwelveCharactersIsRejected()
    {
        using var factory = new ApiFactory();
        var client = await SignedInClientAsync(factory);

        var response = await client.PostAsJsonAsync(
            "/api/auth/change-password",
            new ChangePasswordRequest(AdminPassword, "eleven-char"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task NewPasswordEqualToTheCurrentOneIsRejected()
    {
        using var factory = new ApiFactory();
        var client = await SignedInClientAsync(factory);

        var response = await client.PostAsJsonAsync(
            "/api/auth/change-password",
            new ChangePasswordRequest(AdminPassword, AdminPassword));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ChangingPasswordWithoutSigningInIsRejected()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/auth/change-password",
            new ChangePasswordRequest(AdminPassword, NewPassword));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, AdminPassword)).StatusCode);
    }

    private static async Task<HttpClient> SignedInClientAsync(ApiFactory factory)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(AdminEmail, AdminPassword));

        var body = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(body);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);

        return client;
    }

    private static async Task<HttpResponseMessage> LoginAsync(ApiFactory factory, string password)
    {
        var client = factory.CreateClient();

        return await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(AdminEmail, password));
    }
}
