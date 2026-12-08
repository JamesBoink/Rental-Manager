using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace RentalManager.Tests.Api;

public class StartupGuardTests
{
    private const string DefaultAdminPassword = "dev-password-2026";

    [Fact]
    public void TheDefaultAdminPasswordIsRefusedOutsideDevelopment()
    {
        using var factory = new ApiFactory();
        using var production = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Seed:AdminPassword"] = DefaultAdminPassword
                }));
        });

        var error = Assert.ThrowsAny<Exception>(() => production.CreateClient());

        Assert.Contains("Seed:AdminPassword", error.ToString());
    }

    [Fact]
    public async Task TheDefaultAdminPasswordIsAllowedInDevelopment()
    {
        using var factory = new ApiFactory();
        using var development = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Seed:AdminPassword"] = DefaultAdminPassword
                }));
        });

        var client = development.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task TheDefaultAdminPasswordIsAllowedOutsideDevelopmentWhenExplicitlyAllowed()
    {
        using var factory = new ApiFactory();
        using var production = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Seed:AdminPassword"] = DefaultAdminPassword,
                    ["Seed:AllowDefaultPassword"] = "true"
                }));
        });

        var client = production.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task AnotherAdminPasswordStartsOutsideDevelopment()
    {
        using var factory = new ApiFactory();
        using var production = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Seed:AdminPassword"] = "a-strong-production-password-2026"
                }));
        });

        var client = production.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }
}
