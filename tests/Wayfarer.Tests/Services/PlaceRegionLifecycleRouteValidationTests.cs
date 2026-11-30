using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Verifies linked custom-route validation when moving a Place pin.</summary>
public sealed class PlaceRegionLifecycleRouteValidationTests : TestBase
{
    /// <summary>A move that merges all vertices is rejected with pin guidance, while a non-collapsing move can be previewed.</summary>
    [Fact]
    public async Task PreparePlacePinMoveRejectsCollapsedCustomRoute()
    {
        var db = CreateDbContext();
        const string owner = "owner";
        var trip = new Trip { Id = Guid.NewGuid(), UserId = owner, Name = "Trip" };
        var region = new Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = owner, Name = "Region" };
        var a = new Point(1, 2) { SRID = 4326 };
        var b = new Point(3, 4) { SRID = 4326 };
        var from = new Place { Id = Guid.NewGuid(), RegionId = region.Id, UserId = owner, Name = "From", Location = a };
        var via = new Place { Id = Guid.NewGuid(), RegionId = region.Id, UserId = owner, Name = "Via", Location = b };
        var to = new Place { Id = Guid.NewGuid(), RegionId = region.Id, UserId = owner, Name = "To", Location = b };
        var segment = new Segment
        {
            Id = Guid.NewGuid(), TripId = trip.Id, UserId = owner, FromPlaceId = from.Id, ToPlaceId = to.Id,
            RouteGeometry = new LineString([a.Coordinate, b.Coordinate, b.Coordinate]) { SRID = 4326 },
            Waypoints = [new SegmentWaypoint { PlaceId = via.Id, Position = 0, RouteVertexIndex = 1 }]
        };
        db.AddRange(trip, region, from, via, to, segment);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var lifecycle = new PlaceRegionLifecycleService(db, new(new EphemeralDataProtectionProvider()));
        var expected = JsonSerializer.SerializeToElement(new { regionId = region.Id, location = PlaceStructuralRequest.Pair(a) },
            PlaceStructuralRequest.Json);
        var request = new PlaceStructuralRequest("coordinates", false, expected, default, null, [], b, null, false);
        var empty = new HashSet<string>();

        var rejection = await Assert.ThrowsAsync<TripMetadataMutationRejected>(() =>
            lifecycle.PreparePlaceStructureAsync(trip.Id, from.Id, owner, request, empty, empty, default));
        Assert.Equal("mutation-request-invalid", rejection.Code);
        Assert.Contains("collapse a linked Segment", rejection.Message);
        Assert.NotNull(rejection.Errors);
        Assert.Contains("Choose a different pin location and preview again.", Assert.Single(rejection.Errors["location"]));

        var validMove = request with { Location = new Point(5, 6) { SRID = 4326 } };
        var preview = await lifecycle.PreparePlaceStructureAsync(trip.Id, from.Id, owner, validMove, empty, empty, default);
        var prepared = JsonSerializer.SerializeToElement(preview);
        Assert.Equal(segment.Id, prepared.GetProperty("affectedSegmentIds")[0].GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(prepared.GetProperty("conditionToken").GetString()));
    }
}
