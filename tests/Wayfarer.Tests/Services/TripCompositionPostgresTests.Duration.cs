using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Services;

public sealed partial class TripCompositionPostgresTests
{
    /// <summary>A basis-only source change invalidates reviewed Copy. A new review rebinds the exact total privately.</summary>
    [PostgresFact]
    public async Task Copy_RefusesBasisOnlyDriftAndRebindsFreshReviewedEvidence()
    {
        var destination = await Seed();
        var source = await Seed(destination.UserId);
        var original = source.Segments.Single();
        await using var db = fixture.CreateContext();
        var sourceBinding = await QualifySourceAsync(db, original.Id);

        var destinationPlaces = destination.Regions.Single().Places.ToDictionary(place => place.Name);
        var anchors = source.Regions.Single().Places.Where(place => place.Location != null)
            .Select(place =>
            {
                var mapped = destinationPlaces[place.Name];
                return new TripCompositionAnchor(place.Id, mapped.Id, mapped.RegionId, [mapped.Location!.X, mapped.Location.Y]);
            }).ToArray();
        var originalOrder = destination.Segments.Select(row => new TripCompositionOrderOriginal(row.Id, row.DisplayOrder)).ToArray();
        TripCompositionItem[] items = [new("segment", original.Id, "copy", Separate: true, Anchors: anchors, Placement: new(originalOrder))];

        var review = await CopyReview(db, destination.UserId, source.Id, destination.Id);
        await db.Segments.Where(row => row.Id == original.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ProviderAutomaticTicks, 231254330));
        var before = await DestinationStateAsync();
        var refused = await Assert.ThrowsAsync<TripMetadataMutationRejected>(() => Copy(db, destination.UserId, review with { Items = items }));
        Assert.Equal("copy-source-stale", refused.Code);
        Assert.Equal(before, await DestinationStateAsync());

        var fresh = await CopyReview(db, destination.UserId, source.Id, destination.Id);
        var applied = Assert.IsType<TripCompositionApplied>(await Copy(db, destination.UserId, fresh with { Items = items }));
        Assert.DoesNotContain("providerAutomaticTicks", JsonSerializer.Serialize(applied, TripCompositionSnapshot.Json));
        var saved = await SegmentReceiptEffects.WithRoute(db.Segments)
            .SingleAsync(row => row.TripId == destination.Id && row.Id != destination.Segments.Single().Id);
        Assert.Equal(original.EstimatedDuration?.Ticks, saved.EstimatedDuration?.Ticks);
        Assert.Equal(231254330, SegmentProviderDuration.QualifiedTicks(saved));
        Assert.NotEqual(sourceBinding, saved.ProviderRouteDigest);

        async Task<string> DestinationStateAsync() =>
            JsonSerializer.Serialize(TripCompositionSnapshot.Project(await Load(db, destination.Id), true), TripCompositionSnapshot.Json);
    }

    /// <summary>Uses the captured total after live drift. Missing evidence and inexact anchor remaps never grant a basis.</summary>
    [PostgresTheory]
    [InlineData("captured", 121254330L)]
    [InlineData("legacy", null)]
    [InlineData("offset", null)]
    public async Task Compose_AdoptsOnlyItsPrivateExactRetainedDurationEvidence(string variant, long? expectedTicks)
    {
        var a = await Seed();
        var b = await Seed(a.UserId);
        var source = b.Segments.Single();
        await using var db = fixture.CreateContext();
        var binding = await QualifySourceAsync(db, source.Id);
        var created = await StartSelection(db, a, b);
        var workspaceId = created.CompositionId!.Value;
        var stored = await db.Set<TripComposition>().AsNoTracking().SingleAsync(row => row.Id == workspaceId);
        Assert.Contains(binding, stored.ProviderDurationB);
        Assert.DoesNotContain(binding, stored.SnapshotB);
        if (variant == "legacy")
            await db.Set<TripComposition>().Where(row => row.Id == workspaceId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ProviderDurationB, (string?)null));
        await db.Segments.Where(row => row.Id == source.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ProviderAutomaticTicks, 231254330));

        var destination = await Load(db, created.TripId);
        var places = destination.Regions.Single().Places.ToDictionary(place => place.Name);
        if (variant == "offset")
        {
            var start = places["Start"];
            var point = new Point(start.Location!.X + 0.00000001, start.Location.Y) { SRID = 4326 };
            await db.Places.Where(row => row.Id == start.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Location, point));
            start.Location = point;
        }
        var anchors = b.Regions.Single().Places.Where(place => place.Location != null).Select(place =>
        {
            var mapped = places[place.Name];
            return new TripCompositionAnchor(place.Id, mapped.Id, mapped.RegionId, [mapped.Location!.X, mapped.Location.Y]);
        }).ToArray();
        var order = destination.Segments.Select(row => new TripCompositionOrderOriginal(row.Id, row.DisplayOrder)).ToArray();
        var applied = await Select(db, a.UserId, created, "b",
            [new("segment", source.Id, "copy", Name: "Captured route", Anchors: anchors, Placement: new(order))]);
        Assert.DoesNotContain("providerAutomaticTicks", JsonSerializer.Serialize(applied, TripCompositionSnapshot.Json));
        var saved = await SegmentReceiptEffects.WithRoute(db.Segments)
            .SingleAsync(row => row.TripId == created.TripId && row.Title == "Captured route");
        Assert.Equal(source.EstimatedDuration, saved.EstimatedDuration);
        Assert.Equal(expectedTicks, SegmentProviderDuration.QualifiedTicks(saved));
        Assert.NotEqual(binding, saved.ProviderRouteDigest);
        await new TripCompositionService(db).FinishAsync(a.UserId, workspaceId);
        Assert.Null((await db.Set<TripComposition>().AsNoTracking().SingleAsync(row => row.Id == workspaceId)).ProviderDurationB);
    }

    /// <summary>Installs a valid independent basis under the fixture's exact active Manual value.</summary>
    private static async Task<string> QualifySourceAsync(ApplicationDbContext db, Guid id)
    {
        var segment = await SegmentReceiptEffects.WithRoute(db.Segments).AsTracking().SingleAsync(row => row.Id == id);
        segment.RouteProvider = "geoapify";
        segment.RouteStorageMode = "persistent";
        segment.RouteMappingMode = "walk";
        segment.RouteInstructionsJson = "[]";
        SegmentProviderDuration.Assign(segment, 121254330);
        Assert.Equal(121254330, segment.ProviderAutomaticTicks);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return Assert.IsType<string>(segment.ProviderRouteDigest);
    }

}
