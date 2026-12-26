using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiTripSnapshotPostgresTests
{
    private const string Selector = "X-Wayfarer-Offline-Source";

    /// <summary>The reader selects one root lifetime. Refresh rechecks the grant without rewriting inherited terms.</summary>
    [PostgresFact]
    public async Task OfflineSelection_PreservesSparseCreditsAtCapacityAcrossGrantChange()
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        var trip = await db.Trips.Include(t => t.User).SingleAsync(t => t.Id == seed.Id);
        trip.User.DisplayName = "Author";
        trip.ContributionPolicy = "CC-BY-4.0";
        trip.Name = new string('Κ', 200);
        trip.Credits = TripCreditCodec.Read("""
            [{"sourceTitle":"Archive","licence":"Unfamiliar terms","notices":"Retain this","modifications":""},
             {"contributor":"Contributor","notices":"","modifications":null}]
            """).Concat(Enumerable.Range(1, 30).Select(i => new TripCredit($"Writer {i}", "Book", "CC-BY-4.0",
                "https://example.org/by", "Credit", "Revised", "https://example.org/book"))).ToArray();
        await db.SaveChangesAsync();
        var gate = new ReadGate(pause: false);
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        var id = (await fixture.CreateUserAsync()).Id;
        await TokenAsync(id);
        var source = Source(trip);
        using var viewer = await client.GetAsync($"/api/trips/{trip.Id}");
        using var detail = await ReadJsonAsync(viewer);
        var expected = JsonSerializer.SerializeToElement(trip.Credits.Select(c => new
        {
            contributor = c.Contributor, sourceTitle = c.SourceTitle, licence = c.Licence, licenceUrl = c.LicenceUrl,
            notices = c.Notices, modifications = c.Modifications, sourceUrl = c.SourceUrl
        }));
        Assert.True(JsonElement.DeepEquals(expected, detail.RootElement.GetProperty("credits")));
        Assert.Equal(source, Assert.Single(viewer.Headers.GetValues(Selector)));

        client.DefaultRequestHeaders.Authorization = new("Bearer", id);
        client.DefaultRequestHeaders.Add(Selector, source);
        foreach (var policy in new[] { "CC-BY-4.0", "CC0-1.0" })
        {
            trip.ContributionPolicy = policy;
            trip.User.DisplayName = policy == "CC0-1.0" ? "New name" : "Author";
            await db.SaveChangesAsync();
            gate.Commands.Clear();
            using var response = await client.GetAsync($"https://wayfarer.test/api/trips/{trip.Id}/offline");
            AssertPrivate(response);
            using var json = await ReadJsonAsync(response);
            output.WriteLine($"{policy} 32 credits: {response.Content.Headers.ContentLength} bytes, {gate.Commands.Count} database commands");
            var body = json.RootElement;
            Assert.Equal("public-trip-offline-1", body.GetProperty("contract").GetString());
            Assert.Equal(id, body.GetProperty("subjectId").GetString());
            Assert.Equal(source, body.GetProperty("source").GetString());
            Assert.Equal(trip.User.DisplayName, body.GetProperty("author").GetString());
            Assert.False(body.GetProperty("mediaOmitted").GetBoolean());
            var graph = body.GetProperty("trip");
            Assert.Equal(trip.Id, graph.GetProperty("id").GetGuid());
            Assert.Equal(trip.Name, graph.GetProperty("name").GetString());
            Assert.True(graph.GetProperty("isPublic").GetBoolean());
            Assert.Equal(policy, graph.GetProperty("contributionPolicy").GetString());
            Assert.True(JsonElement.DeepEquals(expected, graph.GetProperty("credits")));
        }
        AssertNoWrites(gate);
    }

    /// <summary>Compute the selector independently from the persisted root.</summary>
    private static string Source(Trip trip) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes($"wayfarer-offline-1\n{trip.Id:D}\n{trip.TripInstanceId:D}\n{trip.UserId}")));

    /// <summary>Applies to failures as well as authorized snapshots.</summary>
    private static void AssertPrivate(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Null(response.Headers.ETag);
        Assert.Null(response.Content.Headers.LastModified);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>Use the actual hashed incoming credential of a different active traveller.</summary>
    private async Task<string> SelectOfflineAsync(HttpClient client, ApplicationDbContext db, Trip trip)
    {
        await db.Trips.Where(t => t.Id == trip.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.ContributionPolicy, "CC-BY-4.0"));
        var subject = (await fixture.CreateUserAsync()).Id;
        await TokenAsync(subject);
        client.BaseAddress = new("https://wayfarer.test");
        client.DefaultRequestHeaders.Authorization = new("Bearer", subject);
        client.DefaultRequestHeaders.Add(Selector, Source(trip));
        return subject;
    }

    /// <summary>Unconfirmed failures have no candidate, identity or withdrawal marker.</summary>
    private static async Task AssertErrorAsync(HttpResponseMessage response, int status, string code)
    {
        AssertPrivate(response);
        Assert.Equal(status, (int)response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new { code }), body.RootElement));
    }

    /// <summary>The owner, visibility, grant and lifetime must all still match before any graph work.</summary>
    [PostgresFact]
    public async Task OfflineRefusal_NeverRetargetsAReusedIdOrRevealsTheReason()
    {
        var seed = await SeedAsync();
        var gate = new ReadGate(pause: false);
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        var subject = await SelectOfflineAsync(client, db, seed);
        var path = $"/api/trips/{seed.Id}/offline";
        async Task Refused(string subjectId)
        {
            using var response = await client.GetAsync(path);
            AssertPrivate(response);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var expected = new { contract = "public-trip-offline-1", subjectId, tripId = seed.Id,
                source = Source(seed), code = "source_unavailable" };
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), body.RootElement));
        }

        client.DefaultRequestHeaders.Authorization = new("Bearer", seed.UserId);
        await Refused(seed.UserId);
        client.DefaultRequestHeaders.Authorization = new("Bearer", subject);
        var trip = await db.Trips.Include(t => t.User).SingleAsync(t => t.Id == seed.Id);
        trip.User.IsActive = false;
        await db.SaveChangesAsync();
        await Refused(subject);
        trip.User.IsActive = true;
        foreach (var policy in new[] { "view-only", null, "unknown" })
        {
            trip.ContributionPolicy = policy;
            await db.SaveChangesAsync();
            await Refused(subject);
        }
        trip.ContributionPolicy = "CC0-1.0";
        trip.IsPublic = false;
        await db.SaveChangesAsync();
        await Refused(subject);
        db.Trips.Remove(trip);
        await db.SaveChangesAsync();
        await Refused(subject);
        var next = new Trip { Id = seed.Id, Name = seed.Name, UserId = seed.UserId, IsPublic = true, ContributionPolicy = "CC0-1.0" };
        db.Trips.Add(next);
        await db.SaveChangesAsync();
        Assert.NotEqual(seed.TripInstanceId, next.TripInstanceId);
        await Refused(subject);
        Assert.DoesNotContain(gate.Commands, sql => sql.Contains("JOIN \"Regions\""));
        client.DefaultRequestHeaders.Remove(Selector);
        using var reopened = await client.GetAsync($"/api/trips/{seed.Id}");
        Assert.Equal(Source(next), Assert.Single(reopened.Headers.GetValues(Selector)));
        client.DefaultRequestHeaders.Add(Selector, Source(next));
        using var separate = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, separate.StatusCode);
    }

    /// <summary>Authenticate even for missing sources. Neither cookies nor malformed selectors grant authority.</summary>
    [PostgresFact]
    public async Task OfflineRequest_RequiresStrictCurrentBearerAndSingleSelector()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, new ReadGate(pause: false));
        using var client = app.GetTestClient();
        var subject = await SelectOfflineAsync(client, db, trip);
        var path = $"/api/trips/{trip.Id}/offline";
        async Task Denied(int status, string? route = null)
        {
            using var response = await client.GetAsync(route ?? path);
            await AssertErrorAsync(response, status, status == 401 ? "unauthorized" : "invalid_request");
        }
        await Denied(401, "http://wayfarer.test" + path);
        await Denied(400, path + "?includePhotos=true");
        await Denied(400, $"/api/trips/{Guid.Empty}/offline");
        client.DefaultRequestHeaders.Add(Selector, Source(trip));
        await Denied(400);
        client.DefaultRequestHeaders.Remove(Selector);
        await Denied(400);
        client.DefaultRequestHeaders.Add(Selector, new string('A', 64));
        await Denied(400);
        client.DefaultRequestHeaders.Remove(Selector);
        client.DefaultRequestHeaders.Add(Selector, Source(trip));
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        await Denied(401);
        client.DefaultRequestHeaders.Authorization = null;
        await Denied(401);
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"Bearer {subject},other");
        await Denied(401);
        client.DefaultRequestHeaders.Authorization = new("Bearer", subject);
        var users = db.Users.Where(u => u.Id == subject);
        await users.ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        await Denied(401);
        await users.ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, true));
        await db.ApiTokens.Where(t => t.UserId == subject).ExecuteDeleteAsync();
        await Denied(401, $"/api/trips/{Guid.NewGuid()}/offline");
    }

    /// <summary>Withdrawal wins after discovery but before the root lock. A stale snapshot cannot confirm absence.</summary>
    [PostgresFact]
    public async Task OfflineWithdrawal_DuringAcquisitionAbortsBeforeContent()
    {
        var trip = await SeedAsync();
        var gate = new ReadGate(before: "FROM public.\"Trips\"");
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        await SelectOfflineAsync(client, db, trip);
        var path = $"/api/trips/{trip.Id}/offline";
        var pending = client.GetAsync(path);
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await db.Trips.Where(t => t.Id == trip.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsPublic, false));
        }
        finally { gate.Release.TrySetResult(); }
        using var aborted = await pending;
        await AssertErrorAsync(aborted, 409, "source_changed");
        using var next = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, next.StatusCode);
        Assert.DoesNotContain(gate.Commands, sql => sql.Contains("JOIN \"Regions\""));
        AssertNoWrites(gate);
    }

    private const string Cues = """
        [{"Text":"Up","Type":"walk","FromIndex":0,"ToIndex":2,"DistanceMetres":3.5,"DurationSeconds":6},
         {"Text":"Back","Type":"turn","FromIndex":2,"ToIndex":3,"DistanceMetres":2,"DurationSeconds":3}]
        """;

    /// <summary>Exercise original PascalCase members and ordered spans against a saved four-vertex loop.</summary>
    [PostgresFact]
    public async Task OfflineGraph_TransfersTheWholeItineraryOrRefusesUnsafeRoutes()
    {
        var seed = await SeedAsync();
        var gate = new ReadGate(pause: false);
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        await SelectOfflineAsync(client, db, seed);
        var segment = await PrepareLoopAsync(db, seed);
        var path = $"/api/trips/{seed.Id}/offline";
        client.DefaultRequestHeaders.Range = new(0, 100);
        using var response = await client.GetAsync(path);
        using var json = await ReadJsonAsync(response);
        output.WriteLine($"Crete loop: {response.Content.Headers.ContentLength} bytes, {gate.Commands.Count} commands, " +
            $"{gate.Commands.Count(sql => sql.Contains("JOIN"))} with joins");
        Assert.Null(response.Content.Headers.ContentRange);
        Assert.True(json.RootElement.GetProperty("mediaOmitted").GetBoolean());
        var graph = json.RootElement.GetProperty("trip");
        AssertItinerary(seed, graph);
        var route = graph.GetProperty("segments")[0];
        Assert.Equal(segment.Id, route.GetProperty("id").GetGuid());
        Assert.Equal(Place(seed).Id, route.GetProperty("fromPlaceId").GetGuid());
        Assert.Equal(Place(seed).Id, route.GetProperty("toPlaceId").GetGuid());
        Assert.Equal(segment.Waypoints.Single().PlaceId, route.GetProperty("waypoints")[0].GetProperty("placeId").GetGuid());
        Assert.Equal(1, route.GetProperty("waypoints")[0].GetProperty("routeVertexIndex").GetInt32());
        Assert.True(route.GetProperty("hasCustomRoute").GetBoolean());
        using var line = JsonDocument.Parse(route.GetProperty("routeJson").GetString()!);
        Assert.Equal(4, line.RootElement.GetProperty("coordinates").GetArrayLength());
        Assert.Equal(Cues, route.GetProperty("routeInstructionsJson").GetString());
        Assert.Equal(segment.RouteAttribution, route.GetProperty("routeAttribution").GetString());
        Assert.Equal(segment.RouteProviderConfigurationId, route.GetProperty("routeProviderConfigurationId").GetGuid());
        Assert.Equal(segment.EstimatedDuration!.Value.Ticks, route.GetProperty("estimatedDurationTicks").GetInt64());
        Assert.Equal(segment.EstimatedDuration.Value.TotalMinutes, route.GetProperty("estimatedDurationMinutes").GetDouble());
        Assert.Equal(segment.EstimatedDistanceKm, route.GetProperty("estimatedDistanceKm").GetDouble());
        Assert.Equal("Manual", route.GetProperty("estimatedDurationSource").GetString());
        var fallback = graph.GetProperty("segments")[1];
        Assert.False(fallback.GetProperty("hasCustomRoute").GetBoolean());
        Assert.Equal(JsonValueKind.Null, fallback.GetProperty("waypoints")[0].GetProperty("routeVertexIndex").ValueKind);
        Assert.Equal(JsonValueKind.String, fallback.GetProperty("routeJson").ValueKind);
        AssertNoWrites(gate);

        foreach (var invalid in new[] { Cues.Replace("\"FromIndex\":2", "\"FromIndex\":1"),
            Cues.Replace("\"FromIndex\":0,", ""), Cues.Replace("\"Type\"", "\"Extra\":0,\"Type\""),
            Cues.Replace("\"ToIndex\":2", "\"ToIndex\":2,\"ToIndex\":2"), Cues.Replace("Text", "text") })
        {
            segment.RouteInstructionsJson = invalid;
            await db.SaveChangesAsync();
            using var refused = await client.GetAsync(path);
            await AssertErrorAsync(refused, 422, "snapshot_unavailable");
        }
        segment.RouteInstructionsJson = "[]";
        segment.RouteAttribution = "Historical credit";
        await db.SaveChangesAsync();
        using var historical = await client.GetAsync(path);
        using var retained = await ReadJsonAsync(historical);
        var saved = retained.RootElement.GetProperty("trip").GetProperty("segments")[0];
        Assert.Equal("[]", saved.GetProperty("routeInstructionsJson").GetString());
        Assert.Equal("Historical credit", saved.GetProperty("routeAttribution").GetString());
        segment.RouteStorageMode = null;
        await db.SaveChangesAsync();
        using var partial = await client.GetAsync(path);
        await AssertErrorAsync(partial, 422, "snapshot_unavailable");
    }

    /// <summary>Mix public authored data, repeated anchors and genuinely private Planning and Visit content.</summary>
    private async Task<Segment> PrepareLoopAsync(ApplicationDbContext db, Trip seed)
    {
        const string notes = """
            <p><strong>Trail</strong><a href="https://private:secret@example.org">text</a><a href="/visit-photos/owner/preview">view</a><a href="https://images.test/full"><img src="https://images.test/pic"></a></p>
            """;
        var trip = await db.Trips.Include(t => t.Regions).ThenInclude(r => r.Places).SingleAsync(t => t.Id == seed.Id);
        trip.Notes = notes;
        trip.CoverImageUrl = "https://images.test/cover";
        trip.CenterLon = 23.123456789;
        trip.Planning = new(1, [new(Guid.NewGuid(), new("unknown"), "secret")]);
        trip.ShareProgressEnabled = true;
        var tag = new Tag { Id = Guid.NewGuid(), Name = "Crete", Slug = $"crete-{trip.Id}" };
        fixture.RegisterTag(tag);
        db.Tags.Add(tag);
        trip.Tags.Add(tag);
        var start = Place(trip);
        start.Name = "Κνωσός" + new string('Ω', 1024);
        start.Address = "Old Road";
        start.Notes = notes;
        start.Region.Notes = notes;
        start.Region.CoverImageUrl = trip.CoverImageUrl;
        db.PlaceVisitEvents.Add(new PlaceVisitEvent { Id = Guid.NewGuid(), UserId = seed.UserId, PlaceId = start.Id,
            TripIdSnapshot = trip.Id, ArrivedAtUtc = DateTime.UtcNow, LastSeenAtUtc = DateTime.UtcNow });
        db.Areas.Add(new Area { RegionId = start.RegionId, Name = "Park", FillHex = "#abcdef", Notes = notes,
            Geometry = new Polygon(new LinearRing([new(21, 31), new(28, 31), new(28, 40), new(21, 40), new(21, 31)]),
                [new LinearRing([new(23, 33), new(24, 34), new(24, 33), new(23, 33)])]) { SRID = 4326 } });
        var shadow = trip.Regions.Single(r => r.Id != start.RegionId);
        shadow.Name = "Unassigned Places";
        var via = new Place { Id = Guid.NewGuid(), Name = "Via", UserId = seed.UserId, RegionId = shadow.Id, DisplayOrder = 1,
            Location = new Point(24, 38) { SRID = 4326 }, Address = "Museum road", ResolvedFeatureName = "Museum",
            ResolvedFeatureType = "amenity", AddressEnrichmentProvider = "geoapify", AddressEnrichmentStorageMode = "persistent",
            AddressEnrichedAt = DateTimeOffset.UtcNow };
        db.Places.AddRange(via, new Place { Name = "Old", UserId = seed.UserId, RegionId = shadow.Id, DisplayOrder = 2,
            Address = "secret", AddressEnrichmentProvider = "mapbox", AddressEnrichmentStorageMode = "temporary" });
        var segment = await db.Segments.SingleAsync(s => s.TripId == seed.Id);
        segment.Notes = notes;
        segment.RouteGeometry = new LineString([new(23, 37), new(24, 38), new(24, 37), new(23, 37)]) { SRID = 4326 };
        segment.Waypoints.Add(new() { PlaceId = via.Id, Position = 0, RouteVertexIndex = 1 });
        segment.EstimatedDurationSource = EstimatedDurationSource.Manual;
        segment.EstimatedDuration = TimeSpan.FromTicks(753210980);
        segment.EstimatedDistanceKm = 2.12345678;
        new SegmentRouteProvenance("geoapify", "persistent", "walk", DateTimeOffset.UtcNow,
            "Powered by Geoapify | © OpenStreetMap contributors", Cues, Guid.NewGuid(), Guid.NewGuid(), 3).ApplyTo(segment);
        db.Segments.Add(new Segment { TripId = trip.Id, UserId = seed.UserId, Mode = "walk", DisplayOrder = 4,
            FromPlaceId = start.Id, ToPlaceId = start.Id, Waypoints = [new() { PlaceId = via.Id, Position = 0 }] });
        await db.SaveChangesAsync();
        return segment;
    }

    /// <summary>Validate retained values and explicit nulls without counting private data as authored media.</summary>
    private static void AssertItinerary(Trip seed, JsonElement graph)
    {
        var raw = graph.GetRawText();
        foreach (var excluded in new[] { seed.UserId, seed.TripInstanceId.ToString(), "secret", "planning", "images.test",
            "photoHint", "photoInstanceId", "visit", "progress", "providerRouteDigest" })
            Assert.DoesNotContain(excluded, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(23.123456789, graph.GetProperty("centerLon").GetDouble());
        Assert.Equal(JsonValueKind.Null, graph.GetProperty("centerLat").ValueKind);
        Assert.Equal("Crete", graph.GetProperty("tags")[0].GetProperty("name").GetString());
        var region = graph.GetProperty("regions")[0];
        var start = region.GetProperty("places")[0];
        var area = region.GetProperty("areas")[0];
        foreach (var item in new[] { graph, region, start, area, graph.GetProperty("segments")[0] })
            Assert.Equal("<p><strong>Trail</strong>textview</p>", item.GetProperty("notes").GetString());
        foreach (var item in new[] { graph, region })
        {
            Assert.Equal(JsonValueKind.Null, item.GetProperty("coverImageUrl").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("liveCoverPreviewUrl").ValueKind);
        }
        Assert.Equal("Κνωσός" + new string('Ω', 1024), start.GetProperty("name").GetString());
        Assert.Equal("Old Road", start.GetProperty("address").GetString());
        using var polygon = JsonDocument.Parse(area.GetProperty("geometryGeoJson").GetString()!);
        Assert.Equal("[[[21,31],[28,31],[28,40],[21,40],[21,31]],[[23,33],[24,34],[24,33],[23,33]]]",
            JsonSerializer.Serialize(polygon.RootElement.GetProperty("coordinates").Deserialize<double[][][]>()));
        var shadow = graph.GetProperty("regions")[1];
        Assert.Equal("Unassigned Places", shadow.GetProperty("name").GetString());
        var places = shadow.GetProperty("places");
        Assert.Equal("Museum", places[0].GetProperty("resolvedFeatureName").GetString());
        Assert.Equal(JsonValueKind.Null, places[1].GetProperty("address").ValueKind);
        Assert.Equal(JsonValueKind.Null, places[1].GetProperty("addressEnrichmentProvider").ValueKind);
    }
}
