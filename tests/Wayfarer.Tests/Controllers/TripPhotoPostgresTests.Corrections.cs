using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Services.VisitPhotos;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>A Web review is exact, usable offline, and required again after an unseen photo is added.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WebPhotoLossApprovalCanBeRefreshedAndAppliedOffline(bool deleteRegion)
    {
        await using var scenario = await StartAsync();
        var (region, place) = await scenario.AddPlanningAsync();
        var scope = deleteRegion ? new PlanningPhotoScope("region", region.Id) : new PlanningPhotoScope("place", place.Id);
        var trip = scenario.Trip;
        var web = scenario.OwnerClient;
        var root = $"/api/trips/{trip.Id}/editor/{scope.Kind}s/{scope.Id}";
        var contract = TripMetadataIdentity.StructureVersion;
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        var stale = await PreviewAsync(0);
        Assert.Equal("applied", (await scenario.EditAsync("add", scope: scope, selections: await scenario.SelectionsAsync(scope))).State);
        scenario.Provider.Outage = true;

        var before = await scenario.OwnerAsync(scope);
        await AssertBearerPhotoLossRefusedAsync(scenario, scope);
        using var rejected = await ConfirmAsync(stale);
        var refused = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(rejected, HttpStatusCode.Conflict, "terminalUnapplied");
        Assert.Equal($"{scope.Kind}-deletion-preview-stale", refused.GetProperty("code").GetString());
        var after = await scenario.OwnerAsync(scope);
        Assert.Equal(before.Instance, after.Instance);
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(before.Photos, after.Photos);

        using var approved = await ConfirmAsync(await PreviewAsync(1));
        await TripMetadataReceiptHttp.StructureResultAsync(approved);
        await using var db = fixture.CreateContext();
        Assert.False(deleteRegion ? await db.Regions.AnyAsync(row => row.Id == region.Id) : await db.Places.AnyAsync(row => row.Id == place.Id));
        Assert.Empty((await new TripPhotoStore(db).PlanningGalleryAsync(scope, before.Instance, default)).Photos);
        if (deleteRegion) Assert.True(await db.Places.AnyAsync(row => row.Id == place.Id));

        async Task<string?> PreviewAsync(int count)
        {
            using var response = await web.PostAsJsonAsync(root + $"/deletion-preview?contract={contract}",
                deleteRegion ? (object)new { places = "keep", areas = "keep" } : new { });
            response.EnsureSuccessStatusCode();
            var review = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(count > 0, review.GetRawText().Contains("1 saved photos", StringComparison.Ordinal));
            return review.GetProperty("confirmation").GetProperty("token").GetString();
        }

        Task<HttpResponseMessage> ConfirmAsync(string? confirmationToken) => deleteRegion
            ? TripMetadataReceiptHttp.DispatchRegionDeletionAsync(web, trip.UserId, trip.Id, region.Id,
                new { places = "keep", areas = "keep", confirmationToken })
            : TripMetadataReceiptHttp.DispatchWebStructureAsync(web, trip.UserId, trip.Id, new("place", place.Id),
                "place-delete", HttpMethod.Post, root + "/deletion/receipt", new { confirmationToken });
    }

    /// <summary>Even the current ordinary bearer preview cannot approve actual loss.</summary>
    private static async Task AssertBearerPhotoLossRefusedAsync(TripPhotoScenario scenario, PlanningPhotoScope scope)
    {
        using var client = await scenario.BearerAsync();
        var trip = scenario.Trip.Id;
        var deleteRegion = scope.Kind == "region";
        var route = $"/api/trips/{trip}/{(deleteRegion ? "" : "conditional/")}{scope.Kind}s/{scope.Id}/deletion";
        using var preview = await client.PostAsJsonAsync(route + "-preview",
            deleteRegion ? (object)new { places = "keep", areas = "keep" } : new { });
        preview.EnsureSuccessStatusCode();
        var approval = await preview.Content.ReadFromJsonAsync<JsonElement>();
        var confirmationToken = approval.GetProperty("confirmation").GetProperty("token").GetString();
        using var response = await client.PostAsJsonAsync(route,
            deleteRegion ? (object)new { places = "keep", areas = "keep", confirmationToken } : new { confirmationToken });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var refusal = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("photo_loss_web_review_required", refusal.GetProperty("code").GetString());
        Assert.Equal("Review this action in Wayfarer Web", refusal.GetProperty("detail").GetString());
    }

    /// <summary>The regular Region writer gives a typed refusal and the dedicated cover writer works without Immich.</summary>
    [PostgresFact]
    public async Task RegionFieldsRefuseReplacingImmichCoverWithAnOrdinaryUrl()
    {
        await using var scenario = await StartAsync();
        var (region, _) = await scenario.AddPlanningAsync();
        var scope = new PlanningPhotoScope("region-cover", region.Id);
        const string url = "https://images.example.test/new.jpg";
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: scope, url: "https://images.example.test/old.jpg")).State);
        Assert.Equal("applied", (await scenario.EditAsync("cover-photo", scope: scope,
            selections: await scenario.SelectionsAsync(scope))).State);
        scenario.Provider.Outage = true;
        using var response = await TripMetadataReceiptHttp.DispatchWebStructureAsync(scenario.OwnerClient, region.UserId,
            region.TripId, new("region", region.Id), "region-fields", HttpMethod.Patch,
            $"/api/trips/{region.TripId}/editor/regions/{region.Id}/conditional/receipt",
            new { expected = new { coverImage = (string?)null, name = region.Name }, changes = new { coverImage = new { rawUrl = url }, name = "Not yet saved" } });
        var refusal = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(response, HttpStatusCode.Conflict, "terminalUnapplied");
        Assert.Equal("region-cover-action-required", refusal.GetProperty("code").GetString());
        var immich = await scenario.OwnerAsync(scope);
        Assert.Null(immich.CoverUrl);
        Assert.Single(immich.Photos);
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: scope, url: url)).State);
        var saved = await scenario.OwnerAsync(scope);
        Assert.Equal(url, saved.CoverUrl);
        Assert.Empty(saved.Photos);

        // A fresh editor load, rather than a historical save receipt, supplies the form's persisted fields.
        var editor = await scenario.OwnerClient.GetFromJsonAsync<JsonElement>($"/api/trips/{region.TripId}/editor");
        var reloaded = editor.GetProperty("regionsById").GetProperty(region.Id.ToString());
        Assert.Equal(url, reloaded.GetProperty("originalValues").GetProperty("coverImage").GetProperty("rawUrl").GetString());
        Assert.Equal(region.Name, reloaded.GetProperty("name").GetString());
    }

    /// <summary>Native Create New excludes live URLs in both mappings while retaining supported authored URLs.</summary>
    [PostgresTheory]
    [InlineData("planning")]
    [InlineData("journal")]
    [InlineData("mobile")]
    [InlineData("ordinary")]
    public async Task NativeImportExportsOnlyOrdinaryCoverUrls(string sourceKind)
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var id = scenario.Trip.Id;
        var (region, _) = await scenario.AddPlanningAsync();
        var path = $"/trip-photos/{id:D}/planning";
        const string ordinaryTrip = "https://images.example.test/trip.jpg";
        const string ordinaryRegion = "https://images.example.test/region.jpg";
        var tripUrl = sourceKind switch
        {
            "planning" => $"https://wayfarer.example.test{path}/trip-cover/{id:D}/image/{Guid.NewGuid():D}",
            "mobile" => "https://wayfarer.example.test/api/mobile/photos/v1/preview",
            "journal" => $"https://wayfarer.example.test{VisitPhotoVisitor.Url(id, Guid.NewGuid())}",
            _ => ordinaryTrip
        };
        var regionUrl = sourceKind == "planning"
            ? $"{path.ToUpperInvariant()}/region-cover/{region.Id:D}/owner-image/{Guid.NewGuid():D}" : ordinaryRegion;
        var source = new Trip { Id = id, Name = "Cover transfer", CoverImageUrl = ordinaryTrip, Regions =
            [new Region { Id = region.Id, TripId = id, Name = region.Name, CoverImageUrl = ordinaryRegion }] };
        // Model a native file produced elsewhere. The local exporter must not sanitize the import test input.
        var file = TripWayfarerKmlExporter.BuildKml(source).Replace(ordinaryTrip, tripUrl, StringComparison.Ordinal)
            .Replace(ordinaryRegion, regionUrl, StringComparison.Ordinal);
        Assert.Contains(tripUrl, file, StringComparison.Ordinal);
        Assert.Contains(regionUrl, file, StringComparison.Ordinal);
        using var incoming = StreamOf(file);
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        var result = await importer.ImportWayfarerKmlAsync(incoming, scenario.Trip.UserId, TripImportMode.CreateNew);
        fixture.RegisterTrip(result.TripId);
        var stored = await NativeTripGraph.Query(db).SingleAsync(trip => trip.Id == result.TripId);
        Assert.Equal((sourceKind == "ordinary" ? tripUrl : null, sourceKind == "planning" ? null : regionUrl),
            (stored.CoverImageUrl, Assert.Single(stored.Regions).CoverImageUrl));
        var exported = await NativeFileAsync(db, result.TripId);
        Assert.Equal(sourceKind == "ordinary", exported.Contains(tripUrl, StringComparison.Ordinal));
        Assert.Equal(sourceKind != "planning", exported.Contains(regionUrl, StringComparison.Ordinal));
    }

    /// <summary>Previously stored journal links stay owner-editable but cannot appear in public or portable covers.</summary>
    [PostgresFact]
    public async Task StoredJournalCoverLinksAreNotExportedOrProxied()
    {
        await using var scenario = await StartAsync(new TimelineFixtureClock(PhotoTime.AddHours(2)));
        await using var db = fixture.CreateContext();
        var (region, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        await DelayAsync(db, scenario.Trip.UserId, "now");
        AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        await AddJournalAsync(scenario, visit.Id, (await CatalogJournalAsync(scenario)).Single());
        await ChangeSwitchesAsync(scenario, false, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "share"), true);
        var direct = await JournalUrlAsync(db, scenario, visit.Id);
        await AssertJournalAsync(scenario, direct, true);
        var url = $"https://wayfarer.example.test{direct}";

        var tripId = scenario.Trip.Id;
        var scope = new PlanningPhotoScope("trip-cover", tripId);
        var cover = await scenario.OwnerAsync(scope);
        using var rejected = await scenario.OwnerClient.PostAsJsonAsync($"{scenario.Path(scope)}/prepare",
            new PhotoEdit(Guid.NewGuid(), cover.Instance, cover.Revision, "cover-url", null, null, null, null,
                cover.CoverUrl, url, cover.CoverVersion));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var stored = await db.Trips.SingleAsync(item => item.Id == tripId);
        stored.CoverImageUrl = url;
        (stored.CenterLat, stored.CenterLon, stored.Zoom) = (35.30, 25.16, 12);
        var regionUrl = direct.ToUpperInvariant();
        (await db.Regions.SingleAsync(item => item.Id == region.Id)).CoverImageUrl = regionUrl;
        await db.SaveChangesAsync();
        var exported = await NativeFileAsync(db, tripId);
        Assert.DoesNotContain("CoverImageUrl", exported, StringComparison.Ordinal);
        Assert.False(ImageProxyHelper.IsUrlAllowed(url));
        using var proxy = await scenario.Visitor.GetAsync($"/Public/ProxyImage?url={Uri.EscapeDataString(url)}");
        Assert.Equal(HttpStatusCode.BadRequest, proxy.StatusCode);
        await AssertJournalAsync(scenario, direct, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "unshare"));
        await AssertJournalAsync(scenario, direct, false);

        await AssertPublicAuthoredCoversAsync(scenario, region.Id, null);
        var regionScope = new PlanningPhotoScope("region-cover", region.Id);
        Assert.Equal(url, (await scenario.OwnerAsync(scope)).CoverUrl);
        Assert.Equal(regionUrl, (await scenario.OwnerAsync(regionScope)).CoverUrl);
        Assert.Equal(url, await db.Trips.Where(item => item.Id == tripId).Select(item => item.CoverImageUrl).SingleAsync());
        Assert.Equal(regionUrl, await db.Regions.Where(item => item.Id == region.Id).Select(item => item.CoverImageUrl).SingleAsync());

        const string ordinaryUrl = "https://images.example.test/Cover%20Photo.jpg?v=2&size=full";
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: scope, url: ordinaryUrl)).State);
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: regionScope, url: ordinaryUrl)).State);
        await AssertPublicAuthoredCoversAsync(scenario, region.Id, ordinaryUrl);
        Assert.Equal("applied", (await scenario.EditAsync("clear-cover", scope: regionScope)).State);
        Assert.Null((await scenario.OwnerAsync(regionScope)).CoverUrl);
    }

    /// <summary>Checks the routed visitor payloads and distinguishes the ordinary cover and map endpoints.</summary>
    private static async Task AssertPublicAuthoredCoversAsync(TripPhotoScenario scenario, Guid regionId, string? url)
    {
        var trip = scenario.Trip;
        var detail = Assert.IsType<ApiTripDto>(await scenario.Visitor.GetFromJsonAsync<ApiTripDto>($"/api/trips/{trip.Id:D}"));
        var catalogue = Assert.IsType<CataloguePage>(await scenario.Visitor.GetFromJsonAsync<CataloguePage>(
            $"/api/trips/public?q={Uri.EscapeDataString(trip.Name)}"));
        var summary = Assert.Single(catalogue.Items, item => item.Id == trip.Id);
        Assert.Equal((url, url, url), (detail.CoverImageUrl,
            Assert.Single(detail.Regions!, item => item.Id == regionId).CoverImageUrl, summary.CoverImageUrl));
        Assert.Equal((35.30, 25.16, 12), (detail.CenterLat, detail.CenterLon, detail.Zoom));
        Assert.Equal((35.30, 25.16, 12), (summary.CenterLat, summary.CenterLon, summary.Zoom));

        var images = await scenario.Visitor.GetFromJsonAsync<JsonElement>($"/api/trips/public/{trip.Id:D}/images");
        var cover = images.GetProperty("coverImageUrl").GetString();
        Assert.Equal(url == null ? null : $"/Public/Trips/{trip.Id:D}/CoverImage", cover == null ? null : new Uri(cover).AbsolutePath);
        Assert.Equal($"/Public/Trips/{trip.Id:D}/MapSnapshot", new Uri(images.GetProperty("mapSnapshotUrl").GetString()!).AbsolutePath);
    }
}
