using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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
        var segment = await SegmentReceiptEffects.WithRoute(db.Segments).AsTracking().SingleAsync(row => row.Id == original.Id);
        segment.RouteProvider = "geoapify";
        segment.RouteStorageMode = "persistent";
        segment.RouteMappingMode = "walk";
        segment.RouteInstructionsJson = "[]";
        SegmentProviderDuration.Assign(segment, 121254330);
        Assert.Equal(121254330, segment.ProviderAutomaticTicks);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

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
        Assert.NotEqual(segment.ProviderRouteDigest, saved.ProviderRouteDigest);

        async Task<string> DestinationStateAsync() =>
            JsonSerializer.Serialize(TripCompositionSnapshot.Project(await Load(db, destination.Id), true), TripCompositionSnapshot.Json);
    }
}
