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
        await scenario.SetPublicAsync(false);
        Assert.Equal((false, false), await SwitchValuesAsync(scenario));
        await scenario.SetPublicAsync(true);
        Assert.Equal((false, false), await SwitchValuesAsync(scenario));
        await scenario.AssertImageAsync(urls[0], HttpStatusCode.NotFound);
        await ChangeSwitchesAsync(scenario, false, true);
        Assert.Equal(9, (await JournalListingAsync(scenario.Visitor, scenario)).Length);
        await scenario.AssertImageAsync(urls[0], HttpStatusCode.OK);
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
