using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wayfarer.Models.Configuration;

/// <summary>Reads the existing PlanningPhotos migration columns with the editor's saved target rows.</summary>
internal sealed class PlanningPhotoLifetimeConfiguration :
    IEntityTypeConfiguration<Region>, IEntityTypeConfiguration<Place>, IEntityTypeConfiguration<Area>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Region> builder) =>
        builder.Property(region => region.PhotoInstanceId).HasDefaultValueSql("gen_random_uuid()");

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Place> builder) =>
        builder.Property(place => place.PhotoInstanceId).HasDefaultValueSql("gen_random_uuid()");

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Area> builder) =>
        builder.Property(area => area.PhotoInstanceId).HasDefaultValueSql("gen_random_uuid()");
}
