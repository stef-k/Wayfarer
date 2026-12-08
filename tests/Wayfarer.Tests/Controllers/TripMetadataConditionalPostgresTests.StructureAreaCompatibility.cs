using System.Net.Http.Json;
using System.Text.Json;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;
using static Wayfarer.Tests.Controllers.TripMetadataReceiptHttp;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Web keeps its exact saved-photo review shape and protects the same surviving order as bearer.</summary>
    [PostgresFact]
    public async Task AreaDeletionApproval_AD04_WebPhotoReviewBindsOrderAndRetiresOnlyReviewedReferences()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (region, area, siblings) = await SeedAreaDeletionAsync(db, trip);
        var (alpha, bravo) = (siblings[0], siblings[1]);
        await using var deletedPhoto = await SeedAreaPhotoAsync(db, area);
        await using var keptPhoto = await SeedAreaPhotoAsync(db, alpha);
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, trip.UserId);
        var path = AreaDeletionPath(trip, area, web: true);
        var route = path + "/receipt";
        var originals = await ReadWebAreaDeletionOriginalsAsync(web, trip, region, area);
        var old = await ReadAreaPreviewAsync(web, path + "/deletion-preview", originals, "AD-04 Web old preview");
        var oldBody = FreezeAreaDeletion(old);
        var identity = AreaDeletionIdentity(trip, area, web: true);
        var oldPermit = await IssueTypedAsync(web, identity, route, oldBody);

        await RenameAreaAsync(alpha.Id, "Zulu");
        var postRename = await ReadAreaDeletionStateAsync(trip, region);
        using var stale = await SendAsync(web, HttpMethod.Delete, route, oldPermit, oldBody);
        await RecordAreaWireAsync("AD-04 Web stale confirmation", route, stale);
        await AssertAreaRefusalAsync(stale, oldPermit, "area-deletion-preview-stale");
        var afterStale = await ReadAreaDeletionStateAsync(trip, region);
        Assert.Equal(postRename.GetRawText(), afterStale.GetRawText());

        var freshOriginals = await ReadWebAreaDeletionOriginalsAsync(web, trip, region, area, recordClientGraph: true);
        var fresh = await ReadAreaPreviewAsync(web, path + "/deletion-preview", freshOriginals, "AD-04 Web fresh preview");
        Assert.Equal(new[] { "areaId", "confirmation", "contract", "hasPlanning", "name", "photoLoss", "regionId", "tripId" },
            fresh.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Target: 1 saved photos", Assert.Single(fresh.GetProperty("photoLoss").EnumerateArray()).GetString());
        var body = FreezeAreaDeletion(fresh);
        var permit = await IssueTypedAsync(web, identity, route, body);
        await RenameAreaAsync(alpha.Id, "Zulu again"); // Name changes, but the reviewed B,A order still holds.
        using var write = await SendAsync(web, HttpMethod.Delete, route, permit, body);
        await RecordAreaWireAsync("AD-04 Web fresh confirmation", route, write);
        var applied = await EvidenceAsync(write, permit, "applied");
        var saved = await ReadAreaDeletionStateAsync(trip, region);
        AssertAreaDeletionApplied(applied, area, region, [bravo.Id, alpha.Id], saved);
        var remainingUse = Assert.Single(saved.GetProperty("photoUses").EnumerateArray());
        Assert.True(JsonElement.DeepEquals(remainingUse, postRename.GetProperty("photoUses").EnumerateArray()
            .Single(row => row.GetProperty("target_id").GetGuid() == alpha.Id)));
        var retired = await new TripPhotoStore(db).PlanningGalleryAsync(new("area", area.Id), deletedPhoto.Instance, default);
        Assert.Empty(retired.Photos);
        AreaEvidence("persistence", "AD-04 Web retained and retired photo references", new { postRename, afterStale, saved, retired });
    }

    /// <summary>The last Area has an explicit empty reviewed vector and removal preserves its Region.</summary>
    [PostgresFact]
    public async Task AreaDeletionApproval_AD04_LastAreaBindsEmptySurvivors()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (region, area, _) = await SeedAreaDeletionAsync(db, trip, tied: false);
        await using var app = await StartAsync(db);
        using var bearer = Bearer(app, trip.UserId);
        var path = AreaDeletionPath(trip, area);
        var originals = await ReadAreaDeletionOriginalsAsync(bearer, trip, region, area);
        var preview = await ReadAreaPreviewAsync(bearer, path + "/deletion-preview", originals, "AD-04 last Area preview");
        Assert.Empty(PreviewAreaIds(preview));
        var body = FreezeAreaDeletion(preview);
        var route = path + "/deletion/receipt";
        var permit = await IssueTypedAsync(bearer, AreaDeletionIdentity(trip, area), route, body);
        using var write = await SendAsync(bearer, HttpMethod.Post, route, permit, body);
        await RecordAreaWireAsync("AD-04 last Area confirmation", route, write);
        var applied = await EvidenceAsync(write, permit, "applied");
        var saved = await ReadAreaDeletionStateAsync(trip, region);
        AssertAreaDeletionApplied(applied, area, region, [], saved);
        AreaEvidence("persistence", "AD-04 last Area preserves Region", saved);
    }

    /// <summary>Uses the unchanged Web editor graph's exact comparison fields, not the bearer projection.</summary>
    private async Task<object> ReadWebAreaDeletionOriginalsAsync(HttpClient web, Trip trip, Region region, Area area,
        bool recordClientGraph = false)
    {
        var graph = await web.GetFromJsonAsync<JsonElement>($"/api/trips/{trip.Id}/editor");
        var rows = graph.GetProperty("areasById");
        var orders = graph.GetProperty("areaOrderByRegionId");
        var siblings = orders.GetProperty(region.Id.ToString()).EnumerateArray().Select(id =>
            new { id, displayOrder = rows.GetProperty(id.GetGuid().ToString()).GetProperty("originalValues").GetProperty("displayOrder") });
        var target = rows.GetProperty(area.Id.ToString());
        var values = target.GetProperty("originalValues");
        var comparison = new
        {
            area.Id, area.RegionId, displayOrder = values.GetProperty("displayOrder"), name = values.GetProperty("name"),
            notes = values.GetProperty("notesHtml"), fillHex = values.GetProperty("fillHex"),
            geometry = values.GetProperty("geometry"), planning = target.GetProperty("planning")
        };
        var originals = new { expected = new { area = comparison, areas = siblings.ToArray() } };
        if (recordClientGraph)
            AreaEvidence("client", "AD-04 Web owner comparisons", new
            {
                tripId = trip.Id, areaId = area.Id, areasById = rows, areaOrderByRegionId = orders,
                regionsById = graph.GetProperty("regionsById"), originals
            });
        return originals;
    }
}
