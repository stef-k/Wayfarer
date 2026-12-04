using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task NativeImportExportsOnlyOrdinaryCoverUrls(bool live)
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var id = scenario.Trip.Id;
        var (region, _) = await scenario.AddPlanningAsync();
        var path = $"/trip-photos/{id:D}/planning";
        var tripUrl = live ? $"https://wayfarer.example.test{path}/trip-cover/{id:D}/image/{Guid.NewGuid():D}"
            : "https://images.example.test/trip.jpg";
        var regionUrl = live ? $"{path.ToUpperInvariant()}/region-cover/{region.Id:D}/owner-image/{Guid.NewGuid():D}"
            : "https://images.example.test/region.jpg";
        var source = new Trip { Id = id, Name = "Cover transfer", CoverImageUrl = tripUrl, Regions =
            [new Region { Id = region.Id, TripId = id, Name = region.Name, CoverImageUrl = regionUrl }] };
        using var incoming = StreamOf(TripWayfarerKmlExporter.BuildKml(source));
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        var result = await importer.ImportWayfarerKmlAsync(incoming, scenario.Trip.UserId, TripImportMode.CreateNew);
        fixture.RegisterTrip(result.TripId);
        var stored = await NativeTripGraph.Query(db).SingleAsync(trip => trip.Id == result.TripId);
        Assert.Equal((live ? null : tripUrl, live ? null : regionUrl), (stored.CoverImageUrl, Assert.Single(stored.Regions).CoverImageUrl));
        var exported = await NativeFileAsync(db, result.TripId);
        Assert.Equal(!live, exported.Contains(tripUrl, StringComparison.Ordinal));
        Assert.Equal(!live, exported.Contains(regionUrl, StringComparison.Ordinal));
    }
}
