using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wayfarer.Models.Configuration;

/// <summary>Database-generated root lifecycle and freshness values.</summary>
public sealed class TripRootConfiguration : IEntityTypeConfiguration<Trip>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Trip> trip)
    {
        trip.Property(t => t.UpdatedAt).IsRequired().HasDefaultValueSql("CURRENT_TIMESTAMP");
        trip.Property(t => t.TripInstanceId).HasDefaultValueSql("gen_random_uuid()");
    }
}
