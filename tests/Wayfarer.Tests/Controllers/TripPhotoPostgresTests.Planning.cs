using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wayfarer.Models;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>The same underlying image has independent consent and live URLs across Place and Region cover.</summary>
    [PostgresFact]
    public async Task RegionCoverAndUngeotaggedPlaceGalleryRevokeIndependently()
    {
        await using var scenario = await StartAsync();
        var (region, place) = await scenario.AddPlanningAsync();
        var photo = scenario.Provider.Add();
        var cover = new PlanningPhotoScope("region-cover", region.Id);
        var gallery = new PlanningPhotoScope("place", place.Id);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);

        var coverId = Assert.Single((await scenario.EditAsync("cover-photo", scope: cover,
            selections: await scenario.SelectionsAsync(cover))).Changed);
        var galleryId = Assert.Single((await scenario.EditAsync("add", scope: gallery,
            selections: await scenario.SelectionsAsync(gallery))).Changed);
        Assert.Empty(await scenario.PublicPlanningAsync(cover));
        Assert.Empty(await scenario.PublicPlanningAsync(gallery));

        await scenario.EditAsync("share", coverId, true, scope: cover);
        await scenario.EditAsync("share", galleryId, true, scope: gallery);
        var coverUrl = Assert.Single(await scenario.PublicPlanningAsync(cover)).Url;
        var galleryUrl = Assert.Single(await scenario.PublicPlanningAsync(gallery)).Url;
        await scenario.AssertImageAsync(coverUrl, HttpStatusCode.OK, false);
        await scenario.AssertImageAsync(galleryUrl, HttpStatusCode.OK, false);
        await scenario.EditAsync("share", coverId, false, scope: cover);
        await scenario.AssertImageAsync(coverUrl, HttpStatusCode.NotFound);
        await scenario.AssertImageAsync(galleryUrl, HttpStatusCode.OK);

        await scenario.EditAsync("share", coverId, true, scope: cover);
        scenario.Provider.Assets[photo] = scenario.Provider.Assets[photo] with { Path = "/library/photos/private/old.jpg" };
        Assert.Empty(await scenario.PublicPlanningAsync(cover));
        Assert.Empty(await scenario.PublicPlanningAsync(gallery));
        await scenario.AssertImageAsync(coverUrl, HttpStatusCode.NotFound);
        await scenario.AssertImageAsync(galleryUrl, HttpStatusCode.NotFound);
    }

    /// <summary>Recovery truth is historical even after another cover save and an unavailable provider.</summary>
    [PostgresFact]
    public async Task CoverLostReplySeparatesHistoricalResultFromCurrentUrl()
    {
        await using var scenario = await StartAsync();
        scenario.Provider.Add();
        var scope = new PlanningPhotoScope("trip-cover", scenario.Trip.Id);
        const string firstUrl = "https://images.example.test/old.jpg";
        const string newUrl = "https://images.example.test/new.jpg";
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: scope, url: firstUrl)).State);
        await scenario.ConnectAsync("original-key");
        var staleDraft = await scenario.PrepareAsync("cover-url", scope: scope, url: "https://images.example.test/draft.jpg");
        var attempt = await scenario.PrepareAsync("cover-photo", selections: await scenario.SelectionsAsync(scope), scope: scope);
        using (var unobserved = await scenario.LookupAsync(attempt, scope)) Assert.Equal(HttpStatusCode.NoContent, unobserved.StatusCode);
        using (var dropped = await scenario.SendAsync(attempt, scope)) Assert.Equal(HttpStatusCode.OK, dropped.StatusCode);
        scenario.Provider.Outage = true;
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: scope, url: newUrl)).State);
        using var historical = await scenario.LookupAsync(attempt, scope);
        var saved = Assert.IsType<PhotoOutcome>(await historical.Content.ReadFromJsonAsync<PhotoOutcome>());
        var current = await scenario.OwnerAsync(scope);
        Assert.Equal("applied", saved.State);
        Assert.NotEqual(saved.SavedRevision, current.Revision);
        Assert.Equal(newUrl, current.CoverUrl);
        Assert.Empty(current.Photos);
        using var rejected = await scenario.SendAsync(staleDraft, scope);
        var refusal = Assert.IsType<PhotoOutcome>(await rejected.Content.ReadFromJsonAsync<PhotoOutcome>());
        Assert.Equal(("refused", "gallery-changed"), (refusal.State, refusal.Reason));
        var after = await scenario.OwnerAsync(scope);
        Assert.Equal((current.Revision, newUrl), (after.Revision, after.CoverUrl));
    }

    /// <summary>Warm Trip-cover delivery and all cover-bearing public API surfaces use the same live admission.</summary>
    [PostgresFact]
    public async Task WithdrawnTripCoverLeavesOrdinaryApiProjectionReadable()
    {
        await using var scenario = await StartAsync();
        var asset = scenario.Provider.Add();
        var scope = new PlanningPhotoScope("trip-cover", scenario.Trip.Id);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var selected = await scenario.SelectionsAsync(scope);
        var id = Assert.Single((await scenario.EditAsync("cover-photo", scope: scope, selections: selected)).Changed);
        await scenario.EditAsync("share", id, true, scope: scope);
        var url = Assert.Single(await scenario.PublicPlanningAsync(scope)).Url;
        await scenario.AssertImageAsync(url, HttpStatusCode.OK, false);
        await AssertPublicCoverAsync(scenario, url);

        scenario.Provider.Assets[asset] = scenario.Provider.Assets[asset] with { Path = "/library/photos/private/moved.jpg" };
        await scenario.AssertImageAsync(url, HttpStatusCode.NotFound);
        await AssertPublicCoverAsync(scenario, null);
    }

    /// <summary>Ordinary image fields never take custody of a live provider reference.</summary>
    private static async Task AssertPublicCoverAsync(TripPhotoScenario scenario, string? live)
    {
        var route = $"/api/trips/{scenario.Trip.Id:D}";
        var detail = await scenario.Visitor.GetFromJsonAsync<Wayfarer.Models.Dtos.ApiTripDto>(route);
        Assert.Equal(scenario.Trip.Name, detail?.Name);
        Assert.Null(detail?.CoverImageUrl);
        Assert.Equal(live, detail?.LiveCoverPreviewUrl);

        var images = await scenario.Visitor.GetFromJsonAsync<System.Text.Json.JsonElement>(
            $"/api/trips/public/{scenario.Trip.Id:D}/images");
        var displayUrl = images.GetProperty("coverImageUrl").GetString();
        Assert.Equal(live, displayUrl == null ? null : new Uri(displayUrl).AbsolutePath);

        var summary = await scenario.Visitor.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/trips/public?pageSize=50");
        var item = Assert.Single(summary.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == scenario.Trip.Id);
        Assert.Null(item.GetProperty("coverImageUrl").GetString());
        Assert.Equal(live, item.GetProperty("liveCoverPreviewUrl").GetString());
    }

    /// <summary>Nearby is library-wide, limited to three pages, and cannot disclose an outstanding stale pin result.</summary>
    [PostgresFact]
    public async Task NearbyContinuationAndOutstandingBatchAreScopedToTheSavedPin()
    {
        await using var scenario = await StartAsync();
        var (_, place) = await scenario.AddPlanningAsync();
        var asset = scenario.Provider.Add();
        scenario.Provider.Assets[asset] = scenario.Provider.Assets[asset] with { Latitude = 35.301 };
        scenario.Provider.Add();
        scenario.Provider.NearbyPageCount = 5;
        await scenario.ConnectAsync("original-key");
        var scope = new PlanningPhotoScope("place", place.Id);

        var first = await scenario.NearbyAsync(scope);
        Assert.Equal("more", first.State);
        Assert.Single(first.Items);
        Assert.Equal([1, 2, 3], scenario.Provider.NearbyPages.ToArray());
        var next = await scenario.NearbyAsync(scope, Assert.IsType<string>(first.Continuation));
        Assert.Empty(next.Items);
        Assert.Equal("finished", next.State);
        Assert.Equal([1, 2, 3, 4, 5], scenario.Provider.NearbyPages.ToArray());

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.PauseNearby = async _ => { entered.TrySetResult(); await release.Task; };
        var pending = scenario.NearbyAsync(scope, first.Continuation);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("busy", (await scenario.NearbyAsync(scope)).State);
            await scenario.MovePinAsync(place.Id, 35.40);
        }
        finally { release.TrySetResult(); }
        Assert.Equal("stale", (await pending).State);
        Assert.Equal("stale", (await scenario.NearbyAsync(scope, first.Continuation)).State);
        Assert.Empty((await scenario.NearbyAsync(scope)).Items);
    }

    /// <summary>The final import compares reviewed absence, and a pending photo cannot attach under a reused UUID.</summary>
    [PostgresFact]
    public async Task NativeUpsertAndPhotoSaveCannotBothUseTheOldIncarnation()
    {
        await using var scenario = await StartAsync();
        var (_, place) = await scenario.AddPlanningAsync();
        await using var db = fixture.CreateContext();
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        var file = await NativeFileAsync(db, scenario.Trip.Id);
        var owner = scenario.Trip.UserId;
        var scope = new PlanningPhotoScope("place", place.Id);
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        var firstReview = await importer.ReviewNativeAsync(StreamOf(file), owner);
        var selections = await scenario.SelectionsAsync(scope);
        var added = await scenario.EditAsync("add", scope: scope, selections: selections);
        Assert.Equal("applied", added.State);
        var stale = await Assert.ThrowsAsync<NativeImportReviewException>(() =>
            importer.ImportReviewedNativeAsync(StreamOf(file), owner, new(firstReview.Token, [])));
        Assert.Equal("import_review_stale", stale.Code);

        var fresh = await importer.ReviewNativeAsync(StreamOf(file), owner);
        var loss = Assert.Single(fresh.Planning, row => row.Field == "photo loss");
        Assert.Equal("1 saved photos", loss.CurrentText);
        var bearer = await Assert.ThrowsAsync<NativeImportReviewException>(() =>
            importer.ImportNativeForBearerAsync(StreamOf(file), owner, TripImportMode.Upsert, null,
                _ => Task.FromResult(true), CancellationToken.None));
        Assert.Equal("photo_loss_web_review_required", bearer.Code);
        await Assert.ThrowsAsync<NativeImportReviewException>(() =>
            importer.ImportReviewedNativeAsync(StreamOf(file), owner, new(fresh.Token, [])));

        var original = await scenario.OwnerAsync(scope);
        var extra = scenario.Provider.Add();
        var available = await scenario.SelectionsAsync(scope);
        var pending = await scenario.PrepareAsync("add", scope: scope,
            selections: [available[Array.IndexOf(scenario.LastSelectionIds, extra)]]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.PausePreview = async () => { entered.TrySetResult(); await release.Task; };
        var saving = scenario.SendAsync(pending, scope);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await importer.ImportReviewedNativeAsync(StreamOf(file), owner, new(fresh.Token, [Assert.Single(loss.Choices).Token]));
        }
        finally { release.TrySetResult(); }
        using var delayed = await saving;
        Assert.Equal("refused", (await delayed.Content.ReadFromJsonAsync<PhotoOutcome>())?.State);
        var replacement = await scenario.OwnerAsync(scope);
        Assert.NotEqual(original.Instance, replacement.Instance);
        Assert.Empty(replacement.Photos);

        // Even a new preview handle for this same UUID may only populate the replacement editor.
        var pickerUrl = $"/trip-photos/{scenario.Trip.Id:D}/{scope.Route}picker";
        var page = await scenario.OwnerClient.GetFromJsonAsync<PickerPage>(pickerUrl + "?page=1");
        var handle = Uri.EscapeDataString(Assert.IsType<PickerPage>(page).Items[0].Handle);
        var imageUrl = $"{pickerUrl}-image?handle={handle}&instance=";
        using var oldPreview = await scenario.OwnerClient.GetAsync(imageUrl + original.Instance);
        Assert.Equal(HttpStatusCode.Conflict, oldPreview.StatusCode);
        Assert.False(oldPreview.Headers.Contains("X-Wayfarer-Photo-Selection"));
        using var newPreview = await scenario.OwnerClient.GetAsync(imageUrl + replacement.Instance);
        Assert.Equal(HttpStatusCode.OK, newPreview.StatusCode);
        Assert.True(newPreview.Headers.Contains("X-Wayfarer-Photo-Selection"));

        var noLoss = await importer.ReviewNativeForBearerAsync(StreamOf(file), owner, _ => Task.FromResult(true), CancellationToken.None);
        await importer.ImportNativeForBearerAsync(StreamOf(file), owner, TripImportMode.Upsert, new(noLoss.Token, []),
            _ => Task.FromResult(true), CancellationToken.None);
    }

    /// <summary>Native omission clears an ordinary URL but preserves an Immich cover on the surviving root.</summary>
    [PostgresFact]
    public async Task NativeOmissionRetainsOnlyTheSameLifetimeImmichCover()
    {
        await using var scenario = await StartAsync();
        var (region, _) = await scenario.AddPlanningAsync();
        await using var db = fixture.CreateContext();
        var importer = new TripImportService(db, NullLogger<TripImportService>.Instance);
        var file = await NativeFileAsync(db, scenario.Trip.Id);
        var owner = scenario.Trip.UserId;
        var root = new PlanningPhotoScope("trip-cover", scenario.Trip.Id);
        var regionCover = new PlanningPhotoScope("region-cover", region.Id);

        await scenario.EditAsync("cover-url", scope: root, url: "https://images.example.test/old.jpg");
        var urlReview = await importer.ReviewNativeAsync(StreamOf(file), owner);
        await importer.ImportReviewedNativeAsync(StreamOf(file), owner, new(urlReview.Token, []));
        Assert.Null((await scenario.OwnerAsync(root)).CoverUrl);

        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var rootId = Assert.Single((await scenario.EditAsync("cover-photo", scope: root, selections: await scenario.SelectionsAsync(root))).Changed);
        var regionId = Assert.Single((await scenario.EditAsync("cover-photo", scope: regionCover, selections: await scenario.SelectionsAsync(regionCover))).Changed);
        await scenario.EditAsync("share", rootId, true, scope: root);
        await scenario.EditAsync("share", regionId, true, scope: regionCover);
        var original = await ReadPhotoEditorAsync(scenario);
        Assert.Equal((await scenario.OwnerAsync(root)).Instance, original.Metadata.PhotoInstanceId);
        Assert.Equal((await scenario.OwnerAsync(regionCover)).Instance, original.RegionsById[region.Id].PhotoInstanceId);
        var retiredUrl = Assert.Single(await scenario.PublicPlanningAsync(regionCover)).Url;
        var review = await importer.ReviewNativeAsync(StreamOf(file), owner);
        var loss = Assert.Single(review.Planning, row => row.Field == "photo loss");
        Assert.Equal("region-cover", loss.Kind);
        await importer.ImportReviewedNativeAsync(StreamOf(file), owner, new(review.Token, [Assert.Single(loss.Choices).Token]));
        var reopened = await ReadPhotoEditorAsync(scenario);
        var replacement = await scenario.OwnerAsync(regionCover);
        Assert.Equal(original.Metadata.PhotoInstanceId, reopened.Metadata.PhotoInstanceId);
        Assert.NotEqual(original.RegionsById[region.Id].PhotoInstanceId, reopened.RegionsById[region.Id].PhotoInstanceId);
        Assert.Equal(replacement.Instance, reopened.RegionsById[region.Id].PhotoInstanceId);
        Assert.True(Assert.Single((await scenario.OwnerAsync(root)).Photos).Shared);
        Assert.Empty(replacement.Photos);
        await scenario.AssertImageAsync(retiredUrl, HttpStatusCode.NotFound);
    }

    /// <summary>Reads the same owned snapshot that supplies the saved target identity to the Vue editor.</summary>
    private static async Task<EditorTripStateDto> ReadPhotoEditorAsync(TripPhotoScenario scenario) =>
        (await scenario.OwnerClient.GetFromJsonAsync<EditorTripStateDto>($"/api/trips/{scenario.Trip.Id:D}/editor"))!;

    /// <summary>Uses the actual native export wire shape with the current real fixture identities.</summary>
    private static async Task<string> NativeFileAsync(ApplicationDbContext db, Guid id) =>
        TripWayfarerKmlExporter.BuildKml(await NativeTripGraph.Query(db).SingleAsync(t => t.Id == id));

    /// <summary>Every review and apply reads exact same file bytes from a fresh stream.</summary>
    private static MemoryStream StreamOf(string file) => new(Encoding.UTF8.GetBytes(file));
}
