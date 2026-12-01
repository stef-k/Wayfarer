using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Removing a fallback route records its old anchors and Via after the workspace has been finished.</summary>
    [PostgresFact]
    public async Task LifecycleApply_RecoversRemovedFallbackRouteAfterFinish()
    {
        var source = await SeedAsync();
        await using var verify = fixture.CreateContext();
        var (sourceSegment, _) = await AddFallbackRouteAsync(verify, source);
        await using var app = await StartAsync(verify);
        using var client = Bearer(app, source.UserId);
        var startBody = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, sourceA = source.Id, sourceB = source.Id });
        var (startPath, startPermit) = await IssueLifecycleAsync(client, "compose-start", source.UserId, [source.Id, source.Id], startBody);
        using var start = await SendLifecycleAsync(client, startPath, startPermit, startBody);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var opened = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
        var workspace = opened.GetProperty("compositionId").GetGuid();
        var destination = opened.GetProperty("tripId").GetGuid();
        var target = await verify.Segments.Include(segment => segment.Waypoints).AsNoTracking()
            .SingleAsync(segment => segment.TripId == destination);
        var via = Assert.Single(target.Waypoints).PlaceId;
        var item = new
        {
            kind = "segment", sourceId = sourceSegment.Id, decision = "remove", destinationId = target.Id,
            expectedDecision = new { destinationId = target.Id, decision = "included" },
            original = TripCompositionFieldValues.Element(new
            {
                content = TripCompositionFieldValues.Route(target), planning = target.Planning,
                notes = TripCompositionFieldValues.Current(target, "notes"), title = target.Title
            })
        };
        var body = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, compositionId = workspace, source = "a", items = new[] { item } });
        var (path, permit) = await IssueLifecycleAsync(client, "compose-apply", source.UserId, [workspace], body);
        using var applied = await SendLifecycleAsync(client, path, permit, body);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.False(await verify.Segments.AnyAsync(row => row.Id == target.Id));
        Assert.False(await verify.Set<SegmentWaypoint>().AnyAsync(row => row.SegmentId == target.Id));
        Assert.True(await verify.Places.AnyAsync(row => row.Id == via));
        Assert.True(await verify.Segments.AnyAsync(row => row.Id == sourceSegment.Id));

        var finishBody = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, compositionId = workspace });
        var (finishPath, finishPermit) = await IssueLifecycleAsync(client, "compose-finish", source.UserId, [workspace], finishBody);
        using var finish = await SendLifecycleAsync(client, finishPath, finishPermit, finishBody);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);

        using var lookup = await SendLifecycleAsync(client, path, permit);
        using var replay = await SendLifecycleAsync(client, path, permit, body);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var original = await applied.Content.ReadAsStringAsync();
        Assert.Equal(original, await lookup.Content.ReadAsStringAsync());
        Assert.Equal(original, await replay.Content.ReadAsStringAsync());
        var receipt = await lookup.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("applied", receipt.GetProperty("state").GetString());
        var removed = receipt.GetProperty("result").GetProperty("effects").EnumerateArray()
            .Single(row => row.GetProperty("kind").GetString() == "segment");
        Assert.Equal(target.Id, removed.GetProperty("id").GetGuid());
        Assert.Equal("removed", removed.GetProperty("effect").GetString());
        Assert.Equal(JsonValueKind.Null, removed.GetProperty("route").ValueKind);
        AssertFallbackRoute(removed.GetProperty("oldRoute"), target, via);
    }

    /// <summary>Copy projects the saved fallback Via and compares an unchanged fallback in the same destination.</summary>
    [PostgresFact]
    public async Task LifecycleCopy_ProjectsSavedFallbackRoute()
    {
        var source = await SeedAsync();
        await using var verify = fixture.CreateContext();
        var destination = new Trip { Id = Guid.NewGuid(), UserId = source.UserId, Name = "Destination" };
        fixture.RegisterTrip(destination.Id);
        verify.Trips.Add(destination);
        var (sourceSegment, sourcePlaces) = await AddFallbackRouteAsync(verify, source);
        var (existing, destinationPlaces) = await AddFallbackRouteAsync(verify, destination);
        await using var app = await StartAsync(verify);
        using var client = Bearer(app, source.UserId);
        using var preview = await client.GetAsync($"/api/trips/copy-preview?sourceTripId={source.Id:D}&destinationTripId={destination.Id:D}");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var reviewed = await preview.Content.ReadFromJsonAsync<JsonElement>();
        var anchors = sourcePlaces.Zip(destinationPlaces, (from, to) => new
        {
            sourceId = from.Id, destinationId = to.Id, regionId = to.RegionId, location = TripCompositionFieldValues.Pair(to.Location)
        }).ToArray();
        var item = new
        {
            kind = "segment", sourceId = sourceSegment.Id, decision = "copy", separate = true, anchors,
            placement = new { expected = new[] { new { id = existing.Id, displayOrder = existing.DisplayOrder } } }
        };
        var body = JsonSerializer.Serialize(new
        {
            receiptContract = TripLifecycleWire.Contract, sourceTripId = source.Id, destinationTripId = destination.Id,
            context = reviewed.GetProperty("context"), originals = reviewed.GetProperty("originals"), items = new[] { item }
        });
        var (path, permit) = await IssueLifecycleAsync(client, "copy", source.UserId, [source.Id, destination.Id], body);
        using var copied = await SendLifecycleAsync(client, path, permit, body);
        Assert.Equal(HttpStatusCode.OK, copied.StatusCode);
        var receipt = await copied.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("applied", receipt.GetProperty("state").GetString());
        var effect = receipt.GetProperty("result").GetProperty("effects").EnumerateArray()
            .Single(row => row.GetProperty("kind").GetString() == "segment");
        var saved = await verify.Segments.Include(row => row.Waypoints).AsNoTracking()
            .SingleAsync(row => row.TripId == destination.Id && row.Id != existing.Id);
        var via = Assert.Single(saved.Waypoints).PlaceId;
        Assert.Equal(destinationPlaces[1].Id, via);
        Assert.Equal(saved.Id, effect.GetProperty("id").GetGuid());
        Assert.Equal("created", effect.GetProperty("effect").GetString());
        AssertFallbackRoute(effect.GetProperty("route"), saved, via);
    }

    /// <summary>Creates a route with three distinct points and no stored custom geometry.</summary>
    private static async Task<(Segment Segment, Place[] Places)> AddFallbackRouteAsync(ApplicationDbContext db, Trip trip)
    {
        var region = new Region { Id = Guid.NewGuid(), UserId = trip.UserId, TripId = trip.Id, Name = "Route stops" };
        var places = Enumerable.Range(0, 3).Select(i => new Place
        {
            Id = Guid.NewGuid(), RegionId = region.Id, UserId = trip.UserId, Name = $"Stop {i}", DisplayOrder = i,
            Location = new Point(23 + i * 0.1, 37 + i * 0.1) { SRID = 4326 }
        }).ToArray();
        region.Places = places;
        var segment = new Segment
        {
            Id = Guid.NewGuid(), TripId = trip.Id, UserId = trip.UserId, FromPlaceId = places[0].Id, ToPlaceId = places[2].Id,
            DisplayOrder = 1, EstimatedDurationSource = EstimatedDurationSource.Manual, EstimatedDuration = TimeSpan.FromMinutes(10)
        };
        segment.Waypoints.Add(new() { SegmentId = segment.Id, PlaceId = places[1].Id, Position = 0 });
        db.Regions.Add(region);
        db.Segments.Add(segment);
        await db.SaveChangesAsync();
        return (segment, places);
    }

    /// <summary>Checks both endpoint and Via identities and the effective digest of the three-point fallback.</summary>
    private static void AssertFallbackRoute(JsonElement route, Segment segment, Guid via)
    {
        Assert.Equal(segment.Id, route.GetProperty("id").GetGuid());
        Assert.Equal(segment.FromPlaceId, route.GetProperty("fromPlaceId").GetGuid());
        Assert.Equal(segment.ToPlaceId, route.GetProperty("toPlaceId").GetGuid());
        var waypoint = Assert.Single(route.GetProperty("waypoints").EnumerateArray());
        Assert.Equal(via, waypoint.GetProperty("placeId").GetGuid());
        Assert.Equal(0, waypoint.GetProperty("position").GetInt32());
        Assert.Equal(3, route.GetProperty("anchors").GetArrayLength());
        var digest = route.GetProperty("route");
        Assert.Equal(JsonValueKind.Null, digest.GetProperty("storedDigest").ValueKind);
        var expected = new LineString([new(23, 37), new(23.1, 37.1), new(23.2, 37.2)]) { SRID = 4326 };
        Assert.Equal(SegmentReceiptEffects.GeometryDigest(expected), digest.GetProperty("effectiveDigest").GetString());
    }
}
