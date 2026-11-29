using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wayfarer.Services.TripMetadataReceipts;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class SegmentConditionalPostgresTests
{
    /// <summary>Independently protected original route and Notes intent survive either sequential save order.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IndependentRouteAndNotes_PreserveBoth(bool notesFirst)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        using var bearer = Bearer(app, seed.UserId);
        var id = seed.SegmentId!.Value;
        var state = await PublishedStateAsync(app, seed);
        var original = state.SegmentsById[id];
        async Task SaveNotes()
        {
            using var response = await PatchAsync(bearer, seed, false, original.OriginalValues!.NotesHtml, "Independent Notes");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        if (notesFirst) await SaveNotes();
        using var route = await SaveAsync(web, seed, RouteRequest(state, id).ToJsonString());
        Assert.True(route.StatusCode == HttpStatusCode.OK, await route.Content.ReadAsStringAsync());
        if (!notesFirst) await SaveNotes();
        await using var verify = fixture.CreateContext();
        var stored = await ReadAsync(verify, seed);
        Assert.Equal("Independent Notes", stored.Notes);
        Assert.Equal(123, stored.EstimatedDuration!.Value.TotalMinutes);
        Assert.Equal(original.WaypointPlaceIds, stored.Waypoints.Select(w => w.PlaceId));
    }

    /// <summary>Unchanged Notes never assigns or normalizes the stored nullable value during a route save.</summary>
    [PostgresTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("original<script>historical</script>")]
    public async Task RouteOnly_PreservesExactUntouchedNotes(string? notes)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await db.Segments.Where(s => s.Id == seed.SegmentId).ExecuteUpdateAsync(s => s.SetProperty(s => s.Notes, notes));
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        var request = RouteRequest(await PublishedStateAsync(app, seed), seed.SegmentId!.Value);
        request["value"]!["expected"] = new JsonObject { ["notesHtml"] = null };
        request["value"]!["changes"] = new JsonObject { ["notesHtml"] = null };
        using var response = await SaveAsync(web, seed, request.ToJsonString());
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await using var verify = fixture.CreateContext();
        Assert.Equal(notes, (await ReadAsync(verify, seed)).Notes);
    }

    /// <summary>Nullable original Notes with Set or Clear commits together with route measurements in one request.</summary>
    [PostgresTheory]
    [InlineData(null, "")]
    [InlineData(null, "<p>New Notes</p>")]
    [InlineData("original notes", "")]
    public async Task CombinedSetOrClear_CommitsBoth(string? original, string desired)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await db.Segments.Where(s => s.Id == seed.SegmentId).ExecuteUpdateAsync(s => s.SetProperty(s => s.Notes, original));
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        var request = RouteRequest(await PublishedStateAsync(app, seed), seed.SegmentId!.Value, desired);
        using var response = await SaveAsync(web, seed, request.ToJsonString());
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await using var verify = fixture.CreateContext();
        var stored = await ReadAsync(verify, seed);
        Assert.Equal(desired, stored.Notes);
        Assert.Equal(123, stored.EstimatedDuration!.Value.TotalMinutes);
    }

    /// <summary>Each original route dimension and independent Notes veto a combined stale save before any effects.</summary>
    [PostgresTheory]
    [InlineData("notes")]
    [InlineData("route")]
    [InlineData("anchor")]
    [InlineData("scope")]
    [InlineData("waypoint")]
    [InlineData("profile")]
    [InlineData("measurement")]
    [InlineData("provenance")]
    [InlineData("order")]
    public async Task StaleOriginal_RejectsCombinedWithoutPartialWrites(string drift)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        var request = RouteRequest(await PublishedStateAsync(app, seed), seed.SegmentId!.Value, "My Notes");
        await using (var other = fixture.CreateContext())
        {
            var segment = await other.Segments.FindAsync(seed.SegmentId);
            if (drift == "notes") segment!.Notes = "Other Notes";
            if (drift == "route") segment!.RouteGeometry = null;
            if (drift == "profile") { segment!.Mode = seed.SecondProfileKey; segment.TransportProfileId = seed.SecondProfileId; }
            if (drift == "measurement") segment!.EstimatedDistanceKm = 42;
            if (drift == "provenance") segment!.RouteAttribution = "New attribution";
            if (drift == "order") segment!.DisplayOrder++;
            if (drift == "scope")
            {
                var region = new Region { Id = Guid.NewGuid(), TripId = seed.TripId, UserId = seed.UserId, Name = "Moved anchor scope" };
                other.Regions.Add(region);
                (await other.Places.FindAsync(seed.FromId))!.RegionId = region.Id;
            }
            if (drift == "anchor") (await other.Places.FindAsync(seed.FromId))!.Location = new(10, 10) { SRID = 4326 };
            if (drift == "waypoint") (await other.Set<SegmentWaypoint>().FirstAsync(w => w.SegmentId == seed.SegmentId)).RouteVertexIndex = null;
            await other.SaveChangesAsync();
        }
        var before = await SnapshotAsync(seed);
        var save = await PrepareSaveAsync(web, seed, request);
        using var rejected = await save.Send();
        await AssertTerminalRefusalAsync(rejected, save.Permit, 409,
            drift is "anchor" or "scope" ? "mutation-dependency-stale" : "mutation-base-stale");
        Assert.Equal(before, await SnapshotAsync(seed));
    }

    /// <summary>Validation and an application failure both preserve route, Notes, children and Trip freshness atomically.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombinedFailure_LeavesBothUnchanged(bool applicationFailure)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        var failure = new FailCommit(false) { Enabled = false };
        await using var app = await StartAsync(db, failure);
        using var web = await WebAsync(app, seed.UserId);
        var request = RouteRequest(await PublishedStateAsync(app, seed), seed.SegmentId!.Value,
            "My Notes", applicationFailure ? 123 : double.MaxValue);
        var dispatch = await PrepareSaveAsync(web, seed, request);
        var before = await SnapshotAsync(seed);
        failure.Enabled = applicationFailure;
        using var rejected = await dispatch.Send();
        Assert.Equal(applicationFailure ? HttpStatusCode.InternalServerError : HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(before, await SnapshotAsync(seed));
    }

    /// <summary>Notes alone preserves explicit route-clear consent; authored stale Notes still rejects the combined attempt.</summary>
    [PostgresFact]
    public async Task NotesChange_PreservesRouteClearAuthority()
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        var id = seed.SegmentId!.Value;
        var state = await PublishedStateAsync(app, seed);
        var original = state.SegmentsById[id].OriginalValues!.NotesHtml;
        var request = RouteRequest(state, id, replacementVia: seed.AlternateId);
        var body = request.ToJsonString();
        var beforePreview = await SnapshotAsync(seed);
        using var challenge = await SaveAsync(web, seed, body);
        Assert.Equal(HttpStatusCode.Conflict, challenge.StatusCode);
        Assert.Contains("mutation-review-required", await challenge.Content.ReadAsStringAsync());
        using var preview = await web.PostAsync(WebUrl(seed.TripId, id) + "/route-clear-preview",
            new StringContent(TripMetadataReceiptHttp.MarkTypedBody(TripMetadataIdentity.SegmentVersion, body), Encoding.UTF8, "application/json"));
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var reviewed = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(reviewed.GetProperty("requiresConfirmation").GetBoolean());
        var consent = reviewed.GetProperty("confirmation").GetProperty("token").GetString()!;
        Assert.Equal(beforePreview, await SnapshotAsync(seed));
        using var notes = await PatchAsync(web, seed, true, original, "Later Notes");
        Assert.Equal(HttpStatusCode.OK, notes.StatusCode);
        var before = await SnapshotAsync(seed);
        var altered = request.DeepClone().AsObject();
        altered["value"]!["durationChange"]!["minutes"] = 124;
        using var staleConsent = await SaveAsync(web, seed, altered.ToJsonString(), consent);
        Assert.Equal(HttpStatusCode.Conflict, staleConsent.StatusCode);
        Assert.Contains("segment-route-clear-confirmation-stale", await staleConsent.Content.ReadAsStringAsync());
        Assert.False(staleConsent.Headers.Contains(SegmentReceiptTokens.ClearHeader));
        Assert.Equal(before, await SnapshotAsync(seed));
        var combined = RouteRequest(state, id, "My stale Notes", replacementVia: seed.AlternateId);
        using var rejected = await SaveAsync(web, seed, combined.ToJsonString(), consent);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Contains("mutation-base-stale", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(before, await SnapshotAsync(seed));
        using var saved = await SaveAsync(web, seed, body, consent);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        await using var verify = fixture.CreateContext();
        var stored = await ReadAsync(verify, seed);
        Assert.Null(stored.RouteGeometry);
        Assert.Equal("Later Notes", stored.Notes);
        Assert.Equal(seed.AlternateId, stored.Waypoints.First().PlaceId);
    }

    /// <summary>Malformed originals, unsupported dialects and ambiguous new envelopes never fall back to complete saves.</summary>
    [PostgresTheory]
    [InlineData("contract")]
    [InlineData("token")]
    [InlineData("original")]
    [InlineData("unchanged-original")]
    [InlineData("legacy")]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    public async Task StrictRouteDialect_RejectsWithoutWrites(string invalid)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        var id = seed.SegmentId!.Value;
        var state = await PublishedStateAsync(app, seed);
        var request = RouteRequest(state, id, "My Notes");
        var draft = request["value"]!.AsObject();
        if (invalid == "contract") draft["contract"] = "future-unsupported";
        if (invalid == "token") draft["originalRouteToken"] = state.SegmentsById[id].AggregateConcurrencyToken;
        if (invalid == "original") draft.Remove("expected");
        if (invalid == "unchanged-original")
        {
            draft["expected"]!["notesHtml"] = 5;
            draft["changes"]!["notesHtml"] = null;
        }
        if (invalid == "legacy") draft["notesHtml"] = "Unconditional";
        if (invalid == "unknown") draft["changes"]!["route"] = null;
        var json = request.ToJsonString();
        if (invalid == "duplicate")
            json = json.Replace("\"contract\":", "\"contract\":\"segment-route-notes-1\",\"contract\":", StringComparison.Ordinal);
        var before = await SnapshotAsync(seed);
        var identity = WebIdentity(seed.UserId, seed.TripId, id, "segment-save");
        var route = WebUrl(seed.TripId, id);
        var save = await TripMetadataReceiptHttp.PrepareCorrelatedAsync(web, identity, HttpMethod.Put, route + "/receipt", json);
        using var rejected = await save.Send();
        await AssertTerminalRefusalAsync(rejected, save.Permit, 400, "mutation-request-invalid");
        if (invalid == "token")
        {
            var body = TripMetadataReceiptHttp.MarkTypedBody(identity.Contract, json);
            using var preview = await web.PostAsync(route + "/route-clear-preview", new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, preview.StatusCode);
            Assert.Contains("mutation-request-invalid", await preview.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, await SnapshotAsync(seed));
    }
}
