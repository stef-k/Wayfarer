using Wayfarer.Parsers;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Planning;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Models;
using Wayfarer.Services;

using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    /// <summary>Private qualifiers bind the comparison even when both reader choices look identical.</summary>
    [PostgresFact]
    public async Task GuideBindsTheSecondSavedVisit()
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        PlanningEntry Visit(string id, int offset, int minutes) => new(Guid.Parse(id),
            new("at", new("dateTime", "2027-10-31T03:30", "Europe/Athens", offset)), AllocationMinutes: minutes);
        var first = Visit("ffffffff-ffff-4fff-8fff-ffffffffffff", 10800, 90);
        var second = Visit("11111111-1111-4111-8111-111111111111", 7200, 30);
        region.Planning = new(1, [first, second]);
        PlanningValidation.Validate(region.Planning, "region");
        await using var db = fixture.CreateContext();
        db.Update(trip);
        await db.SaveChangesAsync();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        using var reader = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        var route = $"/api/trips/{trip.Id}/editor/guide";
        var url = $"/Public/Trips/{trip.Id}/schedule";
        async Task<Func<Task<HttpResponseMessage>>> Choose(bool update, bool remove = false)
        {
            var review = await client.GetFromJsonAsync<JsonElement>(route);
            var rows = review.GetProperty("rows");
            Assert.Equal(1, rows[0].GetProperty("position").GetInt32());
            Assert.Equal(2, rows[1].GetProperty("position").GetInt32());
            Assert.Equal(region.Planning?.Entries[1].AllocationMinutes, rows[1].GetProperty("allocationMinutes").GetInt32());
            if (update)
                Assert.Equal(7200, rows[1].GetProperty("when").GetProperty("value").GetProperty("selectedOffsetSeconds").GetInt32());
            var key = rows[1].GetProperty("key").GetString();
            Assert.EndsWith(second.Id.ToString(), key);
            Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("approved").ValueKind);
            if (!update) Assert.Equal("03:30", rows[1].GetProperty("approved").GetProperty("clock").GetString());
            var snapshot = review.GetProperty("snapshot");
            var mode = "times";
            var choices = new[] { new { key, update, clock = true, until = false } }.Take(remove ? 0 : 1);
            var response = await client.PostAsJsonAsync(route + "/preview", new { snapshot, mode, choices });
            response.EnsureSuccessStatusCode();
            var preview = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("preview");
            var identity = new TripMetadataIdentity(TripMetadataIdentity.StructureVersion, trip.UserId, "web",
                "guide-save", trip.Id, "", Guid.Empty, default) { Target = new("trip", trip.Id) };
            return await TripMetadataReceiptHttp.PrepareTypedAsync(client, identity, HttpMethod.Patch, route,
                JsonSerializer.Serialize(new { snapshot, mode, choices, preview }));
        }
        var stale = await Choose(true);
        region.Planning = new(1, [first with { AllocationMinutes = 0 }, second]);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await stale()).StatusCode);
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Choose(true))());
        var published = await reader.GetStringAsync(url);
        Assert.Contains("03:30", published);
        foreach (var secret in new[] { "2027", "Athens", "offset", "allocation", "position", second.Id.ToString() })
            Assert.DoesNotContain(secret, published, StringComparison.OrdinalIgnoreCase);
        region.Planning = new(1, [first, second with
        {
            Label = "PRIVATE", AllocationMinutes = 45, When = new("at", new("dateTime", "2027-11-01T10:00"))
        }]);
        await db.SaveChangesAsync();
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Choose(false))());
        Assert.Equal(published, await reader.GetStringAsync(url));
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Choose(false, true))());
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
    }

    /// <summary>Exercise real permits, server previews and public bytes across independent review sessions.</summary>
    [PostgresFact]
    public async Task GuideOnlyMovesOnExplicitConsent()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var reader = app.GetTestClient();
        using var client = app.GetTestClient();
        var route = $"/api/trips/{trip.Id}/editor/guide";
        var url = $"/Public/Trips/{trip.Id}/schedule";
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
        Assert.False((await reader.PostAsJsonAsync(route + "/operations", new { })).IsSuccessStatusCode);
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        var identity = new TripMetadataIdentity(TripMetadataIdentity.StructureVersion, trip.UserId, "web",
            "guide-save", trip.Id, "", Guid.Empty, default) { Target = new("trip", trip.Id) };
        async Task<Func<Task<HttpResponseMessage>>> Review(string mode, params int[] selected)
        {
            var response = await client.GetAsync(route);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            var review = await response.Content.ReadFromJsonAsync<JsonElement>();
            var choices = review.GetProperty("rows").EnumerateArray().Select(row =>
            {
                var index = int.Parse(row.GetProperty("label").GetString()![^1..]);
                var prior = row.TryGetProperty("approved", out var value) && value.ValueKind == JsonValueKind.Object;
                var update = !prior || index == 3;
                var clock = mode == "times" && index != 0 && (update || value.GetProperty("clock").ValueKind == JsonValueKind.String);
                return new { index, key = row.GetProperty("key").GetString(), update, clock };
            }).Where(x => selected.Contains(x.index)).Select(x =>
                new { x.key, x.update, x.clock, until = false }).ToArray();
            var snapshot = review.GetProperty("snapshot").GetString();
            string? preview = null;
            if (mode != "hidden")
            {
                var proposal = await client.PostAsJsonAsync(route + "/preview", new { snapshot, mode, choices });
                proposal.EnsureSuccessStatusCode();
                preview = (await proposal.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("preview").GetString();
            }
            return await TripMetadataReceiptHttp.PrepareTypedAsync(client, identity, HttpMethod.Patch, route,
                JsonSerializer.Serialize(new { snapshot, mode, choices, preview }));
        }
        var root = await db.Trips.SingleAsync(t => t.Id == trip.Id);
        PlanningEntry Stop(int day, string clock) => new(Guid.NewGuid(),
            new("at", new("dateTime", $"2027-06-{day:00}T{clock}")), "PRIVATE-" + (day - 9));
        var museum = Stop(10, "10:00");
        var lunch = Stop(11, "13:00");
        var ferry = Stop(12, "17:00");
        root.Planning = new(1, [museum, lunch, ferry]);
        await db.SaveChangesAsync();
        var publish = await Review("times", 1, 2, 3);
        await TripMetadataReceiptHttp.StructureResultAsync(await publish());
        using var publicReply = await reader.GetAsync(url);
        Assert.True(publicReply.Headers.CacheControl?.NoStore);
        var first = await publicReply.Content.ReadAsStringAsync();
        Assert.DoesNotContain("PRIVATE", first);
        Assert.DoesNotContain("2027", first);
        Assert.DoesNotContain(museum.Id.ToString(), first);
        Assert.Contains("17:00", first);
        // Two tabs may hold different permits for the same publication revision.
        var left = await Review("times", 1, 2, 3);
        var right = await Review("times", 1, 2, 3);
        var replies = await Task.WhenAll(left(), right());
        Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.OK);
        Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.Conflict);
        var stale = await Review("times", 1, 2);
        var appointment = Stop(9, "08:00");
        root.Planning = new(1, [appointment, museum, lunch, ferry]);
        await db.SaveChangesAsync();
        Assert.Equal(first, await reader.GetStringAsync(url));
        Assert.Equal(HttpStatusCode.Conflict, (await stale()).StatusCode);
        root.Planning = new(1, [appointment, museum, lunch, ferry with { When = Stop(12, "18:00").When }]);
        await db.SaveChangesAsync();
        var other = await Review("days", 1);
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("times", 1, 2, 3))());
        Assert.Equal(first.Replace("17:00", "18:00"), await reader.GetStringAsync(url));
        Assert.Equal(HttpStatusCode.Conflict, (await other()).StatusCode);
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("times", 0, 1, 2, 3))());
        Assert.DoesNotContain("08:00", await reader.GetStringAsync(url));
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("days", 0, 1, 3))());
        var days = await reader.GetFromJsonAsync<JsonElement[]>(url);
        Assert.Equal([1, 2, 4], days!.Select(d => d.GetProperty("day").GetInt32()));
        Assert.DoesNotContain("18:00", await reader.GetStringAsync(url));
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("times", 0, 1, 3))());
        var retained = await reader.GetStringAsync(url);
        Assert.DoesNotContain("10:00", retained);
        var beforeClear = root.Planning;
        root.Planning = null;
        await db.SaveChangesAsync();
        Assert.Equal(retained, await reader.GetStringAsync(url));
        var comparison = await client.GetFromJsonAsync<JsonElement>(route);
        var revoke = await TripMetadataReceiptHttp.PrepareTypedAsync(client, identity, HttpMethod.Patch, route,
            JsonSerializer.Serialize(new { mode = "hidden", snapshot = comparison.GetProperty("revision"), choices = Array.Empty<object>() }));
        root.Planning = beforeClear;
        await db.SaveChangesAsync();
        var delayed = await Review("times", 1, 3);
        await TripMetadataReceiptHttp.StructureResultAsync(await revoke());
        Assert.Equal(HttpStatusCode.Conflict, (await delayed()).StatusCode);
        await TripMetadataReceiptHttp.StructureResultAsync(await publish());
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
    }

    /// <summary>Public object changes and lifetime loss use the real database triggers, including bulk deletion.</summary>
    [PostgresFact]
    public async Task GuideFollowsObjectsButNeverReappearsAfterLifetimeLoss()
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        var area = region.Areas.Single();
        trip.Planning = Plan();
        area.Planning = Plan();
        region.Planning = new(1, [new(Guid.NewGuid(), new("period",
            Start: new("known", new("date", "2027-01-01")), End: new("known", new("date", "2027-01-04"))), Kind: "stay")]);
        region.Places.First().Planning = new(1, [new(Guid.NewGuid(), new("flexible"))]);
        trip.Segments.Single().Planning = Plan();
        await using var db = fixture.CreateContext();
        db.Update(trip);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        using var reader = app.GetTestClient();
        var route = $"/api/trips/{trip.Id}/editor/guide";
        var url = $"/Public/Trips/{trip.Id}/schedule";
        var foreign = (await fixture.CreateUserAsync()).Id;
        UserConnectionTokenHttpTests.Cookie(client, app.Services, foreign);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route)).StatusCode);
        var denied = await TripMetadataReceiptHttp.DispatchWebStructureAsync(client, foreign, trip.Id,
            new("trip", trip.Id), "guide-save", HttpMethod.Patch, route, new { mode = "hidden" });
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        client.DefaultRequestHeaders.Remove("Cookie");
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);

        await PublishAll(trip, client, reader);
        var rows = await reader.GetFromJsonAsync<JsonElement[]>(url);
        Assert.Equal(5, rows!.Length);
        await CheckGuideCopiesAsync(trip, foreign);
        Assert.Equal(4, rows[0].GetProperty("through").GetInt32());
        await db.Areas.Where(a => a.Id == area.Id).ExecuteUpdateAsync(set => set.SetProperty(a => a.Name, "Renamed area"));
        Assert.Contains("Renamed area", await reader.GetStringAsync(url));
        await db.Areas.Where(a => a.Id == area.Id).ExecuteDeleteAsync();
        db.Areas.Add(new Area { Id = area.Id, Name = "Replacement", RegionId = region.Id, Geometry = area.Geometry, Planning = area.Planning });
        await db.SaveChangesAsync();
        Assert.Equal(4, (await reader.GetFromJsonAsync<JsonElement[]>(url))!.Length);
        var root = db.Trips.Where(t => t.Id == trip.Id);
        await root.ExecuteUpdateAsync(set => set.SetProperty(t => t.IsPublic, false));
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
        await root.ExecuteUpdateAsync(set => set.SetProperty(t => t.IsPublic, true));
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
        await PublishAll(trip, client, reader);
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        await using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TripWayfarerKmlExporter.BuildKml(trip)));
        await importer.ImportWithReviewAsync(file, trip.UserId, TripImportMode.Upsert);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
    }

    /// <summary>Retained Areas require continuous viewer membership, even across separate deletions.</summary>
    [PostgresTheory]
    [InlineData("keep", "keep")]
    [InlineData("delete", "keep")]
    [InlineData("keep", "delete")]
    [InlineData("delete", "delete")]
    public async Task GuideAreaDestination(string places, string areas)
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        var area = region.Areas.Single();
        trip.Planning = Plan();
        area.Planning = Plan();
        await using var db = fixture.CreateContext();
        db.Update(trip);
        var second = new Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = trip.UserId, Name = "Elsewhere" };
        second.Places.Add(new Place { Id = Guid.NewGuid(), RegionId = second.Id, UserId = trip.UserId,
            Name = "Another", Location = region.Places.First().Location });
        db.Regions.Add(second);
        await db.SaveChangesAsync();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        using var reader = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        var url = $"/Public/Trips/{trip.Id}/schedule";
        async Task Delete(Guid id, string placeChoice, string areaChoice)
        {
            await using var fresh = fixture.CreateContext();
            var service = new PlaceRegionLifecycleService(fresh, Models.RegionDeletionTestGraph.Confirmation());
            var preview = await service.PreviewRegionDeletionAsync(trip.Id, id, trip.UserId, new(placeChoice, areaChoice), default);
            await service.ConfirmRegionDeletionAsync(trip.Id, id, trip.UserId,
                new(placeChoice, areaChoice, preview.Confirmation.Token), default);
        }

        await PublishAll(trip, client, reader);
        area.Planning = Plan();
        await db.SaveChangesAsync();
        await Delete(region.Id, places, areas);
        var continuous = places == "keep" && areas == "keep";
        var first = await reader.GetStringAsync(url);
        Assert.Contains(trip.Id.ToString(), first);
        Assert.Equal(continuous, first.Contains(area.Id.ToString()));
        Assert.Equal(continuous, await db.Database.SqlQuery<bool>($"""
            SELECT guide::text LIKE {'%' + area.Id.ToString() + '%'} AS "Value" FROM public."Trips" WHERE "Id" = {trip.Id}
            """).SingleAsync());
        await Delete(second.Id, "keep", "keep");
        Assert.Equal(first, await reader.GetStringAsync(url));
        if (!continuous && areas == "keep")
        {
            await PublishAll(trip, client, reader);
            Assert.Contains(area.Id.ToString(), await reader.GetStringAsync(url));
        }
    }

    /// <summary>Cross-zone travel has two local anchors and one independently selectable occurrence.</summary>
    [PostgresFact]
    public async Task GuideTravelPreservesBothLocalDays()
    {
        var trip = await SeedAsync();
        PlanningEntry Flight(string arrival) => new(Guid.NewGuid(), new("period",
            Start: new("known", new("dateTime", "2027-06-11T00:30", "Asia/Tokyo")),
            End: new("known", new("dateTime", arrival, "America/Los_Angeles"))), Kind: "travel");
        trip.Planning = new(1, [Flight("2027-06-10T18:30"), Flight("2027-06-11T18:30"), Flight("2027-06-12T18:30")]);
        PlanningValidation.Validate(trip.Planning, "trip");
        await using var db = fixture.CreateContext();
        db.Update(trip);
        await db.SaveChangesAsync();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        using var reader = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        var review = await client.GetFromJsonAsync<JsonElement>($"/api/trips/{trip.Id}/editor/guide");
        Assert.All(review.GetProperty("rows").EnumerateArray(), row =>
        {
            var current = row.GetProperty("current");
            Assert.True(current.GetProperty("independent").GetBoolean());
            Assert.Equal("00:30", current.GetProperty("clock").GetString());
            Assert.Equal("18:30", current.GetProperty("until").GetString());
        });
        foreach (var (clock, until) in new[] { (true, true), (true, false), (false, true), (false, false) })
        {
            await PublishAll(trip, client, reader, clock, until);
            var json = await reader.GetStringAsync($"/Public/Trips/{trip.Id}/schedule");
            Assert.DoesNotContain("2027", json);
            Assert.DoesNotContain("Tokyo", json);
            var rows = JsonSerializer.Deserialize<JsonElement[]>(json)!;
            Assert.Equal([1, 2, 3], rows.Select(row => row.GetProperty("endDay").GetInt32()).Order());
            Assert.All(rows, row =>
            {
                Assert.Equal(2, row.GetProperty("startDay").GetInt32());
                Assert.Equal(JsonValueKind.Null, row.GetProperty("through").ValueKind);
                Assert.Equal(clock ? "00:30" : null, row.GetProperty("clock").GetString());
                Assert.Equal(until ? "18:30" : null, row.GetProperty("until").GetString());
            });
        }

        // The arrival groups the reverse journey. Withholding it puts the journey after both periods.
        PlanningEntry Period(int hour) => new(Guid.NewGuid(), new("period",
            Start: new("known", new("dateTime", $"2027-06-10T{hour}:00")),
            End: new("known", new("dateTime", $"2027-06-10T{hour + 1}:00"))));
        var flights = trip.Planning.Entries;
        trip.Planning = new(1, [Period(20) with { Id = flights[1].Id }, flights[0], Period(10) with { Id = flights[2].Id }]);
        await db.SaveChangesAsync();
        foreach (var disclose in new[] { true, false })
        {
            await PublishAll(trip, client, reader, true, disclose);
            var ordered = await reader.GetFromJsonAsync<JsonElement[]>($"/Public/Trips/{trip.Id}/schedule");
            var expected = disclose ? new[] { "10:00", "00:30", "20:00" } : ["10:00", "20:00", "00:30"];
            Assert.Equal(expected, ordered!.Select(row => row.GetProperty("clock").GetString()));
        }
    }

    /// <summary>Confirm the exact preview of every current occurrence with the chosen clock permissions.</summary>
    private static async Task PublishAll(Trip trip, HttpClient client, HttpClient reader,
        bool clock = false, bool until = false)
    {
        var mode = clock || until ? "times" : "days";
        var route = $"/api/trips/{trip.Id}/editor/guide";
        var url = $"/Public/Trips/{trip.Id}/schedule";
        var review = await client.GetFromJsonAsync<JsonElement>(route);
        var snapshot = review.GetProperty("snapshot");
        var choices = review.GetProperty("rows").EnumerateArray().Select(row =>
            new { key = row.GetProperty("key"), update = true, clock, until }).ToArray();
        var proposal = await client.PostAsJsonAsync(route + "/preview", new { snapshot, mode, choices });
        proposal.EnsureSuccessStatusCode();
        var result = await proposal.Content.ReadFromJsonAsync<JsonElement>();
        var preview = result.GetProperty("preview");
        await TripMetadataReceiptHttp.StructureResultAsync(await TripMetadataReceiptHttp.DispatchWebStructureAsync(
            client, trip.UserId, trip.Id, new("trip", trip.Id), "guide-save", HttpMethod.Patch, route,
            new { snapshot, mode, choices, preview }));
        Assert.Equal(result.GetProperty("rows").GetRawText(), await reader.GetStringAsync(url));
    }

    /// <summary>Exercise each constructor with real approved state on its source before any public toggle.</summary>
    private async Task CheckGuideCopiesAsync(Trip source, string foreign)
    {
        await using var verify = fixture.CreateContext();
        async Task Hidden(Guid id)
        {
            fixture.RegisterTrip(id);
            Assert.True(await verify.Database.SqlQuery<bool>($"""
                SELECT guide IS NULL AS "Value" FROM public."Trips" WHERE "Id" = {id}
                """).SingleAsync());
        }
        await using var clone = fixture.CreateContext();
        var copy = await new TripCloneCoordinator(clone).CloneAsync(source.Id, foreign);
        await Hidden(Assert.IsType<Guid>(copy.ClonedTripId));
        foreach (var second in new Guid?[] { null, source.Id })
        {
            await using var db = fixture.CreateContext();
            var result = await new TripCompositionService(db).CreateAsync(source.UserId, source.Id, second, null, null);
            await Hidden(result.TripId);
        }
    }
}
