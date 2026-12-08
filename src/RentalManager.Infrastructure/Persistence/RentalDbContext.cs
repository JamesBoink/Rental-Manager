using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using RentalManager.Domain.Entities;

namespace RentalManager.Infrastructure.Persistence;

public class RentalDbContext(DbContextOptions<RentalDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<EquipmentCategory> EquipmentCategories => Set<EquipmentCategory>();

    public DbSet<EquipmentItem> EquipmentItems => Set<EquipmentItem>();

    public DbSet<Reservation> Reservations => Set<Reservation>();

    public DbSet<ReservationCounter> ReservationCounters => Set<ReservationCounter>();

    public DbSet<ReservationLine> ReservationLines => Set<ReservationLine>();

    public DbSet<User> Users => Set<User>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // MySQL datetime columns store no kind, so a value read back is Unspecified and the
        // rest of the application cannot tell an instant from a wall-clock time. Everything
        // stored is UTC, so a Local value is converted on the way in and every value is
        // marked Utc on the way out.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeKindConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeKindConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RentalDbContext).Assembly);
    }
}

internal sealed class UtcDateTimeKindConverter() : ValueConverter<DateTime, DateTime>(
    value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

internal sealed class NullableUtcDateTimeKindConverter() : ValueConverter<DateTime?, DateTime?>(
    value => value.HasValue && value.Value.Kind == DateTimeKind.Local
        ? value.Value.ToUniversalTime()
        : value,
    value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : value);
