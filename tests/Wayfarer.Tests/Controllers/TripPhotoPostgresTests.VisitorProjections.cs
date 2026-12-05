using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>A held listing preserves the unaffected share and cannot borrow evidence for a new use of the same photo.</summary>
    [PostgresTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task HeldGalleryKeepsOnlyTheExactSurvivingShares(bool planning, bool replace)
    {
        await using var scenario = await StartAsync();
        PlanningPhotoScope? scope = planning ? new("place", (await scenario.AddPlanningAsync()).Place.Id) : null;
        scenario.Provider.Add();
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var selections = await scenario.SelectionsAsync(scope);
        Assert.Equal("applied", (await scenario.EditAsync("add", scope: scope, selections: selections)).State);
        var saved = (await scenario.OwnerAsync(scope)).Photos.Select(photo => photo.Id).ToArray();
        foreach (var id in saved)
            Assert.Equal("applied", (await scenario.EditAsync("share", id, true, scope: scope)).State);

        var route = scenario.Path(scope) + "/visitor" + (planning ? "" : $"/{scenario.Trip.TripInstanceId:D}");
        var warm = Assert.IsType<VisitorPhoto[]>(await scenario.Visitor.GetFromJsonAsync<VisitorPhoto[]>(route));
        Assert.Equal(2, warm.Length);
        Assert.EndsWith(saved[0].ToString("D"), warm[0].Url);
        var withdraw = await scenario.PrepareAsync(replace ? "remove" : "share", saved[0], replace ? null : false, scope: scope);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        // The last refresh preview starts only after both first-pass admissions complete.
        scenario.Provider.PausePreview = () =>
        {
            if (Interlocked.Increment(ref reads) != 4) return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task;
        };
        var original = scenario.Visitor.GetAsync(route);
        Guid? replacement = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var commit = await scenario.SendAsync(withdraw, scope);
            Assert.Equal("applied", (await commit.Content.ReadFromJsonAsync<PhotoOutcome>())?.State);
            if (replace)
            {
                var added = await scenario.EditAsync("add", scope: scope, selections: [selections[0]]);
                replacement = Assert.Single(added.Changed);
                Assert.NotEqual(saved[0], replacement);
                Assert.Equal("applied", (await scenario.EditAsync("share", replacement, true, scope: scope)).State);
            }
        }
        finally
        {
            scenario.Provider.PausePreview = null;
            release.TrySetResult();
        }
        using var response = await original;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var held = Assert.IsType<VisitorPhoto[]>(await response.Content.ReadFromJsonAsync<VisitorPhoto[]>());
        Assert.Equal(new VisitorPhoto(warm[1].Url, 1, 1), Assert.Single(held));
        if (replacement is { } newUse)
        {
            var fresh = Assert.IsType<VisitorPhoto[]>(await scenario.Visitor.GetFromJsonAsync<VisitorPhoto[]>(route));
            Assert.Equal(new VisitorPhoto($"{scenario.Path(scope)}/image/{newUse:D}", 2, 2), fresh[1]);
        }
    }

    /// <summary>Public Razor and thumbnail reads omit stored journal links but preserve ordinary and independently admitted cover choices.</summary>
    [PostgresFact]
    public async Task PublicHtmlUsesNormalFallbackForStoredJournalCoverLinks()
    {
        await using var scenario = await StartAsync(new TimelineFixtureClock(PhotoTime.AddDays(2)));
        await using var db = fixture.CreateContext();
        var trip = await db.Trips.SingleAsync(item => item.Id == scenario.Trip.Id);
        var (region, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        await AddJournalAsync(scenario, visit.Id, Assert.Single(await CatalogJournalAsync(scenario)));
        await ChangeSwitchesAsync(scenario, false, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "share"), true);
        var journal = Assert.Single(await JournalListingAsync(scenario.Visitor, scenario));
        await scenario.AssertImageAsync(journal, HttpStatusCode.OK, false);
        var absolute = $"https://wayfarer.example.test{journal}";
        // Recreate legacy state without relaxing the protected cover writer.
        trip.CoverImageUrl = absolute;
        (await db.Regions.SingleAsync(item => item.Id == region.Id)).CoverImageUrl = journal;
        await db.SaveChangesAsync();
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, visit.Id, "unshare"));
        await scenario.AssertImageAsync(journal, HttpStatusCode.NotFound);

        var tripScope = new PlanningPhotoScope("trip-cover", trip.Id);
        var regionScope = new PlanningPhotoScope("region-cover", region.Id);
        var root = $"/Public/Trips/{trip.Id:D}";
        var routes = new[] { root, $"{root}?embed=true", $"/Public/Trips/Preview/{trip.Id:D}",
            $"/Public/Trips?q={Uri.EscapeDataString(trip.Name)}&view=grid",
            $"/Public/Trips?q={Uri.EscapeDataString(trip.Name)}&view=list" };
        var html = await ReadCoverPagesAsync(scenario.Visitor, routes, trip.Id, trip.Name);
        Assert.All(html, page => Assert.DoesNotContain(Sources(page),
            source => source.Contains(journal, StringComparison.OrdinalIgnoreCase) || source.StartsWith(root + "/CoverImage", StringComparison.Ordinal)));
        Assert.All(html.Take(2), page => Assert.NotNull(page.QuerySelector($"[data-place-id='{place.Id:D}']")));
        Assert.All(html.Skip(2), page => Assert.NotNull(page.QuerySelector("[data-cover-fallback]")));
        Assert.DoesNotContain(journal, Uri.UnescapeDataString(await scenario.Visitor.GetStringAsync(root + "/Thumbnail")));
        var ownerPage = Assert.Single(await ReadCoverPagesAsync(scenario.OwnerClient, [root], trip.Id, trip.Name));
        Assert.Equal(Sources(html[0]), Sources(ownerPage));
        Assert.Equal(absolute, (await scenario.OwnerAsync(tripScope)).CoverUrl);
        Assert.Equal(journal, (await scenario.OwnerAsync(regionScope)).CoverUrl);

        const string ordinary = "https://images.example.test/cover.jpg";
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: tripScope, url: ordinary)).State);
        Assert.Equal("applied", (await scenario.EditAsync("cover-url", scope: regionScope, url: ordinary)).State);
        var authored = await ReadCoverPagesAsync(scenario.Visitor, routes, trip.Id, trip.Name);
        Assert.All(authored.Take(3), page => Assert.Contains(Sources(page), source => source.Contains(ordinary, StringComparison.Ordinal)));
        Assert.All(authored.Skip(3), page => Assert.Contains(Sources(page), source => source.StartsWith(root + "/CoverImage", StringComparison.Ordinal)));

        var cover = Assert.Single((await scenario.EditAsync("cover-photo", scope: tripScope,
            selections: await scenario.SelectionsAsync(tripScope))).Changed);
        Assert.Equal("applied", (await scenario.EditAsync("share", cover, true, scope: tripScope)).State);
        var live = await scenario.Visitor.GetFromJsonAsync<JsonElement>($"/trip-photos/{trip.Id:D}/cover");
        var url = Assert.IsType<string>(live.GetProperty("livePreviewUrl").GetString());
        Assert.EndsWith(cover.ToString("D"), url);
        await scenario.AssertImageAsync(url, HttpStatusCode.OK, false);
        var liveSlots = await ReadCoverPagesAsync(scenario.Visitor, routes, trip.Id, trip.Name);
        var slot = $"[data-live-cover='{trip.Id:D}']:not([data-cover-region])";
        Assert.NotNull(liveSlots[0].QuerySelector(slot));
        Assert.Null(liveSlots[1].QuerySelector(slot)); // Embeds keep their authored-cover-only behavior.
        Assert.All(liveSlots.Skip(2), page => Assert.NotNull(page.QuerySelector(slot)));
    }

    /// <summary>Reads actual routed Razor output, scoped to the target card on catalogue pages.</summary>
    private static async Task<IElement[]> ReadCoverPagesAsync(HttpClient client, string[] routes, Guid trip, string name)
    {
        var pages = new List<IElement>();
        var parser = new HtmlParser();
        foreach (var route in routes)
        {
            var page = parser.ParseDocument(await client.GetStringAsync(route));
            IElement? surface = route.StartsWith("/Public/Trips?", StringComparison.Ordinal)
                ? page.QuerySelector($"[data-trip-id='{trip:D}']") : page.Body;
            Assert.NotNull(surface);
            Assert.Contains(name, surface.TextContent);
            pages.Add(surface);
        }
        return pages.ToArray();
    }

    /// <summary>Compares both immediate and lazy sources in the public HTML.</summary>
    private static string[] Sources(IElement surface) => surface.QuerySelectorAll("img")
        .SelectMany(img => new[] { img.GetAttribute("src"), img.GetAttribute("data-src") })
        .OfType<string>().Select(Uri.UnescapeDataString).ToArray();
}
