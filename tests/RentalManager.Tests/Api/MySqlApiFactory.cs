using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.MySql;

namespace RentalManager.Tests.Api;

/// <summary>
/// Runs the API against a real MySQL container so tests can rely on unique
/// indexes, transactions and row locks, which the in-memory provider ignores.
/// Every test class that uses this factory must be in the "MySql" collection:
/// the settings below are process-wide environment variables, and <see cref="ApiFactory"/>
/// sets its own connection string the same way.
/// </summary>
public class MySqlApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@rentalmanager.local";
    public const string AdminPassword = "integration-test-password";

    private const string Database = "rentalmanager_test";

    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4")
        .WithDatabase(Database)
        .WithUsername("rentalmanager")
        .WithPassword("integration-test-database-password")
        .Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var settings = new Dictionary<string, string>
        {
            // The real provider is kept on purpose: the host applies the real migrations.
            ["ConnectionStrings__MySql"] = _container.GetConnectionString(),
            ["Jwt__Key"] = "integration-test-key-long-enough-for-hs256-algorithms",
            ["Jwt__Issuer"] = "RentalManager",
            ["Jwt__Audience"] = "RentalManagerClients",
            ["Swagger__Enabled"] = "false",
            ["Seed__AdminEmail"] = AdminEmail,
            ["Seed__AdminPassword"] = AdminPassword
        };

        foreach (var (key, value) in settings)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await _container.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
    }
}

/// <summary>
/// Groups every MySQL test class, and shares one container between them.
/// Parallelization is off so the process-wide environment variables above are
/// never overwritten while the in-memory API tests are starting a host.
/// </summary>
[CollectionDefinition("MySql", DisableParallelization = true)]
public class MySqlCollection : ICollectionFixture<MySqlApiFactory>
{
}
