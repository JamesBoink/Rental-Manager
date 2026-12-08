using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using RentalManager.Application.Contracts;
using RentalManager.Infrastructure.Persistence;

namespace RentalManager.Tests.Api;

public class SeedDataTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    [Fact]
    public async Task RenamedCategoryIsNotSeededAgainOnTheNextStartup()
    {
        var client = await ApiClientHelpers.AdminClientAsync(_factory);

        var renamed = await client.PutAsJsonAsync(
            "/api/categories/1", new UpdateCategoryRequest("Tools", "Renamed by hand"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
            await initializer.MigrateAsync();
        }

        var categories = await client.GetFromJsonAsync<PagedResult<CategoryDto>>("/api/categories");

        Assert.NotNull(categories);
        Assert.Equal(3, categories.TotalCount);
        Assert.DoesNotContain(categories.Items, x => x.Name == "Power tools");
    }

    public void Dispose()
    {
        _factory.Dispose();
        GC.SuppressFinalize(this);
    }
}
