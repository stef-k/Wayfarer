using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlaceConditionalPostgresTests
{
    /// <summary>A collapsing pin is refused at preview and, with a fixture-only condition, at fenced apply without effects.</summary>
    [PostgresFact]
    public async Task CollapsedCustomRoute_PreviewAndLockedApplyAreUnapplied()
    {
        var from = await SeedAsync();
        var tripId = from.Region.TripId;
        var destination = new Point(23, 15) { SRID = 4326 };
        await using var db = fixture.CreateContext();
        await SeedCollapsibleRouteAsync(db, from, destination);
        var before = await CollapsedRouteStateAsync(from);
        await using var app = await StartAsync(db);
        using var bearer = Bearer(app, from.UserId);
        var previewPath = StructurePath(from, false, "coordinates") + "/prepare";
        var request = CoordinateRequest(from, false, destination.Y, destination.X);

        using var preview = await bearer.PostAsJsonAsync(previewPath, request);
        Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
        var problem = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("mutation-request-invalid", problem.GetProperty("code").GetString());
        var guidance = Assert.Single(problem.GetProperty("errors").GetProperty("location").EnumerateArray()).GetString();
        Assert.Contains("collapse a linked Segment", guidance);
        Assert.Contains("Choose a different pin location and preview again.", guidance);
        Assert.False(problem.TryGetProperty("conditionToken", out _));

        var condition = CoordinateRequest(from, false, from.Location!.Y, from.Location.X);
        await PrepareStructureAsync(bearer, from, false, "coordinates", condition);
        request["conditionToken"] = LockedApplyCondition(app.Services, from, destination, request, (string)condition["conditionToken"]!);
        request["reviewed"] = true;
        var identity = new TripMetadataIdentity(TripMetadataIdentity.StructureVersion, from.UserId, "bearer", "place-coordinates",
            tripId, "", Guid.Empty, default) { Target = new("place", from.Id) };
        var route = StructurePath(from, false, "coordinates") + "/receipt";
        var (permit, send) = await TripMetadataReceiptHttp.PrepareCorrelatedAsync(bearer, identity, HttpMethod.Post,
            route, JsonSerializer.Serialize(request, JsonSerializerOptions.Web));

        using var apply = await send();
        var refusal = await TripMetadataReceiptHttp.EvidenceAsync(apply, permit, "terminalUnapplied", 400);
        Assert.Equal("mutation-request-invalid", refusal.GetProperty("code").GetString());
        Assert.Equal("unapplied", refusal.GetProperty("historicalOutcome").GetString());
        Assert.False(refusal.GetProperty("futureEffects").GetBoolean());
        Assert.False(refusal.TryGetProperty("result", out _));
        using var lookup = await TripMetadataReceiptHttp.SendAsync(bearer, HttpMethod.Get,
            route + "/operations/" + permit.GetProperty("operationId").GetGuid(), permit, null);
        var observed = await TripMetadataReceiptHttp.EvidenceAsync(lookup, permit, "terminalUnapplied");
        Assert.True(JsonElement.DeepEquals(refusal, observed));

        Assert.Equal(before, await CollapsedRouteStateAsync(from));
        Assert.Empty(_warmup.Invocations);
        output.WriteLine("Preview 400 with location guidance and no condition. Locked apply 400 and original-proof lookup 200 share a terminalUnapplied receipt with futureEffects false. Stored graph and Trip freshness are unchanged. Zero warmups.");
    }

    /// <summary>Binds the refusal intent to the same material fingerprint using only the routed fixture's local protector.</summary>
    private static string LockedApplyCondition(IServiceProvider services, Place from, Point destination,
        Dictionary<string, object?> request, string noOpCondition)
    {
        // A no-op preview reads the same graph. Rebind only the candidate intent so normal dependency checks still run.
        var protector = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Wayfarer.PlaceCoordinates.Conditions.v1");
        using var approval = JsonDocument.Parse(protector.Unprotect(noOpCondition));
        var expected = JsonSerializer.SerializeToElement(request["expected"], PlaceStructuralRequest.Json);
        var intent = new PlaceStructuralRequest("coordinates", false, expected, default, null, [], destination, null, false);
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<LifecycleDependencyConfirmation>().IssuePlaceStructure(intent.Operation,
            from.UserId, from.Region.TripId, from.Id, intent.IntentFingerprint(), approval.RootElement.GetProperty("Fingerprint").GetString()!);
    }

    /// <summary>Seeds a valid [A, B, B] custom line and populated material that a real move could overwrite.</summary>
    private static async Task SeedCollapsibleRouteAsync(ApplicationDbContext db, Place original, Point destination)
    {
        var from = await db.Places.Include(p => p.Region).SingleAsync(p => p.Id == original.Id);
        var stamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        from.ResolvedFeatureName = "Retained feature";
        from.ResolvedFeatureType = "landmark";
        from.AddressEnrichmentProvider = "geoapify";
        from.AddressEnrichmentStorageMode = "persistent";
        from.AddressEnrichedAt = stamp;
        var via = new Place { Id = Guid.NewGuid(), Region = from.Region, UserId = from.UserId, Name = "Via", Location = destination };
        var to = new Place { Id = Guid.NewGuid(), Region = from.Region, UserId = from.UserId, Name = "To", Location = (Point)destination.Copy() };
        var segment = new Segment
        {
            Id = Guid.NewGuid(), TripId = from.Region.TripId, UserId = from.UserId, FromPlace = from, ToPlace = to,
            FromPlaceId = from.Id, ToPlaceId = to.Id, Mode = "walk",
            RouteGeometry = new LineString([from.Location!.Coordinate, destination.Coordinate, destination.Coordinate]) { SRID = 4326 },
            Waypoints = [new SegmentWaypoint { Place = via, PlaceId = via.Id, Position = 0, RouteVertexIndex = 1 }],
            EstimatedDistanceKm = 12.5, EstimatedDuration = TimeSpan.FromMinutes(25), EstimatedDurationSource = EstimatedDurationSource.Manual,
            RouteProvider = "geoapify", RouteStorageMode = "persistent", RouteInstructionsJson = "[]",
            RouteGeneratedAt = stamp, RouteAttribution = "Retained attribution"
        };
        SegmentProviderDuration.Assign(segment, TimeSpan.FromMinutes(20).Ticks);
        Assert.NotNull(segment.ProviderRouteDigest);
        db.Segments.Add(segment);
        await db.SaveChangesAsync();
        await db.Trips.Where(t => t.Id == segment.TripId).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, stamp.UtcDateTime));
    }

    /// <summary>Reads committed graph material and the Place and Trip fields excluded by the shared graph snapshot.</summary>
    private async Task<(string Graph, Guid RegionId, int? Order, DateTime? Freshness)> CollapsedRouteStateAsync(Place from)
    {
        await using var verify = fixture.CreateContext();
        var place = await verify.Places.Where(p => p.Id == from.Id).Select(p => new { p.RegionId, p.DisplayOrder }).SingleAsync();
        var tripId = from.Region.TripId;
        var freshness = await verify.Trips.Where(t => t.Id == tripId).Select(t => t.UpdatedAt).SingleAsync();
        return (await GraphStateAsync(tripId), place.RegionId, place.DisplayOrder, freshness);
    }
}
