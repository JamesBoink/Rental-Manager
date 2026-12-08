using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using RentalManager.Application.Contracts;

namespace RentalManager.Tests.Api;

/// <summary>
/// A request that gives up waiting for a row lock must answer 409 "try again" on every
/// path, including the ones that do not lock on purpose. Here another connection holds an
/// equipment row while the item is renamed. The server's lock wait timeout is lowered to
/// 2 seconds for the test and set back to MySQL's default (50) afterwards, and the
/// connection pools are cleared both times so the app's sessions pick the value up.
/// </summary>
[Collection("MySql")]
[Trait("Category", "MySql")]
public class MySqlLockTimeoutTests(MySqlApiFactory factory)
{
    [Fact]
    public async Task ALockWaitTimeoutOnAnUnlockedPathReturnsConflict()
    {
        var client = await ApiClientHelpers.AdminClientAsync(factory);
        var seeded = await client.GetFromJsonAsync<EquipmentDto>("/api/equipment/1");
        var name = $"Lock timeout item {Guid.NewGuid():N}";
        var created = await client.PostAsJsonAsync("/api/equipment", new CreateEquipmentRequest(
            seeded!.CategoryId, name, 50.00m, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var equipment = await created.Content.ReadFromJsonAsync<EquipmentDto>();

        await SetLockWaitTimeoutAsync(2);

        try
        {
            await using var other = new MySqlConnection(ConnectionString());
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync();
            await using (var command = new MySqlCommand(
                "SELECT Id FROM equipment_items WHERE Id = @id FOR UPDATE", other, transaction))
            {
                command.Parameters.AddWithValue("@id", equipment!.Id);
                await command.ExecuteScalarAsync();
            }

            var rename = await client.PutAsJsonAsync(
                $"/api/equipment/{equipment.Id}", new UpdateEquipmentRequest(name + " renamed", 50.00m, null));

            Assert.Equal(HttpStatusCode.Conflict, rename.StatusCode);
            var problem = await rename.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Lock wait timeout", problem);
        }
        finally
        {
            await SetLockWaitTimeoutAsync(50);
        }
    }

    private string ConnectionString() =>
        factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("MySql")!;

    private async Task SetLockWaitTimeoutAsync(int seconds)
    {
        // A global variable needs an administrative account; the container's root user has
        // the same password as the application user.
        var root = new MySqlConnectionStringBuilder(ConnectionString()) { UserID = "root" };

        await using (var connection = new MySqlConnection(root.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new MySqlCommand($"SET GLOBAL innodb_lock_wait_timeout = {seconds}", connection);
            await command.ExecuteNonQueryAsync();
        }

        await MySqlConnection.ClearAllPoolsAsync();
    }
}
