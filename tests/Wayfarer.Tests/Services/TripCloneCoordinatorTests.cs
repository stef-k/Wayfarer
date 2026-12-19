using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.ViewModels;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Proves the shared clone coordinator's canonical mapping and failure boundaries.</summary>
public sealed class TripCloneCoordinatorTests : TestBase
{
    /// <summary>Truncation and whitespace removal both respect original text-element boundaries.</summary>
    [Fact]
    public void CopyNamesPreserveWholeElements()
    {
        var prefix = new string('a', 191);
        Assert.Equal("Paris (Copy)", TripCloneCoordinator.CopyName("Paris"));
        Assert.Equal(prefix + "   (Copy)", TripCloneCoordinator.CopyName(prefix + "  "));
        Assert.Equal(prefix + " (Copy)", TripCloneCoordinator.CopyName(prefix + "\u0600 xyz"));
        Assert.Equal(prefix + " (Copy)", TripCloneCoordinator.CopyName(prefix + "a\u0301\u0301"));
        Assert.Equal(prefix + " (Copy)", TripCloneCoordinator.CopyName(prefix + "👩‍🚀"));
        Assert.Equal("Trip (Copy)", TripCloneCoordinator.CopyName("a" + new string('\u0301', 199)));
        Assert.Equal("Trip (Copy)", TripCloneCoordinator.CopyName(new string(' ', 193) + "xyz"));
    }

    /// <summary>Only exact grants coalesce. Invalid source fields cannot be shortened or omitted.</summary>
    [Theory]
    [InlineData("CC-BY-4.0")]
    [InlineData("CC0-1.0")]
    public void PublicCreditsPreserveTerms(string policy)
    {
        var user = TestDataFixtures.CreateUser(id: "author");
        user.DisplayName = "Alice";
        var source = TestDataFixtures.CreateTrip(user, new string('a', 200), isPublic: true);
        source.ContributionPolicy = policy;
        var grant = new TripCredit("Alice", source.Name, policy);
        var terms = grant with { Notices = "keep", Modifications = "edited", SourceUrl = "https://example.org" };
        source.Credits = [terms, grant with { Notices = "" }, grant with { Contributor = "alice" }, terms];
        var expected = source.Credits.Take(3).Append(grant).ToArray();
        Assert.Equal(expected, TripCloneCoordinator.PublicCredits(source));
        source.Credits = [grant, terms, grant];
        Assert.Equal(new[] { grant, terms }, TripCloneCoordinator.PublicCredits(source));
        user.DisplayName = "bad\u0001";
        Assert.Null(TripCloneCoordinator.PublicCredits(source));
        user.DisplayName = "Alice";
        source.Name = "bad\u0001";
        Assert.Null(TripCloneCoordinator.PublicCredits(source));
    }

    /// <summary>Copies only coherent persisted enrichment tuples without changing source Places.</summary>
    [Fact]
    public async Task CloneAsync_NormalizesEveryPersistedPlaceEnrichmentTuple()
    {
        var db = CreateDbContext();
        var owner = TestDataFixtures.CreateUser(id: "owner");
        var destination = TestDataFixtures.CreateUser(id: "destination");
        db.Users.AddRange(owner, destination);
        var source = TestDataFixtures.CreateTrip(owner, "Tuple clone", isPublic: true);
        source.ContributionPolicy = "CC-BY-4.0";
        var region = RegionWithPlaces(source, owner.Id, out var places);
        source.Notes = "<p onclick='bad()'>clone</p><script>bad()</script>";
        source.Regions = [region];
        SetTuple(places[0], null, null, "mapbox", "permanent");
        SetTuple(places[1], "Tokyo Tower", "building", "geoapify", "persistent");
        SetTuple(places[2], "Loose metadata", "building", "mapbox", "persistent");
        db.Trips.Add(source);
        await db.SaveChangesAsync();

        var result = await new TripCloneCoordinator(db).CloneAsync(source.Id, destination.Id);

        db.ChangeTracker.Clear();
        var clone = await LoadTripAggregateAsync(db, result.ClonedTripId!.Value);
        Assert.Equal("<p>clone</p>", clone.Notes);
        Assert.Contains("<script>", source.Notes);
        var cloned = clone.Regions.Single().Places.OrderBy(place => place.Name).ToArray();
        Assert.Equal((null, null, "mapbox", "permanent"), Tuple(cloned[0]));
        Assert.Equal(("Tokyo Tower", "building", "geoapify", "persistent"), Tuple(cloned[1]));
        Assert.Equal((null, null, null, null), Tuple(cloned[2]));
        Assert.Equal(("Loose metadata", "building", "mapbox", "persistent"), Tuple(places[2]));
    }
    /// <summary>Composes persisted A-B-C and A-B-A state through projection, clone, and native interchange.</summary>
    [Fact]
    public async Task CloneAsync_PreservesCanonicalWaypointAggregateStates()
    {
        var db = CreateDbContext();
        var owner = TestDataFixtures.CreateUser(id: "owner");
        var destination = TestDataFixtures.CreateUser(id: "destination");
        db.Users.AddRange(owner, destination);
        var source = TestDataFixtures.CreateTrip(owner, "Canonical clone", isPublic: true);
        source.ContributionPolicy = "CC-BY-4.0";
        var region = RegionWithPlaces(source, owner.Id, out var places);
        places[0].Address = "Tokyo Tower, Tokyo";
        places[0].ResolvedFeatureName = "Tokyo Tower";
        places[0].ResolvedFeatureType = "building";
        places[0].AddressEnrichmentProvider = "geoapify";
        places[0].AddressEnrichmentStorageMode = "persistent";
        places[0].AddressEnrichedAt = new DateTimeOffset(2026, 8, 28, 12, 0, 0, TimeSpan.Zero);
        var customGeometry = Line((0, 0), (0.5, 0.25), (1, 1), (2, 2));
        var profile = await db.Set<TransportProfile>().SingleAsync(item => item.Key == "walk");
        profile.IsActive = false;
        var manualDuration = TimeSpan.FromSeconds(541);
        var automatic = Segment(source, owner.Id, places[0], places[2], places[1], customGeometry, 2);
        automatic.TransportProfileId = profile.Id;
        automatic.EstimatedDurationSource = EstimatedDurationSource.Automatic;
        automatic.EstimatedDuration = TimeSpan.FromDays(1);
        source.Regions = [region];
        source.Segments =
        [
            automatic,
            Segment(source, owner.Id, places[0], places[0], places[1], null, null, manualDuration)
        ];
        db.Trips.Add(source);
        await db.SaveChangesAsync();

        db.ChangeTracker.Clear();
        var persisted = await LoadTripAggregateAsync(db, source.Id);
        var persistedCustom = persisted.Segments.Single(item => item.RouteGeometry != null);
        var persistedLoop = persisted.Segments.Single(item => item.RouteGeometry == null);
        AssertComposition(persistedCustom, expectedCustom: true, expectedTrail: "A → B → C", expectedRoutePoints: 4, db);
        AssertComposition(persistedLoop, expectedCustom: false, expectedTrail: "A → B → A", expectedRoutePoints: 3, db);

        var result = await new TripCloneCoordinator(db).CloneAsync(source.Id, destination.Id);

        Assert.Equal(TripCloneStatus.Succeeded, result.Status);
        db.ChangeTracker.Clear();
        var clone = await LoadTripAggregateAsync(db, result.ClonedTripId!.Value);
        var clonedPlaces = clone.Regions.SelectMany(item => item.Places).ToDictionary(item => item.Name);
        var custom = clone.Segments.Single(item => item.RouteGeometry != null);
        var loop = clone.Segments.Single(item => item.RouteGeometry == null);
        Assert.Equal((clonedPlaces["A"].Id, clonedPlaces["B"].Id, clonedPlaces["C"].Id),
            (custom.FromPlaceId, Assert.Single(custom.Waypoints).PlaceId, custom.ToPlaceId));
        Assert.Equal(2, Assert.Single(custom.Waypoints).RouteVertexIndex);
        Assert.NotSame(customGeometry, custom.RouteGeometry);
        Assert.Equal(clonedPlaces["A"].Id, loop.FromPlaceId);
        Assert.Equal(clonedPlaces["A"].Id, loop.ToPlaceId);
        Assert.Equal(clonedPlaces["B"].Id, Assert.Single(loop.Waypoints).PlaceId);
        Assert.Null(Assert.Single(loop.Waypoints).RouteVertexIndex);
        Assert.Equal(TimeSpan.FromDays(1), custom.EstimatedDuration);
        Assert.Equal(EstimatedDurationSource.Automatic, custom.EstimatedDurationSource);
        Assert.Equal(manualDuration, loop.EstimatedDuration);
        Assert.Equal(EstimatedDurationSource.Manual, loop.EstimatedDurationSource);
        Assert.Equal(persistedCustom.EstimatedDistanceKm, custom.EstimatedDistanceKm);
        Assert.Equal(persistedLoop.EstimatedDistanceKm, loop.EstimatedDistanceKm);
        Assert.Equal(3, clonedPlaces.Count);
        Assert.Equal(("Tokyo Tower", "building", "geoapify", "persistent"),
            (clonedPlaces["A"].ResolvedFeatureName, clonedPlaces["A"].ResolvedFeatureType,
                clonedPlaces["A"].AddressEnrichmentProvider, clonedPlaces["A"].AddressEnrichmentStorageMode));
        AssertComposition(custom, expectedCustom: true, expectedTrail: "A → B → C", expectedRoutePoints: 4, db);
        AssertComposition(loop, expectedCustom: false, expectedTrail: "A → B → A", expectedRoutePoints: 3, db);

        var kml = TripWayfarerKmlExporter.BuildKml(clone);
        var importedId = await new TripImportService(db, NullLogger<TripImportService>.Instance)
            .ImportWayfarerKmlAsync(Stream(kml), destination.Id, TripImportMode.CreateNew);
        db.ChangeTracker.Clear();
        var imported = await LoadTripAggregateAsync(db, importedId);
        var importedPlaces = imported.Regions.SelectMany(item => item.Places).ToDictionary(item => item.Name);
        var importedCustom = imported.Segments.Single(item => item.RouteGeometry != null);
        var importedLoop = imported.Segments.Single(item => item.RouteGeometry == null);
        Assert.Equal(3, importedPlaces.Count);
        Assert.Equal(("Tokyo Tower", "building", "geoapify", "persistent"),
            (importedPlaces["A"].ResolvedFeatureName, importedPlaces["A"].ResolvedFeatureType,
                importedPlaces["A"].AddressEnrichmentProvider, importedPlaces["A"].AddressEnrichmentStorageMode));
        Assert.Equal((importedPlaces["A"].Id, importedPlaces["B"].Id, importedPlaces["C"].Id),
            (importedCustom.FromPlaceId, Assert.Single(importedCustom.Waypoints).PlaceId, importedCustom.ToPlaceId));
        Assert.Equal(importedPlaces["A"].Id, importedLoop.FromPlaceId);
        Assert.Equal(importedPlaces["A"].Id, importedLoop.ToPlaceId);
        Assert.Equal(importedPlaces["B"].Id, Assert.Single(importedLoop.Waypoints).PlaceId);
        Assert.Equal("walk", importedCustom.Mode);
        Assert.Equal("walk", importedCustom.TransportProfile!.Key);
        Assert.Equal(custom.EstimatedDistanceKm, importedCustom.EstimatedDistanceKm);
        Assert.Equal(EstimatedDurationSource.Automatic, importedCustom.EstimatedDurationSource);
        Assert.Equal(EstimatedDurationSource.Manual, importedLoop.EstimatedDurationSource);
        Assert.Equal(manualDuration, importedLoop.EstimatedDuration);
        AssertComposition(importedCustom, expectedCustom: true, expectedTrail: "A → B → C", expectedRoutePoints: 4, db);
        AssertComposition(importedLoop, expectedCustom: false, expectedTrail: "A → B → A", expectedRoutePoints: 3, db);
    }

    /// <summary>Rejects an endpoint outside the source Trip before any clone residue is added.</summary>
    [Fact]
    public async Task CloneAsync_UnmappableEndpointLeavesNoCloneResidue()
    {
        var db = CreateDbContext();
        var owner = TestDataFixtures.CreateUser(id: "owner");
        var destination = TestDataFixtures.CreateUser(id: "destination");
        db.Users.AddRange(owner, destination);
        var source = TestDataFixtures.CreateTrip(owner, "Malformed clone", isPublic: true);
        source.ContributionPolicy = "CC-BY-4.0";
        source.Segments.Add(new Segment
        {
            Id = Guid.NewGuid(), TripId = source.Id, UserId = owner.Id,
            FromPlaceId = Guid.NewGuid(), Mode = string.Empty,
            EstimatedDurationSource = EstimatedDurationSource.Automatic
        });
        db.Trips.Add(source);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new TripCloneCoordinator(db).CloneAsync(source.Id, destination.Id));

        Assert.False(await db.Trips.AnyAsync(trip => trip.UserId == destination.Id));
    }

    /// <summary>Rejects a negative Manual duration without leaving destination aggregate residue.</summary>
    [Fact]
    public async Task CloneAsync_NegativeManualDurationLeavesNoCloneResidue()
    {
        var db = CreateDbContext();
        var owner = TestDataFixtures.CreateUser(id: "owner");
        var destination = TestDataFixtures.CreateUser(id: "destination");
        db.Users.AddRange(owner, destination);
        var source = TestDataFixtures.CreateTrip(owner, "Sub-second Manual clone", isPublic: true);
        source.ContributionPolicy = "CC-BY-4.0";
        var region = RegionWithPlaces(source, owner.Id, out var places);
        source.Regions = [region];
        var segment = Segment(source, owner.Id, places[0], places[2], places[1], null, null);
        segment.EstimatedDuration = TimeSpan.FromSeconds(-1.4);
        source.Segments = [segment];
        db.Trips.Add(source);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new TripCloneCoordinator(db).CloneAsync(source.Id, destination.Id));

        Assert.False(await db.Trips.AnyAsync(trip => trip.UserId == destination.Id));
        Assert.False(await db.Regions.AnyAsync(item => item.UserId == destination.Id));
        Assert.False(await db.Places.AnyAsync(item => item.UserId == destination.Id));
        Assert.False(await db.Segments.AnyAsync(item => item.UserId == destination.Id));
        Assert.DoesNotContain(db.ChangeTracker.Entries<SegmentWaypoint>(),
            entry => entry.Entity.Segment.UserId == destination.Id);
    }

    /// <summary>Creates one source Region containing canonical A, B, and C Places.</summary>
    private static Region RegionWithPlaces(Trip trip, string userId, out Place[] places)
    {
        var region = new Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = userId, Name = "Route" };
        places =
        [
            Place(region, userId, "A", 0, 0),
            Place(region, userId, "B", 1, 1),
            Place(region, userId, "C", 2, 2)
        ];
        region.Places = places;
        return region;
    }

    /// <summary>Creates one located saved Place.</summary>
    private static Place Place(Region region, string userId, string name, double x, double y) => new()
    {
        Id = Guid.NewGuid(), RegionId = region.Id, UserId = userId, Name = name,
        Location = new Point(x, y) { SRID = 4326 }
    };

    /// <summary>Creates one Manual waypoint-bearing source Segment.</summary>
    private static Segment Segment(
        Trip trip, string userId, Place from, Place to, Place waypoint, LineString? geometry, int? index,
        TimeSpan? duration = null) => new()
    {
        Id = Guid.NewGuid(), TripId = trip.Id, UserId = userId, FromPlaceId = from.Id, ToPlaceId = to.Id,
        Mode = "walk", RouteGeometry = geometry, EstimatedDuration = duration ?? TimeSpan.FromMinutes(9),
        EstimatedDurationSource = EstimatedDurationSource.Manual,
        Waypoints = [new SegmentWaypoint { PlaceId = waypoint.Id, Position = 0, RouteVertexIndex = index }]
    };

    /// <summary>Creates an SRID 4326 route from coordinate tuples.</summary>
    private static LineString Line(params (double X, double Y)[] coordinates) =>
        new(coordinates.Select(item => new Coordinate(item.X, item.Y)).ToArray()) { SRID = 4326 };

    /// <summary>Loads every relationship required by viewer, public, clone, and native-export authorities.</summary>
    private static Task<Trip> LoadTripAggregateAsync(ApplicationDbContext db, Guid tripId) =>
        db.Trips
            .Include(trip => trip.Regions).ThenInclude(region => region.Places)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.FromPlace).ThenInclude(place => place!.Region)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.ToPlace).ThenInclude(place => place!.Region)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.Waypoints.OrderBy(item => item.Position))
                .ThenInclude(waypoint => waypoint.Place).ThenInclude(place => place.Region)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.TransportProfile)
            .SingleAsync(trip => trip.Id == tripId);

    /// <summary>Checks direct viewer and public projections against one fully loaded persisted Segment.</summary>
    private static void AssertComposition(
        Segment segment,
        bool expectedCustom,
        string expectedTrail,
        int expectedRoutePoints,
        ApplicationDbContext db)
    {
        var viewer = ViewerSegmentJourneyResolver.Resolve(segment, segment.TripId, waypointsLoaded: true);
        var projected = PublicSegmentResolver.Resolve(segment, segment.TripId, db);

        Assert.Equal(expectedTrail, viewer.TrailText);
        Assert.Equal(expectedRoutePoints, viewer.RoutePointCount);
        Assert.Equal(segment.FromPlaceId, viewer.Anchors[0].PlaceId);
        Assert.Equal(segment.ToPlaceId, viewer.Anchors[^1].PlaceId);
        Assert.Equal("Start", viewer.Anchors[0].Role);
        Assert.Equal("Via 1", viewer.Anchors[1].Role);
        Assert.Equal("End", viewer.Anchors[^1].Role);
        Assert.True(projected.Succeeded);
        Assert.Equal(expectedCustom, projected.Segment!.HasCustomRoute);
        Assert.Equal(segment.FromPlaceId, projected.Segment.FromPlaceId);
        Assert.Equal(segment.ToPlaceId, projected.Segment.ToPlaceId);
        Assert.Equal(Assert.Single(segment.Waypoints).PlaceId, Assert.Single(projected.Segment.Waypoints).PlaceId);
        Assert.Equal(0, Assert.Single(projected.Segment.Waypoints).Position);
        Assert.Equal(Assert.Single(segment.Waypoints).RouteVertexIndex,
            Assert.Single(projected.Segment.Waypoints).RouteVertexIndex);
        using var route = JsonDocument.Parse(projected.Segment.RouteJson!);
        var coordinates = route.RootElement.GetProperty("coordinates");
        Assert.Equal(expectedRoutePoints, coordinates.GetArrayLength());
        Assert.Equal(1, coordinates[expectedCustom ? 2 : 1][0].GetDouble());
        if (expectedCustom) Assert.Equal(0.5, coordinates[1][0].GetDouble());
    }

    /// <summary>Creates a readable stream for native KML import.</summary>
    private static MemoryStream Stream(string value) => new(Encoding.UTF8.GetBytes(value));

    private static void SetTuple(Place place, string? name, string? type, string provider, string mode)
    {
        place.ResolvedFeatureName = name;
        place.ResolvedFeatureType = type;
        place.AddressEnrichmentProvider = provider;
        place.AddressEnrichmentStorageMode = mode;
        place.AddressEnrichedAt = new DateTimeOffset(2026, 8, 28, 12, 0, 0, TimeSpan.Zero);
    }

    private static (string?, string?, string?, string?) Tuple(Place place) =>
        (place.ResolvedFeatureName, place.ResolvedFeatureType,
            place.AddressEnrichmentProvider, place.AddressEnrichmentStorageMode);
}
