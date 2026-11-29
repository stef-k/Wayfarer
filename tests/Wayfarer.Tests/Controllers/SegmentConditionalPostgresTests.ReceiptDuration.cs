using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Tests.Services;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class SegmentConditionalPostgresTests
{
    /// <summary>Both protected lanes use an unchanged valid line even when a historical Via cannot provide coordinates.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receipt_DurationUsesSameSavedLineDespiteUnusableVia(bool web)
    {
        var seed = await SeedAsync();
        var id = seed.SegmentId!.Value;
        await using var db = fixture.CreateContext();
        var segment = await SegmentReceiptEffects.WithRoute(db.Segments).AsTracking().SingleAsync(row => row.Id == id);
        SegmentRouteProvenance.Clear(segment);
        await db.SaveChangesAsync();
        var via = segment.Waypoints.Single(row => row.Position == 0);
        await db.Places.Where(row => row.Id == via.PlaceId).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Location, new Point(22, double.NaN) { SRID = 4326 }));
        db.ChangeTracker.Clear();
        await using var app = await StartAsync(db);
        using var browser = await WebAsync(app, seed.UserId);
        browser.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
        browser.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "4");
        using var bearer = Bearer(app, seed.UserId);
        var path = $"/api/trips/{seed.TripId}";
        var editor = $"{path}/editor";
        var mobile = $"{path}/conditional/segments";
        var expectedTicks = SegmentMeasurementCalculator.CalculateAutomaticDuration(
            SegmentMeasurementCalculator.CalculateDistance(segment.RouteGeometry!.Coordinates).UnroundedMetres,
            segment.TransportProfile!.PlanningSpeedKmh!.Value).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var start = SegmentReceiptEffects.GeometryDigest(segment.RouteGeometry);

        foreach (var change in new object[] { new { kind = "setManual", minutes = 2d },
                     new { kind = "resetAutomatic" }, new { kind = "resetAutomatic" } })
        {
            var graph = await browser.GetFromJsonAsync<JsonElement>(editor);
            var originals = graph.GetProperty("segmentReceiptOriginals");
            var owner = originals.GetProperty("durations").GetProperty(id.ToString());
            Assert.Equal("profileDerivable", owner.GetProperty("savedInputs").GetString());
            Assert.True(owner.GetProperty("canSetManual").GetBoolean());
            Assert.True(owner.GetProperty("canResetAutomatic").GetBoolean());
            var anchors = originals.GetProperty("anchors");
            Assert.Equal("unusable", anchors.EnumerateArray().Single(anchor => anchor.GetProperty("placeId").GetGuid() == via.PlaceId)
                .GetProperty("location").GetProperty("kind").GetString());

            var canonical = await SegmentReceiptEffects.ReadAsync(db, id, default);
            var allowed = await bearer.GetFromJsonAsync<JsonElement>(mobile + "/originals");
            var bearerOwner = allowed.GetProperty("segments").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id).GetProperty("duration");
            Assert.Equal("profileDerivable", bearerOwner.GetProperty("savedInputs").GetString());
            var state = graph.GetProperty("segmentsById").GetProperty(id.ToString());
            var reset = JsonSerializer.SerializeToElement(change).GetProperty("kind").GetString() == "resetAutomatic";
            var repeated = reset && canonical.EstimatedDurationSource == EstimatedDurationSource.Automatic;
            var evidence = await DispatchDurationAsync(web, web ? browser : bearer, web ? editor : mobile, seed, id,
                change, web ? owner : bearerOwner, state, anchors, canonical);
            Assert.Equal(repeated ? "checkedNoOp" : "applied", evidence.GetProperty("state").GetString());
            var saved = evidence.GetProperty("result").GetProperty("segment");
            Assert.Equal(reset ? expectedTicks : "1200000000", saved.GetProperty("estimatedDurationTicks").GetString());
            Assert.Equal(start, saved.GetProperty("route").GetProperty("storedDigest").GetString());
            Assert.Equal(via.RouteVertexIndex, saved.GetProperty("waypoints")[0].GetProperty("routeVertexIndex").GetInt32());
            if (repeated) Assert.Equal(canonical.RowVersion, (await SegmentReceiptEffects.ReadAsync(db, id, default)).RowVersion);
        }
    }

    /// <summary>Uses the same frozen intent through the distinct protected PATCH and PUT routes.</summary>
    private static async Task<JsonElement> DispatchDurationAsync(bool web, HttpClient client, string root, SegmentSeed seed,
        Guid id, object change, JsonElement owner, JsonElement state, JsonElement anchors, Segment segment)
    {
        var durationToken = owner.GetProperty("durationToken").GetString();
        var kind = web ? "segment-save" : "segment-duration";
        var route = web ? $"{root}/segments/{id}/receipt" : $"{root}/{id}/duration/receipt";
        var references = SegmentReceiptEffects.Anchors(segment).Select(row => row.Id).ToHashSet();
        object payload = web ? new
        {
            expected = new { durationToken, anchors = anchors.EnumerateArray().Where(row => references.Contains(row.GetProperty("placeId").GetGuid())).ToArray() },
            value = new
            {
                contract = "segment-route-notes-1", originalRouteToken = state.GetProperty("originalRouteToken"),
                segment.FromPlaceId, segment.ToPlaceId,
                waypointPlaceIds = state.GetProperty("waypointPlaceIds"),
                waypointRouteVertexIndices = state.GetProperty("waypointRouteVertexIndices"),
                segment.Mode, estimatedDistanceKm = (double?)null, estimatedDurationMinutes = (double?)null,
                estimatedDurationSource = "Automatic", route = state.GetProperty("route"), durationChange = change
            }
        } : new { expected = new { durationToken }, change };
        var identity = new TripMetadataIdentity(TripMetadataIdentity.SegmentVersion, seed.UserId, web ? "web" : "bearer", kind,
            seed.TripId, "", default, default) { Target = new("segment", id) };
        using var response = await TripMetadataReceiptHttp.DispatchTypedAsync(client, identity, web ? HttpMethod.Put : HttpMethod.Patch,
            route, JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
