using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using Moq;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;
using static Wayfarer.Tests.Controllers.TripMetadataReceiptHttp;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Actual owner snapshots preserve null and zero order and legacy fill for checked Area consent.</summary>
    [PostgresFact]
    public async Task StructureReceipt_OwnerSnapshotsSupplyExactAreaDeletionOriginals()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var region = await SeedStructureRegionAsync(db, trip);
        var polygon = new Polygon(new LinearRing([new(0, 0), new(0, 2), new(2, 2), new(0, 0)])) { SRID = 4326 };
        var plan = new PlanningAggregate(1, [new(Guid.NewGuid(), new("unspecified"))]);
        var area = new Area { Id = Guid.NewGuid(), RegionId = region.Id, Name = "Legacy fill",
            Geometry = polygon, DisplayOrder = null, FillHex = " #123aCD ", Planning = plan };
        var sibling = new Area { Id = Guid.NewGuid(), RegionId = region.Id, Name = "Zero order", Geometry = polygon, DisplayOrder = 0 };
        db.Areas.AddRange(area, sibling);
        await db.SaveChangesAsync();
        using var logs = new TestLogProvider();
        var webRoot = CreateTestDirectory();
        await using var app = await StartAsync(db, servicesOverride: services =>
        {
            services.AddLogging(options => options.AddProvider(logs));
            services.AddSingleton<IWebHostEnvironment>(Mock.Of<IWebHostEnvironment>(environment => environment.WebRootPath == webRoot));
        });
        using var bearer = Bearer(app, trip.UserId);
        using var web = await WebAsync(app, trip.UserId);
        const string contract = TripMetadataIdentity.StructureVersion;
        var endpoint = $"/api/trips/{trip.Id}";
        using var ownerReply = await bearer.GetAsync(endpoint + "/planning?contract=" + contract);
        Assert.Equal(HttpStatusCode.OK, ownerReply.StatusCode);
        Assert.True(ownerReply.Headers.CacheControl is { Private: true, NoStore: true });
        var owner = await ownerReply.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(trip.UserId, owner.GetProperty("subjectId").GetString());
        var areas = owner.GetProperty("regions")[0].GetProperty("areas");
        var stored = areas.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == area.Id);
        var siblingStored = areas.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == sibling.Id);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("displayOrder").ValueKind);
        Assert.Equal(0, siblingStored.GetProperty("displayOrder").GetInt32());
        Assert.Equal(area.FillHex, stored.GetProperty("fillHex").GetString());

        using var editorReply = await web.GetAsync(endpoint + "/editor");
        Assert.True(editorReply.IsSuccessStatusCode,
            string.Join("\n", logs.Entries.Where(entry => entry.Exception != null).Select(entry => entry.Exception!.GetType().Name)));
        Assert.Equal("3", Assert.Single(editorReply.Headers.GetValues("X-Wayfarer-Trip-Dispatch")));
        var editor = (await editorReply.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("areasById");
        Assert.Equal(JsonValueKind.Null, editor.GetProperty(area.Id.ToString()).GetProperty("originalValues").GetProperty("displayOrder").ValueKind);
        Assert.Equal(0, editor.GetProperty(sibling.Id.ToString()).GetProperty("originalValues").GetProperty("displayOrder").GetInt32());

        var protectedBase = endpoint + $"/conditional/areas/{area.Id}";
        using var preview = await bearer.PostAsJsonAsync(protectedBase + "/deletion-preview",
            AreaDeletionOriginals(areas, region.Id, area.Id));
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var body = JsonSerializer.Serialize(new { receiptContract = contract, confirmationToken =
            (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmation").GetProperty("token").GetString() });
        var route = protectedBase + "/deletion/receipt";
        var identity = new TripMetadataIdentity(contract, trip.UserId, "bearer", "area-delete", trip.Id, "", Guid.Empty, default)
            { Target = new("area", area.Id) };
        var permit = await TripMetadataReceiptHttp.IssueTypedAsync(bearer, identity, route, body);
        using var reply = await TripMetadataReceiptHttp.SendAsync(bearer, HttpMethod.Post, route, permit, body);
        Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync());
        var result = (await TripMetadataReceiptHttp.EvidenceAsync(reply, permit, "applied")).GetProperty("result");
        Assert.Equal(area.Id, result.GetProperty("id").GetGuid());
        Assert.Equal(TripStructureDigests.Planning(plan), result.GetProperty("planningDigest").GetString());
        Assert.Equal(sibling.Id, result.GetProperty("areaOrder").GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(1, result.GetProperty("areaOrder").GetProperty("items")[0].GetProperty("displayOrder").GetInt32());
    }

    /// <summary>A tied rename changes the deletion consequence before Confirm. Only a fresh preview can now apply.</summary>
    [PostgresFact]
    public async Task AreaDeletionApproval_AD02_AD03_RejectsTiedRenameAndCommitsFreshOrder()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (region, area, siblings) = await SeedAreaDeletionAsync(db, trip);
        var (alpha, bravo) = (siblings[0], siblings[1]);
        await using var app = await StartAsync(db);
        using var bearer = Bearer(app, trip.UserId);
        var path = AreaDeletionPath(trip, area);
        var route = path + "/deletion/receipt";
        var originals = await ReadAreaDeletionOriginalsAsync(bearer, trip, region, area);
        var old = await ReadAreaPreviewAsync(bearer, path + "/deletion-preview", originals, "AD-02 old preview");
        var oldBody = FreezeAreaDeletion(old);
        var oldPermit = await IssueTypedAsync(bearer, AreaDeletionIdentity(trip, area), route, oldBody);

        await RenameAreaAsync(alpha.Id, "Zulu");
        var postRename = await ReadAreaDeletionStateAsync(trip, region);
        Assert.Equal(new[] { area.Id, bravo.Id, alpha.Id }, AreaIds(postRename.GetProperty("areas")));
        using var stale = await SendAsync(bearer, HttpMethod.Post, route, oldPermit, oldBody);
        await RecordAreaWireAsync("AD-02 old confirmation", route, stale);
        var afterStale = await ReadAreaDeletionStateAsync(trip, region);
        AreaEvidence("persistence", "AD-02 post-rename vs old confirmation", new { postRename, afterStale });
        var refused = await AssertAreaRefusalAsync(stale, oldPermit, "area-deletion-preview-stale");
        Assert.Equal(new[] { alpha.Id, bravo.Id }, PreviewAreaIds(old));
        Assert.Equal(postRename.GetRawText(), afterStale.GetRawText());

        var refreshed = await ReadAreaDeletionOriginalsAsync(bearer, trip, region, area);
        var fresh = await ReadAreaPreviewAsync(bearer, path + "/deletion-preview", refreshed, "AD-03 fresh preview");
        var reviewed = PreviewAreaIds(fresh);
        Assert.Equal(new[] { bravo.Id, alpha.Id }, reviewed);
        var body = FreezeAreaDeletion(fresh);
        var permit = await IssueTypedAsync(bearer, AreaDeletionIdentity(trip, area), route, body);
        using var confirmed = await SendAsync(bearer, HttpMethod.Post, route, permit, body);
        await RecordAreaWireAsync("AD-03 fresh confirmation", route, confirmed);
        var applied = await EvidenceAsync(confirmed, permit, "applied");
        var committed = await ReadAreaDeletionStateAsync(trip, region);
        AssertAreaDeletionApplied(applied, area, region, reviewed, committed);
        Assert.True(committed.GetProperty("updatedAt").GetDateTime() > postRename.GetProperty("updatedAt").GetDateTime());
        Assert.True(JsonElement.DeepEquals(postRename.GetProperty("region"), committed.GetProperty("region")));
        Assert.Equal(postRename.GetProperty("areas").EnumerateArray().Skip(1).Select(AreaMaterialWithoutOrder),
            committed.GetProperty("areas").EnumerateArray().Select(AreaMaterialWithoutOrder));

        await AssertAreaRecoveryAsync(bearer, route, permit, body, applied, "AD-03 fresh");
        using var refusedReplay = await SendAsync(bearer, HttpMethod.Post, route, oldPermit, oldBody);
        await RecordAreaWireAsync("AD-03 stale replay", route, refusedReplay);
        var replay = await AssertAreaRefusalAsync(refusedReplay, oldPermit, "area-deletion-preview-stale");
        Assert.True(JsonElement.DeepEquals(refused, replay));
        var afterRecovery = await ReadAreaDeletionStateAsync(trip, region);
        AreaEvidence("persistence", "AD-03 preview to commit and recovery", new { reviewed, committed, afterRecovery });
        Assert.Equal(committed.GetRawText(), afterRecovery.GetRawText());
    }

    /// <summary>Projects the real owner comparison values, including the published geometry identity and exact nullable orders.</summary>
    private static object AreaDeletionOriginals(JsonElement areas, Guid regionId, Guid id)
    {
        var stored = areas.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id);
        var area = new { id, regionId, displayOrder = stored.GetProperty("displayOrder"),
            name = stored.GetProperty("name"), notes = stored.GetProperty("notes"), fillHex = stored.GetProperty("fillHex"),
            geometry = stored.GetProperty("geometryIdentity"), planning = stored.GetProperty("planning") };
        var siblings = areas.EnumerateArray().Reverse().Select(row => new { id = row.GetProperty("id"), displayOrder = row.GetProperty("displayOrder") });
        return new { expected = new { area, areas = siblings.ToArray() } };
    }

    /// <summary>Reopens the authenticated owner projection instead of inventing new comparison values in the test.</summary>
    private static async Task<object> ReadAreaDeletionOriginalsAsync(HttpClient client, Trip trip, Region region, Area area)
    {
        var owner = await client.GetFromJsonAsync<JsonElement>($"/api/trips/{trip.Id}/planning?contract={TripMetadataIdentity.StructureVersion}");
        var parent = owner.GetProperty("regions").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == region.Id);
        return AreaDeletionOriginals(parent.GetProperty("areas"), region.Id, area.Id);
    }

    /// <summary>Seeds Planning plus optional tied siblings whose names break the persisted order tie.</summary>
    private static async Task<(Region Region, Area Target, Area[] Siblings)> SeedAreaDeletionAsync(ApplicationDbContext db, Trip trip,
        bool tied = true)
    {
        var region = await SeedStructureRegionAsync(db, trip);
        var polygon = new Polygon(new LinearRing([new(0, 0), new(0, 2), new(2, 2), new(0, 0)])) { SRID = 4326 };
        var target = new Area { Id = Guid.NewGuid(), RegionId = region.Id, Name = "Target", Geometry = polygon, DisplayOrder = 1,
            Planning = new PlanningAggregate(1, [new(Guid.NewGuid(), new("unspecified"))]) };
        Area[] siblings = tied ? new[] { "Alpha", "Bravo" }.Select(name => new Area
        {
            Id = Guid.NewGuid(), RegionId = region.Id, Name = name, Geometry = polygon, DisplayOrder = 7
        }).ToArray() : [];
        db.Areas.AddRange([target, .. siblings]);
        await db.SaveChangesAsync();
        return (region, target, siblings);
    }

    /// <summary>Seeds an actual saved gallery reference without depending on an external photo provider.</summary>
    private static async Task<AreaPhotoSeed> SeedAreaPhotoAsync(ApplicationDbContext db, Area area)
    {
        var store = new TripPhotoStore(db);
        var scope = new PlanningPhotoScope("area", area.Id);
        var target = await store.TargetAsync(scope, false, default);
        Assert.NotNull(target);
        await store.SavePlanningGalleryAsync(scope, target.Instance,
            new(Guid.NewGuid(), [new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), false)]), default);
        return new(db, area.Id, target.Instance);
    }

    /// <summary>Clears only this fixture's synthetic gallery before the guarded fixture deletes its owned Trip.</summary>
    private sealed record AreaPhotoSeed(ApplicationDbContext Db, Guid AreaId, Guid Instance) : IAsyncDisposable
    {
        /// <summary>Retires the scoped fixture reference even if an assertion stops a planned deletion.</summary>
        public async ValueTask DisposeAsync() => await Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.planning_photo_uses WHERE kind = 'area' AND target_id = {AreaId} AND instance_id = {Instance}
            """);
    }

    /// <summary>Commits the competing sibling rename outside the preview and apply request contexts.</summary>
    private async Task RenameAreaAsync(Guid id, string name)
    {
        await using var db = fixture.CreateContext();
        Assert.Equal(1, await db.Areas.Where(row => row.Id == id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, name)));
    }

    /// <summary>Independently reads membership, exact Area material, ordered positions, photo references and Trip freshness.</summary>
    private async Task<JsonElement> ReadAreaDeletionStateAsync(Trip trip, Region region)
    {
        await using var db = fixture.CreateContext();
        var savedRegion = await db.Regions.Where(row => row.Id == region.Id).Select(row => new { row.Id, row.TripId, row.Name }).SingleOrDefaultAsync();
        var updatedAt = await db.Trips.Where(row => row.Id == trip.Id).Select(row => row.UpdatedAt).SingleAsync();
        var areas = await db.Areas.AsNoTracking().Where(row => row.RegionId == region.Id).OrderBy(row => row.DisplayOrder == null)
            .ThenBy(row => row.DisplayOrder).ThenBy(row => row.Name).ThenBy(row => row.Id).ToArrayAsync();
        var photos = await db.Database.SqlQuery<string>($"""
            SELECT row_to_json(p)::text AS "Value" FROM public.planning_photo_uses p
            WHERE kind = 'area' AND target_id = ANY({areas.Select(row => row.Id).ToArray()}) ORDER BY target_id
            """).ToArrayAsync();
        return JsonSerializer.SerializeToElement(new
        {
            region = savedRegion, updatedAt, areas = areas.Select(row => new
            {
                row.Id, row.RegionId, row.Name, row.DisplayOrder, row.Planning, row.Notes, row.FillHex,
                geometry = AreaGeometryIdentity.For(row.Geometry)
            }),
            photoUses = photos.Select(row => JsonSerializer.Deserialize<JsonElement>(row))
        }, JsonSerializerOptions.Web);
    }

    /// <summary>Names the paired bearer and Web deletion preview bases without changing the existing routes.</summary>
    private static string AreaDeletionPath(Trip trip, Area area, bool web = false) =>
        $"/api/trips/{trip.Id}/{(web ? "editor" : "conditional")}/areas/{area.Id}";

    /// <summary>Builds the typed adapter-bound identity for real permit issuance.</summary>
    private static TripMetadataIdentity AreaDeletionIdentity(Trip trip, Area area, bool web = false) =>
        new(TripMetadataIdentity.StructureVersion, trip.UserId, web ? "web" : "bearer", "area-delete", trip.Id, "", Guid.Empty, default)
            { Target = new("area", area.Id) };

    /// <summary>Replays the original body bytes without rebuilding them after the target is gone.</summary>
    private static string FreezeAreaDeletion(JsonElement preview) => JsonSerializer.Serialize(new
    {
        receiptContract = TripMetadataIdentity.StructureVersion, confirmationToken = preview.GetProperty("confirmation").GetProperty("token").GetString()
    });

    /// <summary>Records only redacted wire data and verifies successful private review.</summary>
    private async Task<JsonElement> ReadAreaPreviewAsync(HttpClient client, string path, object originals, string label)
    {
        using var response = await client.PostAsJsonAsync(path, originals);
        var body = await RecordAreaWireAsync(label, path, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal(TripMetadataIdentity.StructureVersion, body.GetProperty("contract").GetString());
        return body;
    }

    /// <summary>Emits fixture evidence without exposing credentials, protected approvals or original permit proofs.</summary>
    private async Task<JsonElement> RecordAreaWireAsync(string label, string route, HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var body = response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.Ordinal) == true
            ? JsonSerializer.Deserialize<JsonElement>(raw) : default;
        var sanitized = body.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(body.GetRawText());
        if (sanitized is JsonObject fields)
        {
            if (fields["confirmation"] is JsonObject confirmation) confirmation["token"] = "<redacted>";
            if (fields.ContainsKey("subjectId")) fields["subjectId"] = "<fixture-owner>";
            if (fields.ContainsKey("proof")) fields["proof"] = "<redacted>";
        }
        AreaEvidence("wire", label, new
        {
            route, status = (int)response.StatusCode, cacheControl = response.Headers.CacheControl?.ToString(),
            contentType = response.Content.Headers.ContentType?.ToString(), body = sanitized
        });
        return body;
    }

    /// <summary>Writes machine-readable lines into the routed test result for independent evidence extraction.</summary>
    private void AreaEvidence(string plane, string label, object value) =>
        output.WriteLine("AREA1043 " + JsonSerializer.Serialize(new { plane, label, value }, JsonSerializerOptions.Web));

    /// <summary>Reads the preview's response-only result vector.</summary>
    private static Guid[] PreviewAreaIds(JsonElement preview) =>
        preview.GetProperty("survivingAreaIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();

    /// <summary>Reads Area identities in receipt or persisted order.</summary>
    private static Guid[] AreaIds(JsonElement items) => items.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();

    /// <summary>Keeps all the persisted comparison fields except the position that deletion deliberately normalizes.</summary>
    private static string AreaMaterialWithoutOrder(JsonElement area) =>
        JsonSerializer.Serialize(area.EnumerateObject().Where(field => field.Name != "displayOrder").ToDictionary(field => field.Name, field => field.Value));

    /// <summary>Requires correlated refusal without an applied result or freshness stamp.</summary>
    private static async Task<JsonElement> AssertAreaRefusalAsync(HttpResponseMessage response, JsonElement permit, string code)
    {
        var receipt = await EvidenceAsync(response, permit, "terminalUnapplied", 409);
        Assert.Equal("unapplied", receipt.GetProperty("historicalOutcome").GetString());
        Assert.False(receipt.GetProperty("futureEffects").GetBoolean());
        Assert.Equal(code, receipt.GetProperty("code").GetString());
        Assert.False(receipt.TryGetProperty("result", out _));
        Assert.False(receipt.TryGetProperty("updatedAtUtc", out _));
        return receipt;
    }

    /// <summary>Connects the exact reviewed IDs to the receipt and independently stored survivor positions and stamp.</summary>
    private static void AssertAreaDeletionApplied(JsonElement receipt, Area target, Region region, Guid[] reviewed, JsonElement saved)
    {
        Assert.Equal("applied", receipt.GetProperty("historicalOutcome").GetString());
        Assert.False(receipt.GetProperty("futureEffects").GetBoolean());
        Assert.Equal(saved.GetProperty("updatedAt").GetDateTime(), receipt.GetProperty("updatedAtUtc").GetDateTime());
        Assert.Equal(region.Id, saved.GetProperty("region").GetProperty("id").GetGuid());
        var result = receipt.GetProperty("result");
        Assert.Equal(target.Id, result.GetProperty("id").GetGuid());
        Assert.Equal(region.Id, result.GetProperty("regionId").GetGuid());
        Assert.Equal(TripStructureDigests.Planning(target.Planning), result.GetProperty("planningDigest").GetString());
        var order = result.GetProperty("areaOrder");
        Assert.Equal(region.Id, order.GetProperty("regionId").GetGuid());
        foreach (var items in new[] { order.GetProperty("items"), saved.GetProperty("areas") })
        {
            Assert.Equal(reviewed, AreaIds(items));
            Assert.Equal(Enumerable.Range(1, reviewed.Length), items.EnumerateArray().Select(row => row.GetProperty("displayOrder").GetInt32()));
        }
    }

    /// <summary>Recovers identical applied evidence through both the exact write and the independent GET route.</summary>
    private async Task AssertAreaRecoveryAsync(HttpClient client, string route, JsonElement permit, string body, JsonElement original, string label)
    {
        using var replay = await SendAsync(client, HttpMethod.Post, route, permit, body);
        var lookupPath = route + "/operations/" + permit.GetProperty("operationId").GetString();
        using var lookup = await SendAsync(client, HttpMethod.Get, lookupPath, permit, null);
        await RecordAreaWireAsync(label + " replay", route, replay);
        await RecordAreaWireAsync(label + " lookup", lookupPath, lookup);
        Assert.True(JsonElement.DeepEquals(original, await EvidenceAsync(replay, permit, "applied")));
        Assert.True(JsonElement.DeepEquals(original, await EvidenceAsync(lookup, permit, "applied")));
    }
}
