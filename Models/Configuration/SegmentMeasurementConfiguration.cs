using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wayfarer.Models.Configuration;

/// <summary>Maps the persisted segment measurement-provenance contract.</summary>
public sealed class SegmentMeasurementConfiguration : IEntityTypeConfiguration<Segment>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Segment> builder)
    {
        // PostgreSQL supplies xmin; this is a concurrency mapping, not an application column.
        builder.Property(segment => segment.RowVersion)
            .HasColumnName("xmin").IsRowVersion().ValueGeneratedOnAddOrUpdate();

        builder.Property(segment => segment.EstimatedDurationSource)
            .HasConversion<int>()
            .HasDefaultValue(EstimatedDurationSource.Automatic)
            .IsRequired();

        builder.Property(segment => segment.ProviderRouteDigest).HasMaxLength(71);
        builder.ToTable(table => table.HasCheckConstraint(
            "CK_Segments_ProviderDurationBasis",
            """
            ("ProviderAutomaticTicks" IS NULL AND "ProviderRouteDigest" IS NULL) OR
            ("ProviderAutomaticTicks" IS NOT NULL AND "ProviderRouteDigest" IS NOT NULL AND
                "ProviderAutomaticTicks" >= 0 AND "ProviderAutomaticTicks" % 10 = 0 AND
                "ProviderRouteDigest" ~ '^sha256:[0-9a-f]{64}$')
            """));

        builder.ToTable(table => table.HasCheckConstraint(
            "CK_Segments_EstimatedDurationSource",
            "\"EstimatedDurationSource\" IN (0, 1)"));
    }
}
