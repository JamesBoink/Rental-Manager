using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RentalManager.Domain.Entities;

namespace RentalManager.Infrastructure.Persistence.Configurations;

public class ReservationCounterConfiguration : IEntityTypeConfiguration<ReservationCounter>
{
    public void Configure(EntityTypeBuilder<ReservationCounter> builder)
    {
        builder.ToTable("reservation_counters");

        builder.HasKey(x => x.Year);

        builder.Property(x => x.Year).ValueGeneratedNever();
    }
}
