using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services.VisitPhotos;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    private const string JournalOwner = "/visit-photos/owner";

    /// <summary>A bounded listing keeps completed previews, but only after rechecking live publication and privacy.</summary>
    [PostgresTheory]
    [InlineData(null)]
    [InlineData("sharing")]
    [InlineData("delay")]
    [InlineData("folder")]
    public async Task JournalListingKeepsOnlyCompletedAndStillEligiblePhotos(string? withdrawal)
    {
        await using var scenario = await StartAsync(new TimelineFixtureClock(PhotoTime.AddHours(1)));
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        await DelayAsync(db, scenario.Trip.UserId, withdrawal == "delay" ? "1d" : "now");
        for (var index = 0; index < 5; index++) AddIndexed(scenario.Provider, PhotoTime.AddSeconds(index));
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        foreach (var item in await CatalogJournalAsync(scenario)) await AddJournalAsync(scenario, visit.Id, item);
        await ChangeSwitchesAsync(scenario, false, true, await JournalReviewsAsync(scenario, visit.Id, "share"));
        if (withdrawal == "delay")
            foreach (var approval in await JournalReviewsAsync(scenario, visit.Id, "delay-on"))
                await ApplyJournalAsync(scenario, approval);
        var baseline = await JournalListingAsync(scenario.Visitor, scenario);
        Assert.Equal(5, baseline.Length);
        await scenario.AssertImageAsync(baseline[0], HttpStatusCode.OK, conditional: false);

        var reads = 0;
        var firstAsset = Guid.Empty;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.BeforePreview = (id, _) =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 1)
            {
                firstAsset = id;
                return Task.CompletedTask;
            }
            // Withdraw late enough to exercise observations made before a later provider wait.
            if (read == (withdrawal is "delay" or "folder" ? 5 : 2)) waiting.TrySetResult();
            // In the slow-tail control, one source remains fast enough to re-prove its digest.
            if (withdrawal == null && id == firstAsset) return Task.CompletedTask;
            return Task.Delay(TimeSpan.FromSeconds(5.35)); // Exceeds the listing budget in aggregate, not the per-request budget.
        };
        var clock = Stopwatch.StartNew();
        var listing = JournalListingAsync(scenario.Visitor, scenario);
        string[] retained;
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(19));
            if (withdrawal == "sharing") await ChangeSwitchesAsync(scenario, false, false);
            if (withdrawal == "delay") await DelayAsync(db, scenario.Trip.UserId, "1w");
            if (withdrawal == "folder")
                foreach (var asset in scenario.Provider.Assets.Keys)
                    scenario.Provider.Assets[asset] = scenario.Provider.Assets[asset] with { Path = "/library/photos/private/withheld.jpg" };
            retained = await listing;
        }
        finally { scenario.Provider.BeforePreview = null; }
        Assert.True(reads >= 4);
        Assert.DoesNotContain(baseline[^1], retained);
        if (withdrawal == null)
            Assert.Contains(baseline[0], retained);
        else
            Assert.Empty(retained);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(21), $"Listing took {clock.Elapsed}.");
        await scenario.AssertImageAsync(baseline[0], withdrawal == null ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        if (withdrawal == null) await AssertJournalCallerCancellationAsync(scenario);
    }

    /// <summary>A caller abort is distinct from a server-side provider timeout.</summary>
    private static async Task AssertJournalCallerCancellationAsync(TripPhotoScenario scenario)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.PausePreview = () => { entered.TrySetResult(); return release.Task; };
        using var caller = new CancellationTokenSource();
        var request = scenario.Visitor.GetAsync($"/visit-photos/visitor/{scenario.Trip.Id}", caller.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var response = await request; });
        }
        finally { release.TrySetResult(); scenario.Provider.PausePreview = null; }
    }

    /// <summary>Both exceptions are necessary and independent. Both committed ABA changes deny after provider wait.</summary>
    [PostgresFact]
    public async Task JournalExceptionsRecheckWarmedUrlAcrossDelayAndPolygonRestoration()
    {
        var clock = new TimelineFixtureClock(PhotoTime.AddHours(1));
        await using var scenario = await StartAsync(clock);
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        var owner = scenario.Trip.UserId;
        await DelayAsync(db, owner, "1d");
        var hidden = new HiddenArea { UserId = owner, Name = "Photo point", Area = HidePhotoPoint() };
        db.Add(hidden);
        await db.SaveChangesAsync();
        AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        await AddJournalAsync(scenario, visit.Id, (await CatalogJournalAsync(scenario)).Single());
        await ChangeSwitchesAsync(scenario, false, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "share"), true);
        var url = await JournalUrlAsync(db, scenario, visit.Id);

        await AssertJournalAsync(scenario, url, false);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "delay-on"));
        await AssertJournalAsync(scenario, url, false);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "area-on"));
        await AssertJournalAsync(scenario, url, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "delay-off"));
        await AssertJournalAsync(scenario, url, false);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "delay-on"));

        await HoldJournalPreviewAsync(scenario, async () =>
        {
            await DelayAsync(db, owner, "1w");
            await DelayAsync(db, owner, "1d");
        }, () => scenario.AssertImageAsync(url, HttpStatusCode.NotFound));
        await AssertJournalAsync(scenario, url, false);
        var unchangedArea = Assert.Single(await new VisitPhotoStore(db).AtAsync(owner, visit.Id, CancellationToken.None));
        Assert.Equal(unchangedArea.AreaRules, unchangedArea.AreaApproval);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "delay-on"));
        await AssertJournalAsync(scenario, url, true);

        await HoldJournalPreviewAsync(scenario, async () =>
        {
            var original = hidden.Area;
            hidden.Area = new Polygon(new LinearRing([
                new(25.158, 35.30025), new(25.162, 35.30025), new(25.162, 35.30055), new(25.158, 35.30055), new(25.158, 35.30025)
            ])) { SRID = 4326 };
            await db.SaveChangesAsync();
            hidden.Area = original;
            await db.SaveChangesAsync();
        }, async () => Assert.Empty(await JournalListingAsync(scenario.Visitor, scenario)));
        await AssertJournalAsync(scenario, url, false);
        var unchangedDelay = Assert.Single(await new VisitPhotoStore(db).AtAsync(owner, visit.Id, CancellationToken.None));
        Assert.Equal((await new VisitPhotoStore(db).DelayAsync(owner, CancellationToken.None))?.Revision, unchangedDelay.DelayApproval);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "area-on"));
        await AssertJournalAsync(scenario, url, true);

        clock.Now = PhotoTime.AddDays(1);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "delay-off"));
        await AssertJournalAsync(scenario, url, true);
        using var visitorPage = await scenario.OwnerClient.GetAsync($"/Public/Trips/{scenario.Trip.Id}");
        Assert.DoesNotContain("visitHistoryModal\"", await visitorPage.Content.ReadAsStringAsync());
    }

    /// <summary>Initial selection, stale switch choice, private transition and independent later consent.</summary>
    [PostgresFact]
    public async Task JournalSwitchesApproveOnlyReviewedEightAndPrivatizingClearsBoth()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        for (var index = 0; index < 8; index++) AddIndexed(scenario.Provider, PhotoTime.AddSeconds(index));
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        foreach (var item in await CatalogJournalAsync(scenario)) await AddJournalAsync(scenario, visit.Id, item);
        var bulk = await JournalReviewsAsync(scenario, visit.Id, "share");
        var original = await JournalSwitchesAsync(scenario);
        var stale = await PrepareJournalAsync(scenario, [], new(scenario.Trip.Id, original.Revision, true, true));
        await ChangeSwitchesAsync(scenario, true, false);
        Assert.Equal("refused", (await SendJournalAsync(scenario, stale)).State);
        Assert.Equal((true, false), await SwitchValuesAsync(scenario));
        Assert.Empty(await JournalListingAsync(scenario.Visitor, scenario));

        await ChangeSwitchesAsync(scenario, false, true, bulk);
        Assert.Equal((false, true), await SwitchValuesAsync(scenario));
        var urls = await JournalListingAsync(scenario.Visitor, scenario);
        Assert.Equal(8, urls.Length);
        await ChangeSwitchesAsync(scenario, false, false);
        var additional = AddIndexed(scenario.Provider, PhotoTime.AddMinutes(1));
        // The existing fixture orders its owned catalog by asset ID; the server grants stay opaque.
        var position = scenario.Provider.Assets.Keys.Count(id => id.CompareTo(additional) < 0);
        await AddJournalAsync(scenario, visit.Id, (await CatalogJournalAsync(scenario))[position]);
        await ChangeSwitchesAsync(scenario, false, true);
        Assert.Equal(urls, await JournalListingAsync(scenario.Visitor, scenario));
        var ninth = Assert.Single(await JournalReviewsAsync(scenario, visit.Id, "share", true));
        Assert.Equal("UTC+0", ninth.GetProperty("facts").GetProperty("zone").GetString());
        using (var noConsent = await scenario.OwnerClient.PostAsJsonAsync(JournalOwner + "/prepare",
            new JournalEdit(Guid.NewGuid(), [Token(ninth)], null, false, true)))
            Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);
        await ApplyJournalAsync(scenario, ninth, true);
        Assert.Equal(9, (await JournalListingAsync(scenario.Visitor, scenario)).Length);

        await ChangeSwitchesAsync(scenario, true, true);
        Assert.Equal((true, true), await SwitchValuesAsync(scenario));
        await ChangeJournalTripPrivacyAsync(scenario, false);
        Assert.Equal((false, false), await SwitchValuesAsync(scenario));
        await ChangeJournalTripPrivacyAsync(scenario, true);
        Assert.Equal((false, false), await SwitchValuesAsync(scenario));
        await scenario.AssertImageAsync(urls[0], HttpStatusCode.NotFound);
        await ChangeSwitchesAsync(scenario, false, true);
        Assert.Equal(9, (await JournalListingAsync(scenario.Visitor, scenario)).Length);
        await scenario.AssertImageAsync(urls[0], HttpStatusCode.OK);
    }

    /// <summary>Sharing cannot replace a saved representation; a picker replacement is private until fresh consent.</summary>
    [PostgresFact]
    public async Task JournalReplacementRequiresPickerSaveBeforeFreshInclusion()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        var asset = AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var item = Assert.Single(await CatalogJournalAsync(scenario));
        await AddJournalAsync(scenario, visit.Id, item);
        await ChangeSwitchesAsync(scenario, false, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "share"), true);
        var oldUrl = Assert.Single(await JournalListingAsync(scenario.Visitor, scenario));

        scenario.Provider.Assets[asset] = scenario.Provider.Assets[asset] with { Changed = true };
        await scenario.AssertImageAsync(oldUrl, HttpStatusCode.NotFound);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "unshare"));
        var detail = await JournalDetailAsync(scenario, visit.Id);
        using var rejected = await scenario.OwnerClient.PostAsJsonAsync(JournalOwner + "/review", new
        {
            Visit = visit.Id, Version = detail.GetProperty("visit").GetProperty("version").GetGuid(), Kind = "share",
            Handle = detail.GetProperty("added")[0].GetProperty("handle").GetString()
        });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Equal("preview-changed", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());

        var replacement = await JournalManualReviewAsync(scenario, visit.Id, item);
        Assert.Equal("replace", replacement.GetProperty("kind").GetString());
        await ApplyJournalAsync(scenario, replacement);
        var current = (await JournalDetailAsync(scenario, visit.Id)).GetProperty("added")[0];
        Assert.False(current.GetProperty("included").GetBoolean());
        Assert.False(current.GetProperty("delayChoice").GetBoolean());
        Assert.False(current.GetProperty("areaChoice").GetBoolean());
        Assert.Empty(await JournalListingAsync(scenario.Visitor, scenario));
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "share"), true);
        var newUrl = Assert.Single(await JournalListingAsync(scenario.Visitor, scenario));
        Assert.NotEqual(oldUrl, newUrl);
        await scenario.AssertImageAsync(oldUrl, HttpStatusCode.NotFound);
        await scenario.AssertImageAsync(newUrl, HttpStatusCode.OK, conditional: false);
    }

    /// <summary>Exact Notes edit, correction retirement, lost move reply and separate current placement.</summary>
    [PostgresFact]
    public async Task JournalVisitLifetimeRetiresUrlsWhileNotesAndIndependentUsesSurvive()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var a = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4).AddSeconds(19));
        var b = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddDays(4));
        AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var manual = (await CatalogJournalAsync(scenario)).Single();
        await AddJournalAsync(scenario, a.Id, manual);
        var independent = Assert.Single((await scenario.EditAsync("add", selections: await scenario.SelectionsAsync())).Changed);
        await ChangeSwitchesAsync(scenario, false, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, a.Id, "share"), true);
        var first = await JournalUrlAsync(db, scenario, a.Id);
        await EditVisitNotesAsync(scenario, a, a.EndedAtUtc);
        var saved = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(item => item.Id == a.Id);
        Assert.Equal((a.ArrivedAtUtc, a.EndedAtUtc, a.PlaceLocationSnapshot), (saved.ArrivedAtUtc, saved.EndedAtUtc, saved.PlaceLocationSnapshot));
        Assert.Contains("Notes remain", saved.NotesHtml);
        await scenario.AssertImageAsync(first, HttpStatusCode.OK);

        await EditVisitNotesAsync(scenario, a, a.EndedAtUtc?.AddMinutes(1));
        await scenario.AssertImageAsync(first, HttpStatusCode.NotFound);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, a.Id, "share"), true);
        var second = await JournalUrlAsync(db, scenario, a.Id);
        Assert.NotEqual(first, second);

        var move = await JournalManualReviewAsync(scenario, b.Id, manual);
        Assert.Equal(a.Id, move.GetProperty("source").GetProperty("id").GetGuid());
        var attempt = await PrepareJournalAsync(scenario, [Token(move)]);
        using (var discarded = await ReferenceAsync(scenario.OwnerClient, JournalOwner + "/save", attempt.Proof, attempt.Body))
            Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        await scenario.AssertImageAsync(second, HttpStatusCode.NotFound);
        await AddJournalAsync(scenario, a.Id, manual); // Another tab moves it back.
        var receipt = await ReadAsync<JournalOutcome>(scenario.OwnerClient, JournalOwner + "/receipt", attempt.Proof);
        Assert.Equal(("applied", "move", b.Id), (receipt.State, receipt.Kind, receipt.Visit!.Value));
        var now = await ReadAsync<JsonElement>(scenario.OwnerClient, JournalOwner + "/placement", receipt.Asset);
        Assert.Equal(a.Id, now.GetProperty("visit").GetProperty("id").GetGuid());
        Assert.False(now.GetProperty("included").GetBoolean());
        Assert.Equal(independent, Assert.Single((await scenario.OwnerAsync()).Photos).Id);

        var approval = await PrepareJournalAsync(scenario, [Token(await JournalReviewAsync(scenario, a.Id, "share"))], include: true);
        using (var discarded = await ReferenceAsync(scenario.OwnerClient, JournalOwner + "/save", approval.Proof, approval.Body))
            Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, a.Id, "unshare"));
        var shareReceipt = await ReadAsync<JournalOutcome>(scenario.OwnerClient, JournalOwner + "/receipt", approval.Proof);
        Assert.Equal(("applied", "share", a.Id), (shareReceipt.State, shareReceipt.Kind, shareReceipt.Visit!.Value));
        now = await ReadAsync<JsonElement>(scenario.OwnerClient, JournalOwner + "/placement", shareReceipt.Asset);
        Assert.False(now.GetProperty("included").GetBoolean());

        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, a.Id, "share"), true);
        var reopenedUrl = await JournalUrlAsync(db, scenario, a.Id);
        await EditVisitNotesAsync(scenario, a, null);
        await scenario.AssertImageAsync(reopenedUrl, HttpStatusCode.NotFound);
        await EditVisitNotesAsync(scenario, a, a.EndedAtUtc);
        await scenario.AssertImageAsync(reopenedUrl, HttpStatusCode.NotFound);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, a.Id, "share"), true);
        var third = await JournalUrlAsync(db, scenario, a.Id);
        scenario.Provider.Outage = true;
        await scenario.AssertImageAsync(third, HttpStatusCode.NotFound);
        scenario.Provider.Outage = false;
        await db.Places.Where(item => item.Id == place.Id).ExecuteDeleteAsync();
        await scenario.AssertImageAsync(third, HttpStatusCode.NotFound);
        Assert.Single((await JournalDetailAsync(scenario, a.Id)).GetProperty("added").EnumerateArray());
        await db.PlaceVisitEvents.Where(item => item.Id == a.Id).ExecuteDeleteAsync();
        now = await ReadAsync<JsonElement>(scenario.OwnerClient, JournalOwner + "/placement", receipt.Asset);
        Assert.Equal("not-attached", now.GetProperty("state").GetString());
        Assert.Equal(independent, Assert.Single((await scenario.OwnerAsync()).Photos).Id);
    }

    /// <summary>One bounded selected-Visit search covers overlapping choices and excludes a later return.</summary>
    [PostgresFact]
    public async Task JournalDiscoveryUsesSavedOpenIntervalAndKeepsTimelinePlacementIndependent()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var monday = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4), false);
        // The Visit detector has one row per Place/UTC date. A backfilled interval may run into the next day.
        var overlap = await JournalVisitAsync(db, scenario, place.Id, new DateTimeOffset(PhotoTime.UtcDateTime.Date.AddMinutes(-5)));
        overlap.LastSeenAtUtc = PhotoTime.AddMinutes(2).UtcDateTime;
        overlap.EndedAtUtc = overlap.LastSeenAtUtc;
        await db.SaveChangesAsync();
        var friday = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddDays(4));
        var indexed = AddIndexed(scenario.Provider, PhotoTime);
        AddIndexed(scenario.Provider, new DateTimeOffset(monday.LastSeenAtUtc).AddMinutes(16));
        AddIndexed(scenario.Provider, PhotoTime.AddDays(4));
        var missing = scenario.Provider.Add();
        scenario.Provider.TimelinePages = 4;
        await scenario.ConnectAsync("original-key");
        var search = JournalOwner + $"/suggested/{monday.Id}";
        Assert.Equal("off", (await ReadAsync<JournalBatch>(scenario.OwnerClient, search)).State);
        Assert.Empty(scenario.Provider.TimelineSearches);
        using var settings = await scenario.OwnerClient.PostAsJsonAsync(JournalOwner + "/settings",
            new { Revision = Guid.Empty, Enabled = true, Metres = 100, Minutes = 15 });
        Assert.Equal(HttpStatusCode.NoContent, settings.StatusCode);
        var first = await ReadAsync<JournalBatch>(scenario.OwnerClient, search);
        Assert.Equal(("partial", 3, 3), (first.State, first.Checked, first.Requests));
        Assert.All(scenario.Provider.TimelineSearches,
            step => Assert.Equal(monday.LastSeenAtUtc.AddMinutes(15), step.End.UtcDateTime));
        var match = Assert.Single(first.Photos);
        Assert.Equal(new[] { overlap.Id, monday.Id }, match.Matches.Select(choice => choice.Visit.Id));
        var continued = await ReadAsync<JournalBatch>(scenario.OwnerClient, search, first.NextCursor);
        Assert.Equal(("exhausted", 4, 1), (continued.State, continued.Checked, continued.Requests));

        var choice = Assert.Single(Assert.Single(continued.Photos).Matches, item => item.Visit.Id == overlap.Id);
        using var preview = await ReferenceAsync(scenario.OwnerClient, JournalOwner + "/preview", choice.Handle);
        preview.EnsureSuccessStatusCode();
        var select = preview.Headers.GetValues("X-Wayfarer-Photo-Selection").Single();
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, overlap.Id, "choose", select));
        var stop = await StopAsync(db, scenario.Trip.UserId, PhotoTime);
        var items = (await ReadAsync<JsonElement>(scenario.OwnerClient, TimelineOwner + "/catalog?page=1")).GetProperty("items");
        var index = scenario.Provider.Assets.Keys.Count(id => id.CompareTo(indexed) < 0);
        using var timelineImage = await ReferenceAsync(scenario.OwnerClient, TimelineOwner + "/preview", items[index].GetProperty("handle").GetString());
        var timelineSelection = timelineImage.Headers.GetValues("X-Wayfarer-Photo-Selection").Single();
        Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "choose", timelineSelection)).State);

        var catalog = await CatalogJournalAsync(scenario);
        await AddJournalAsync(scenario, friday.Id, catalog[index]);
        _ = await AddedPhotoAsync(scenario.OwnerClient, stop.Id);
        Assert.Empty((await JournalDetailAsync(scenario, overlap.Id)).GetProperty("added").EnumerateArray());
        var missingIndex = scenario.Provider.Assets.Keys.Count(id => id.CompareTo(missing) < 0);
        await AddJournalAsync(scenario, monday.Id, catalog[missingIndex]);
        Assert.Single((await JournalDetailAsync(scenario, monday.Id)).GetProperty("added").EnumerateArray());
    }

    /// <summary>Exercises the existing real metadata privacy write, not a journal-only test endpoint.</summary>
    private static async Task ChangeJournalTripPrivacyAsync(TripPhotoScenario scenario, bool visible)
    {
        var request = visible
            ? (object)new { expected = new { isPublic = false, contributionPolicy = scenario.Trip.ContributionPolicy },
                changes = new { isPublic = true, contributionPolicy = "CC-BY-4.0" } }
            : new { expected = new { isPublic = true }, changes = new { isPublic = false } };
        var write = TripControlWrite.Create(scenario.Trip.Id, "editor/metadata/conditional", HttpMethod.Patch, "metadata", true, request);
        var permit = await write.PermitAsync(scenario.OwnerClient, scenario.Trip);
        using var response = await write.DispatchAsync(scenario.OwnerClient, permit);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task HoldJournalPreviewAsync(TripPhotoScenario scenario, Func<Task> change, Func<Task> read)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.PausePreview = async () => { entered.TrySetResult(); await release.Task; };
        var request = read();
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); await change(); }
        finally { release.TrySetResult(); scenario.Provider.PausePreview = null; }
        await request;
    }

    private static Task DelayAsync(ApplicationDbContext db, string owner, string value) =>
        db.Users.Where(item => item.Id == owner).ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.PublicTimelineTimeThreshold, value)
            .SetProperty(item => item.IsTimelinePublic, false));

    private static async Task<PlaceVisitEvent> JournalVisitAsync(ApplicationDbContext db, TripPhotoScenario scenario,
        Guid place, DateTimeOffset start, bool closed = true)
    {
        var visit = new PlaceVisitEvent { Id = Guid.NewGuid(), UserId = scenario.Trip.UserId, PlaceId = place,
            PlaceNameSnapshot = "Museum", TripIdSnapshot = scenario.Trip.Id, TripNameSnapshot = scenario.Trip.Name,
            ArrivedAtUtc = start.UtcDateTime, LastSeenAtUtc = start.AddMinutes(3).UtcDateTime,
            EndedAtUtc = closed ? start.AddMinutes(3).UtcDateTime : null,
            PlaceLocationSnapshot = new Point(25.16, 35.30) { SRID = 4326 } };
        db.Add(visit);
        await db.SaveChangesAsync();
        return visit;
    }

    private static async Task EditVisitNotesAsync(TripPhotoScenario scenario, PlaceVisitEvent visit, DateTime? end)
    {
        using var response = await scenario.OwnerClient.PostAsync("/User/Visit/Edit", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Id"] = visit.Id.ToString(), ["Latitude"] = "35.30", ["Longitude"] = "25.16",
                ["ArrivedAtUtc"] = visit.ArrivedAtUtc.ToString("yyyy-MM-ddTHH:mm"), ["EndedAtUtc"] = end?.ToString("yyyy-MM-ddTHH:mm") ?? "",
                ["NotesHtml"] = "<p>Notes remain</p>" }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    private static string Token(JsonElement review) => review.GetProperty("review").GetString()!;
    private static Task<string[]> JournalListingAsync(HttpClient client, TripPhotoScenario scenario) =>
        ReadAsync<string[]>(client, $"/visit-photos/visitor/{scenario.Trip.Id}");
    private static Task<JsonElement> JournalDetailAsync(TripPhotoScenario scenario, Guid id) =>
        ReadAsync<JsonElement>(scenario.OwnerClient, JournalOwner + $"/visit/{id}");

    private static async Task AssertJournalAsync(TripPhotoScenario scenario, string url, bool visible)
    {
        Assert.Equal(visible ? [url] : Array.Empty<string>(), await JournalListingAsync(scenario.Visitor, scenario));
        Assert.Equal(visible ? [url] : Array.Empty<string>(), await JournalListingAsync(scenario.OwnerClient, scenario));
        await scenario.AssertImageAsync(url, visible ? HttpStatusCode.OK : HttpStatusCode.NotFound);
    }

    private static async Task<string> JournalUrlAsync(ApplicationDbContext db, TripPhotoScenario scenario, Guid visit)
    {
        var use = Assert.Single(await new VisitPhotoStore(db).AtAsync(scenario.Trip.UserId, visit, CancellationToken.None));
        return VisitPhotoVisitor.Url(scenario.Trip.Id, use.PublicId!.Value);
    }

    private static async Task<JsonElement[]> CatalogJournalAsync(TripPhotoScenario scenario) =>
        (await ReadAsync<JsonElement>(scenario.OwnerClient, JournalOwner + "/catalog?mode=all&page=1"))
        .GetProperty("items").EnumerateArray().ToArray();

    private static async Task<JsonElement> JournalManualReviewAsync(TripPhotoScenario scenario, Guid visit, JsonElement item)
    {
        using var preview = await ReferenceAsync(scenario.OwnerClient, JournalOwner + "/preview", item.GetProperty("handle").GetString());
        preview.EnsureSuccessStatusCode();
        return await JournalReviewAsync(scenario, visit, "choose", preview.Headers.GetValues("X-Wayfarer-Photo-Selection").Single());
    }

    private static async Task AddJournalAsync(TripPhotoScenario scenario, Guid visit, JsonElement item) =>
        await ApplyJournalAsync(scenario, await JournalManualReviewAsync(scenario, visit, item));

    private static async Task<JsonElement> JournalReviewAsync(TripPhotoScenario scenario, Guid visit, string kind, string? handle = null)
    {
        var detail = await JournalDetailAsync(scenario, visit);
        handle ??= detail.GetProperty("added").EnumerateArray().Single().GetProperty("handle").GetString();
        using var response = await scenario.OwnerClient.PostAsJsonAsync(JournalOwner + "/review",
            new { Visit = visit, Version = detail.GetProperty("visit").GetProperty("version").GetGuid(), Kind = kind, Handle = handle });
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement[]> JournalReviewsAsync(TripPhotoScenario scenario, Guid visit, string kind, bool privateOnly = false)
    {
        var results = new List<JsonElement>();
        foreach (var item in (await JournalDetailAsync(scenario, visit)).GetProperty("added").EnumerateArray())
            if (!privateOnly || !item.GetProperty("included").GetBoolean())
                results.Add(await JournalReviewAsync(scenario, visit, kind, item.GetProperty("handle").GetString()));
        return results.ToArray();
    }

    private static async Task ApplyJournalAsync(TripPhotoScenario scenario, JsonElement review, bool include = false)
    {
        var attempt = await PrepareJournalAsync(scenario, [Token(review)], include: include);
        var result = await SendJournalAsync(scenario, attempt);
        Assert.True(result.State == "applied", result.Reason);
    }

    private static async Task<JournalTrip> JournalSwitchesAsync(TripPhotoScenario scenario) =>
        (await ReadAsync<JsonElement>(scenario.OwnerClient, JournalOwner + $"/trip/{scenario.Trip.Id}"))
        .GetProperty("trip").Deserialize<JournalTrip>(JsonSerializerOptions.Web)!;

    private static async Task<(bool Progress, bool Journal)> SwitchValuesAsync(TripPhotoScenario scenario)
    {
        var state = await JournalSwitchesAsync(scenario);
        return (state.Progress, state.Journal);
    }

    private static async Task ChangeSwitchesAsync(TripPhotoScenario scenario, bool progress, bool journal, JsonElement[]? bulk = null)
    {
        var trip = await JournalSwitchesAsync(scenario);
        var attempt = await PrepareJournalAsync(scenario, bulk?.Select(Token).ToArray() ?? [],
            new(trip.Id, trip.Revision, progress, journal), bulk?.Length > 0);
        var result = await SendJournalAsync(scenario, attempt);
        Assert.True(result.State == "applied", result.Reason);
    }

    private static async Task<(string Body, string Proof)> PrepareJournalAsync(TripPhotoScenario scenario, string[] reviews,
        JournalSwitchEdit? switches = null, bool include = false)
    {
        var raw = TripPhotoStore.Json(new JournalEdit(Guid.NewGuid(), reviews, switches, include, include));
        using var response = await ReferenceAsync(scenario.OwnerClient, JournalOwner + "/prepare", null, raw);
        response.EnsureSuccessStatusCode();
        return (raw, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("proof").GetString()!);
    }

    private static async Task<JournalOutcome> SendJournalAsync(TripPhotoScenario scenario, (string Body, string Proof) attempt)
    {
        using var response = await ReferenceAsync(scenario.OwnerClient, JournalOwner + "/save", attempt.Proof, attempt.Body);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JournalOutcome>())!;
    }
}
