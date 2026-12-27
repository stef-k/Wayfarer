using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Moq;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Models.Dtos;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;
using Wayfarer.Util;

namespace Wayfarer.Tests.Controllers;

/// <summary>Real routed PostgreSQL planning authority, isolation, protected writes and writer preservation.</summary>
[Collection(PostgresImportTestCollection.Name)]
public sealed partial class PlanningPostgresTests(PostgresImportTestFixture fixture) : TestBase
{
    private readonly TestLogProvider logs = new();

    /// <summary>The new actual cookie route uses the established coherent read, is private/CSRF-protected and has no writes.</summary>
    [PostgresFact]
    public async Task CheckSavedPlanningIsPrivateAdvisoryAndDoesNotExportLocalSetup()
    {
        var trip = await SeedAsync();
        trip.Planning = new(1, [new(Guid.NewGuid(), new("at", new("dateTime", "2027-03-02T11:00", "UTC")), AllocationMinutes: 0),
            new(Guid.NewGuid(), new("at", new("dateTime", "2027-03-02T13:00", "UTC")))]);
        await using (var seed = fixture.CreateContext()) { seed.Update(trip); await seed.SaveChangesAsync(); }
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        var publicBytes = await client.GetByteArrayAsync($"/api/trips/{trip.Id}");
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        client.DefaultRequestHeaders.Add("X-Wayfarer-Trip-Replacement", "1");
        var path = $"/api/trips/{trip.Id}/editor/planning/check";
        using var csrf = await client.PostAsJsonAsync(path, new PlanningCheckSetup());
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        Assert.True(csrf.Headers.CacheControl!.NoStore);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        using var response = await client.PostAsJsonAsync(path, new PlanningCheckSetup { SingleTraveller = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.Private);
        Assert.True(response.Headers.CacheControl.NoStore);
        Assert.Null(response.Headers.ETag);
        var review = (await response.Content.ReadFromJsonAsync<PlanningCheckResult>())!;
        Assert.DoesNotContain("replacementBase", await response.Content.ReadAsStringAsync());
        Assert.Equal("planning-check-1", review.Contract);
        Assert.Equal(trip.UserId, review.OwnerId);
        Assert.Equal(2, review.Inventory.Count);
        Assert.All(review.Findings, f => Assert.Equal("unknown", f.Result.Status));
        var setup = new PlanningCheckSetup { Transfers = [new(review.Inventory[0].Key, review.Inventory[1].Key,
            EstimateMinutes: 90, Relevant: true, Allowance: "none", Connection: "none", ArrivalDeadline: new("dateTime", "2027-03-02T12:00", "UTC"))] };
        using var deadlineResponse = await client.PostAsJsonAsync(path, setup);
        Assert.Equal(HttpStatusCode.OK, deadlineResponse.StatusCode);
        Assert.True(deadlineResponse.Headers.CacheControl!.Private && deadlineResponse.Headers.CacheControl.NoStore);
        var deadlineCheck = (await deadlineResponse.Content.ReadFromJsonAsync<PlanningCheckResult>())!;
        Assert.Contains(deadlineCheck.Findings, f => f.Result.Status == "risk" && f.Result.Minutes == 30 && f.Result.Message.Contains("Arrive by"));
        Assert.Equal(publicBytes, await client.GetByteArrayAsync($"/api/trips/{trip.Id}"));
        var export = TripWayfarerKmlExporter.BuildKml(trip, includePrivatePlanning: true);
        Assert.DoesNotContain("singleTraveller", export);
        Assert.DoesNotContain("planning-check-1", export);
        Assert.DoesNotContain("arrivalDeadline", export);
        Assert.DoesNotContain("2027-03-02T12:00", export);
        await using var verify = fixture.CreateContext();
        Assert.True(PlanningCodec.Equal(trip.Planning, (await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id)).Planning));
        Assert.Equal(JsonDocument.Parse(publicBytes).RootElement.GetProperty("updatedAt").GetDateTime(),
            (await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id)).UpdatedAt);
        var other = await fixture.CreateUserAsync();
        using var otherClient = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(otherClient, app.Services, other.Id);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(otherClient);
        using var denied = await otherClient.PostAsJsonAsync(path, new PlanningCheckSetup());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.True(denied.Headers.CacheControl!.NoStore);
        Assert.DoesNotContain("2027", await denied.Content.ReadAsStringAsync());
    }

    /// <summary>All five target types preserve disjoint content and reject stale/absent originals atomically.</summary>
    [PostgresTheory]
    [InlineData(null)]
    [InlineData(7)]
    public async Task ProtectedWritesAndPrivatePublicSnapshots(int? tiedPlaceOrder)
    {
        var trip = await SeedAsync(tiedPlaceOrder);
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        var region = trip.Regions.Single();
        var place = region.Places.First();
        var area = region.Areas.Single();
        var segment = trip.Segments.Single();
        var before = await client.GetByteArrayAsync($"/api/trips/{trip.Id}");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);
        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, false);
        var entries = Plan();
        foreach (var (kind, id, parent) in new[] { ("trip", trip.Id, trip.Id), ("region", region.Id, trip.Id),
            ("place", place.Id, region.Id), ("area", area.Id, region.Id), ("segment", segment.Id, trip.Id) })
        {
            var url = $"/api/trips/{trip.Id}/planning/{kind}/{id}";
            using var saved = await client.PatchAsJsonAsync(url, new { replacementBase, expected = new { parentId = parent, planning = (object?)null }, operation = "set", value = entries });
            Assert.True(saved.StatusCode == HttpStatusCode.OK, string.Join("\n", logs.Entries.Select(e => e.Exception?.ToString())));
            Assert.True(saved.Headers.CacheControl!.NoStore);
            Assert.True(saved.Headers.CacheControl.Private);
            using var stale = await client.PatchAsJsonAsync(url, new { replacementBase, expected = new { parentId = parent, planning = (object?)null }, operation = "clear" });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using var missing = await client.PatchAsJsonAsync(url, new { operation = "clear" });
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        }
        using var owner = await client.GetAsync($"/api/trips/{trip.Id}/planning");
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        var snapshot = await owner.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("2027-03", snapshot.GetProperty("planning").GetProperty("trip").GetProperty("entries")[0].GetProperty("when").GetProperty("value").GetProperty("local").GetString());
        Assert.True(owner.Headers.CacheControl!.NoStore);
        Assert.Equal(before, await client.GetByteArrayAsync($"/api/trips/{trip.Id}"));
        var other = await fixture.CreateUserAsync();
        await using (var tokenDb = fixture.CreateContext())
        {
            tokenDb.ApiTokens.Add(new() { User = null!, UserId = other.Id, Name = "planning", TokenHash = ApiTokenService.HashToken(other.Id) });
            await tokenDb.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", other.Id);
        using var forbiddenRead = await client.GetAsync($"/api/trips/{trip.Id}/planning");
        Assert.Equal(HttpStatusCode.Unauthorized, forbiddenRead.StatusCode);
        using var foreignWrite = await client.PatchAsJsonAsync($"/api/trips/{trip.Id}/planning/place/{place.Id}", new
        { expected = new { parentId = region.Id, planning = entries }, operation = "clear" });
        Assert.Equal(HttpStatusCode.NotFound, foreignWrite.StatusCode);
        Assert.DoesNotContain("2027", await foreignWrite.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(before, await client.GetByteArrayAsync($"/api/trips/{trip.Id}"));
        await using var verify = fixture.CreateContext();
        var persisted = await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id);
        Assert.Equal(trip.ReplacementId, persisted.ReplacementId);
        Assert.Equal(JsonDocument.Parse(before).RootElement.GetProperty("updatedAt").GetDateTime(), persisted.UpdatedAt);
        Assert.False(JsonSerializer.SerializeToElement(persisted).TryGetProperty("Planning", out _));
        Assert.All(await verify.Places.Where(p => p.Region.TripId == trip.Id).ToArrayAsync(), p => Assert.Equal(tiedPlaceOrder, p.DisplayOrder));
        var clone = await new TripCloneCoordinator(verify).CloneAsync(trip.Id, other.Id);
        fixture.RegisterTrip(clone.ClonedTripId!.Value);
        verify.ChangeTracker.Clear();
        var cloned = await verify.Trips.SingleAsync(t => t.Id == clone.ClonedTripId);
        Assert.Null(cloned.Planning);
        Assert.NotEqual(persisted.ReplacementId, cloned.ReplacementId);
        Assert.All(await verify.Places.Where(p => p.Region.TripId == clone.ClonedTripId).ToArrayAsync(), p => Assert.Null(p.Planning));
    }

    /// <summary>Independent Notes, whole-period validation and explicit Clear use their real routed writers.</summary>
    [PostgresFact]
    public async Task InvalidReplacementRetainsSavedValuesAndNotesRemainIndependent()
    {
        var trip = await SeedAsync();
        var place = trip.Regions.Single().Places.First();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);
        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, false);
        var url = $"/api/trips/{trip.Id}/planning/place/{place.Id}";
        var plan = Plan();
        using var saved = await client.PatchAsJsonAsync(url, new { replacementBase, expected = new { parentId = place.RegionId, planning = (object?)null }, operation = "set", value = plan });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, string.Join("\n", logs.Entries.Select(e => e.Exception?.ToString())));
        using var notes = await client.PatchAsJsonAsync($"/api/trips/{trip.Id}/conditional/places/{place.Id}",
            new { replacementBase, expected = new { regionId = place.RegionId, notes = (string?)null }, changes = new { notes = "independent notes" } });
        Assert.True(notes.StatusCode == HttpStatusCode.OK, string.Join("\n", logs.Entries.Select(e => e.Exception?.ToString())));
        var invalid = new PlanningAggregate(1, [new(Guid.NewGuid(), new("period",
            Start: new("known", new("date", "2027-04-02")), End: new("known", new("date", "2027-03-02"))))]);
        using var rejected = await client.PatchAsJsonAsync(url, new { replacementBase, expected = new { parentId = place.RegionId, planning = plan }, operation = "set", value = invalid });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        await using var verify = fixture.CreateContext();
        var actual = await verify.Places.AsNoTracking().SingleAsync(p => p.Id == place.Id);
        Assert.True(PlanningCodec.Equal(plan, actual.Planning));
        Assert.Equal("independent notes", actual.Notes);
        using var clear = await client.PatchAsJsonAsync(url, new { replacementBase, expected = new { parentId = place.RegionId, planning = plan }, operation = "clear" });
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.Null((await verify.Places.AsNoTracking().SingleAsync(p => p.Id == place.Id)).Planning);
    }

    /// <summary>Legacy delete/rebuild retains every same-ID/type aggregate; annotated removal rejects with full rollback.</summary>
    [PostgresFact]
    public async Task NativeReplacementPreservesPlanningAndRefusesUnreviewedLoss()
    {
        var trip = await SeedAsync();
        trip.Planning = Plan();
        trip.Regions.Single().Planning = Plan();
        foreach (var place in trip.Regions.Single().Places) place.Planning = Plan();
        trip.Regions.Single().Areas.Single().Planning = Plan();
        trip.Segments.Single().Planning = Plan();
        await using (var initial = fixture.CreateContext()) { initial.Update(trip); await initial.SaveChangesAsync(); }
        var kml = TripWayfarerKmlExporter.BuildKml(trip);
        Assert.DoesNotContain("name=\"Planning\"", kml);
        await using var db = fixture.CreateContext();
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        await using (var file = new MemoryStream(Encoding.UTF8.GetBytes(kml)))
            await importer.ImportWithReviewAsync(file, trip.UserId, TripImportMode.Upsert);
        await using var verify = fixture.CreateContext();
        var saved = await verify.Trips.AsNoTracking().Include(t => t.Regions).ThenInclude(r => r.Places)
            .Include(t => t.Regions).ThenInclude(r => r.Areas).Include(t => t.Segments).SingleAsync(t => t.Id == trip.Id);
        Assert.True(PlanningCodec.Equal(trip.Planning, saved.Planning));
        Assert.True(PlanningCodec.Equal(trip.Regions.Single().Planning, saved.Regions.Single().Planning));
        Assert.All(saved.Regions.Single().Places, p => Assert.NotNull(p.Planning));
        Assert.NotNull(saved.Regions.Single().Areas.Single().Planning);
        Assert.NotNull(saved.Segments.Single().Planning);
        trip.Regions.Single().Areas.Clear();
        await using var removal = new MemoryStream(Encoding.UTF8.GetBytes(TripWayfarerKmlExporter.BuildKml(trip)));
        await Assert.ThrowsAsync<NativeImportReviewException>(() => importer.ImportWithReviewAsync(removal, trip.UserId, TripImportMode.Upsert));
        Assert.Single(await verify.Areas.AsNoTracking().Where(a => a.Region.TripId == trip.Id).ToArrayAsync());
    }

    /// <summary>Cookie writes require antiforgery; fresh planning invalidates destructive consent even for kept children.</summary>
    [PostgresFact]
    public async Task CookiePlanningAndCurrentContentDeletionConsent()
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        var place = region.Places.First();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        var path = $"/api/trips/{trip.Id}/editor";
        var plan = Plan();
        var request = new { replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, true), expected = new { parentId = region.Id, planning = (object?)null }, operation = "set", value = plan };
        IdentityRouteHost.UseTripDispatchV4(client);
        using var retired = await client.PatchAsJsonAsync($"{path}/planning/place/{place.Id}", request);
        Assert.Equal(HttpStatusCode.Conflict, retired.StatusCode);
        using var csrf = await client.PostAsJsonAsync($"{path}/planning/place/{place.Id}/receipt/operations", new { });
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Wayfarer-Verified-Trip-Ingress");
        client.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "5");
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        var previewPath = $"{path}/regions/{region.Id}/deletion-preview?contract={TripMetadataIdentity.StructureVersion}";
        using var preview = await client.PostAsJsonAsync(previewPath, new { places = "keep", areas = "keep" });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var original = (await preview.Content.ReadFromJsonAsync<RegionDeletionPreviewDto>())!;
        using var saved = await SendPlanningAsync(client, trip, true, "place", place.Id, request);
        await ReadPlanningReceiptAsync(saved, HttpStatusCode.OK, "applied");

        Task<HttpResponseMessage> DeleteRegionAsync(string confirmationToken) =>
            TripMetadataReceiptHttp.DispatchRegionDeletionAsync(client, trip.UserId, trip.Id, region.Id,
                new { places = "keep", areas = "keep", confirmationToken });

        using var stale = await DeleteRegionAsync(original.Confirmation.Token);
        var refusal = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(stale, HttpStatusCode.Conflict, "terminalUnapplied");
        Assert.Equal("region-deletion-preview-stale", refusal.GetProperty("code").GetString());
        await using var verify = fixture.CreateContext();
        Assert.Equal(region.Id, await verify.Places.Where(p => p.Id == place.Id).Select(p => p.RegionId).SingleAsync());
        Assert.False(await verify.Regions.AnyAsync(r => r.TripId == trip.Id && r.Name == "Unassigned Places"));
        using var freshPreview = await client.PostAsJsonAsync(previewPath, new { places = "keep", areas = "keep" });
        Assert.Equal(HttpStatusCode.OK, freshPreview.StatusCode);
        var fresh = (await freshPreview.Content.ReadFromJsonAsync<RegionDeletionPreviewDto>())!;
        using var kept = await DeleteRegionAsync(fresh.Confirmation.Token);
        await TripMetadataReceiptHttp.StructureResultAsync(kept);
        var actual = await verify.Places.AsNoTracking().SingleAsync(p => p.Id == place.Id);
        Assert.NotEqual(region.Id, actual.RegionId);
        Assert.True(PlanningCodec.Equal(plan, actual.Planning));
        var area = await verify.Areas.AsNoTracking().SingleAsync(a => a.Id == region.Areas.Single().Id);
        await DeleteAreaWithPlanningConsentAsync(client, trip, area, plan);
        Assert.False(await verify.Areas.AsNoTracking().AnyAsync(a => a.Id == area.Id));
    }

    /// <summary>Requires explicit Area deletion consent for the currently stored Planning and sibling originals.</summary>
    private static async Task DeleteAreaWithPlanningConsentAsync(HttpClient client, Trip trip, Area area, PlanningAggregate plan)
    {
        var path = $"/api/trips/{trip.Id}/editor";
        using var areaPlan = await SendPlanningAsync(client, trip, true, "area", area.Id,
            new { replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, true), expected = new { parentId = area.RegionId, planning = (object?)null }, operation = "set", value = plan });
        Assert.Equal(HttpStatusCode.OK, areaPlan.StatusCode);
        var areaPath = $"{path}/areas/{area.Id}";
        Task<HttpResponseMessage> DeleteAsync(object body) =>
            TripMetadataReceiptHttp.DispatchWebStructureAsync(client, trip.UserId, trip.Id, new("area", area.Id),
                "area-delete", HttpMethod.Delete, areaPath + "/receipt", body);
        using var unreviewed = await DeleteAsync(new { });
        var refusal = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(unreviewed, HttpStatusCode.Conflict, "terminalUnapplied");
        Assert.Equal("mutation-review-required", refusal.GetProperty("code").GetString());
        var comparison = new { area.Id, area.RegionId, area.DisplayOrder, area.Name, notes = RichNotes.Normalize(area.Notes),
            area.FillHex, geometry = AreaGeometryIdentity.For(area.Geometry), planning = plan };
        using var preview = await client.PostAsJsonAsync(areaPath + "/deletion-preview",
            new { expected = new { area = comparison, areas = new[] { new { area.Id, area.DisplayOrder } } } });
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var approval = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(approval.GetProperty("hasPlanning").GetBoolean());
        using var reviewed = await DeleteAsync(new { confirmationToken = approval.GetProperty("confirmation").GetProperty("token").GetString() });
        var result = await TripMetadataReceiptHttp.StructureResultAsync(reviewed);
        Assert.Equal(TripStructureDigests.Planning(plan), result.GetProperty("planningDigest").GetString());
    }

    /// <summary>A failure after rebuilt children were inserted rolls back graph and retained private planning together.</summary>
    [PostgresFact]
    public async Task LateNativeReconciliationFailureRestoresOriginalPlanningAndGraph()
    {
        var trip = await SeedAsync();
        var place = trip.Regions.Single().Places.First();
        place.Planning = Plan();
        await using (var initial = fixture.CreateContext())
        {
            await initial.Places.Where(p => p.Id == place.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Planning, place.Planning));
        }
        var beforeName = trip.Name;
        trip.Name = "Rejected replacement";
        var interceptor = new FailAfterRebuild();
        await using var db = fixture.CreateContext(interceptor);
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        await using var file = new MemoryStream(Encoding.UTF8.GetBytes(TripWayfarerKmlExporter.BuildKml(trip)));
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => importer.ImportWithReviewAsync(file, trip.UserId, TripImportMode.Upsert));
        Assert.Equal("Induced late reconciliation failure", failure.Message);
        Assert.True(interceptor.Rebuilt);
        await using var verify = fixture.CreateContext();
        Assert.Equal(beforeName, (await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id)).Name);
        Assert.True(PlanningCodec.Equal(place.Planning, (await verify.Places.AsNoTracking().SingleAsync(p => p.Id == place.Id)).Planning));
        Assert.Equal(2, await verify.Places.CountAsync(p => p.Region.TripId == trip.Id));
    }

    /// <summary>Concurrent additions to one absent aggregate cannot both acknowledge success or merge implicitly.</summary>
    [PostgresFact]
    public async Task ConcurrentAbsentOriginalsHaveExactlyOneWinner()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);
        var first = Plan();
        var second = Plan();
        var url = $"/api/trips/{trip.Id}/planning/trip/{trip.Id}";
        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, false);
        var responses = await Task.WhenAll(client.PatchAsJsonAsync(url,
                new { replacementBase, expected = new { parentId = trip.Id, planning = (object?)null }, operation = "set", value = first }),
            client.PatchAsJsonAsync(url,
                new { replacementBase, expected = new { parentId = trip.Id, planning = (object?)null }, operation = "set", value = second }));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            await using var verify = fixture.CreateContext();
            var saved = (await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id)).Planning;
            Assert.True(PlanningCodec.Equal(responses[0].IsSuccessStatusCode ? first : second, saved));
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    /// <summary>Supplies real owned graph content with no planning before each routed test.</summary>
    private async Task<Trip> SeedAsync(int? tiedPlaceOrder = null)
    {
        var user = await fixture.CreateUserAsync();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Planning privacy", IsPublic = true, ContributionPolicy = "CC-BY-4.0" };
        var region = new Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = user.Id, Name = "Region" };
        var first = new Place { Id = Guid.NewGuid(), RegionId = region.Id, UserId = user.Id, Name = "One", DisplayOrder = tiedPlaceOrder, Location = new Point(23, 37) { SRID = 4326 } };
        var last = new Place { Id = Guid.NewGuid(), RegionId = region.Id, UserId = user.Id, Name = "Two", DisplayOrder = tiedPlaceOrder, Location = new Point(24, 38) { SRID = 4326 } };
        region.Places.Add(first); region.Places.Add(last);
        region.Areas.Add(new Area { Id = Guid.NewGuid(), RegionId = region.Id, Name = "Area", Geometry = new Polygon(new LinearRing([new(23, 37), new(24, 37), new(24, 38), new(23, 37)])) { SRID = 4326 } });
        trip.Regions.Add(region);
        trip.Segments.Add(new Segment { Id = Guid.NewGuid(), TripId = trip.Id, UserId = user.Id, FromPlaceId = first.Id, ToPlaceId = last.Id,
            Mode = "", EstimatedDurationSource = EstimatedDurationSource.Manual, EstimatedDuration = TimeSpan.FromHours(1) });
        await using var db = fixture.CreateContext();
        db.Trips.Add(trip);
        db.ApiTokens.Add(new() { User = null!, UserId = user.Id, Name = "planning", TokenHash = ApiTokenService.HashToken(user.Id) });
        await db.SaveChangesAsync();
        fixture.RegisterTrip(trip.Id);
        return trip;
    }

    /// <summary>One rough unclassified month shared across target types.</summary>
    private static PlanningAggregate Plan() => new(1, [new(Guid.NewGuid(), new("at", new("month", "2027-03")))]);

    /// <summary>Uses production MVC/authentication/projection and the existing context factory seam.</summary>
    private Task<Microsoft.AspNetCore.Builder.WebApplication> HostAsync(ApplicationDbContext db) =>
        IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddLogging(l => l.AddProvider(logs));
            services.AddScoped(_ => fixture.CreateContext());
            services.AddSingleton(Mock.Of<IIconColorProvider>());
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new Factory(fixture));
            services.AddSingleton(Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
        }, app => { app.Environment.WebRootPath = CreateTestDirectory(); });

    /// <summary>Fresh contexts keep owner/public snapshots independent of the request's mutation tracker.</summary>
    private sealed class Factory(PostgresImportTestFixture fixture) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => fixture.CreateContext();
    }

    /// <summary>Injects one failure only after the production importer has actually rebuilt children.</summary>
    private sealed class FailAfterRebuild : DbCommandInterceptor
    {
        /// <summary>Confirms that the injected failure follows actual replacement inserts.</summary>
        public bool Rebuilt { get; private set; }
        /// <summary>Rejects the first measurement read after the rebuilt graph was sent to PostgreSQL.</summary>
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"Places\"", StringComparison.Ordinal)) Rebuilt = true;
            if (Rebuilt && command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)
                && command.CommandText.Contains("\"Segments\"", StringComparison.Ordinal)) throw new InvalidOperationException("Induced late reconciliation failure");
            return ValueTask.FromResult(result);
        }
    }
}
