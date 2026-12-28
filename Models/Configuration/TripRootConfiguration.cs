using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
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

        // Only the locked native replacement SQL may change this, even for detached full updates.
        var marker = trip.Property(t => t.ReplacementId).HasDefaultValueSql("gen_random_uuid()");
        marker.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        marker.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
    }
}
