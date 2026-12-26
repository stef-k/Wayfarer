using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NetTopologySuite.Geometries;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.VisitPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>A rejected date correction keeps both stays and approvals intact until the owner retries.</summary>
    [PostgresFact]
    public async Task VisitEditKeepsDraftAndApprovalsUntilValidCorrection()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var first = await JournalVisitAsync(db, scenario, place.Id, PhotoTime);
        var later = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddDays(1));
        AddIndexed(scenario.Provider, PhotoTime);
        AddIndexed(scenario.Provider, PhotoTime.AddDays(1));
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var photos = await CatalogJournalAsync(scenario);
        await ChangeSwitchesAsync(scenario, false, true);
        await AddJournalAsync(scenario, first.Id, photos[0]);
        await AddJournalAsync(scenario, later.Id, photos[1]);
        foreach (var id in new[] { first.Id, later.Id })
            await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, id, "share"), true);

        var original = await SnapshotAsync(first.Id);
        var target = await SnapshotAsync(later.Id);
        Assert.NotNull(original.Photo.PublicId);
        Assert.NotNull(target.Photo.PublicId);
        var form = new Dictionary<string, string>
        {
            ["Id"] = later.Id.ToString(), ["ReturnUrl"] = "/User/Visit", ["saveAction"] = "return",
            ["ArrivedAtUtc"] = $"{first.ArrivedAtUtc:yyyy-MM-dd}T12:00", ["EndedAtUtc"] = "",
            ["Latitude"] = "35.31", ["Longitude"] = "25.17",
            ["IconNameSnapshot"] = "camera", ["MarkerColorSnapshot"] = "bg-green",
            ["NotesHtml"] = "<p>Museum draft</p>"
        };
        using var rejected = await scenario.OwnerClient.PostAsync("/User/Visit/Edit", new FormUrlEncodedContent(form));
        var html = WebUtility.HtmlDecode(await rejected.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        // Check the form itself, since the layout also serializes the localization catalog.
        var editor = html.Split("id=\"visitForm\"")[1].Split("</form>")[0];
        Assert.Contains("Another Visit to this Place already exists on the selected UTC date.", editor);
        foreach (var name in new[] { "ArrivedAtUtc", "EndedAtUtc", "Latitude", "Longitude", "NotesHtml", "ReturnUrl" })
            Assert.Matches($"""<input (?=[^>]*name="{name}")(?=[^>]*value="{Regex.Escape(form[name])}")""", editor);
        Assert.Contains("""<option selected="selected" value="camera">""", editor);
        Assert.Contains("""<option selected="selected" value="bg-green">""", editor);
        Assert.Equal(original, await SnapshotAsync(first.Id));
        Assert.Equal(target, await SnapshotAsync(later.Id));

        form["ArrivedAtUtc"] = $"{later.ArrivedAtUtc:yyyy-MM-dd}T12:00";
        using var saved = await scenario.OwnerClient.PostAsync("/User/Visit/Edit", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal("/User/Visit", saved.Headers.Location?.OriginalString);
        Assert.Equal(original, await SnapshotAsync(first.Id));
        Assert.True((await SnapshotAsync(later.Id)).Photo is
            { KeepPrivate: true, PublicId: null, Verified: null, DelayApproval: null, AreaApproval: null });
        var updated = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(v => v.Id == later.Id);
        Assert.Equal(later.ArrivedAtUtc.Date.AddHours(12), updated.ArrivedAtUtc);
        Assert.Null(updated.EndedAtUtc);
        Assert.Equal((35.31, 25.17), (updated.PlaceLocationSnapshot?.Y, updated.PlaceLocationSnapshot?.X));
        Assert.Equal(("camera", "bg-green", form["NotesHtml"]),
            (updated.IconNameSnapshot, updated.MarkerColorSnapshot, updated.NotesHtml));

        // Read every stored column (including journal version) independently of the seeded entities.
        async Task<(string Visit, JournalUse Photo)> SnapshotAsync(Guid id)
        {
            var row = await db.Database.SqlQuery<string>($"""
                SELECT to_jsonb(v)::text AS "Value" FROM "PlaceVisitEvents" v WHERE "Id" = {id}
                """).SingleAsync();
            return (row, Assert.Single(await new VisitPhotoStore(db).AtAsync(first.UserId, id, CancellationToken.None)));
        }
    }

    /// <summary>A corrected open Visit closes at noon and remains editable and privately searchable.</summary>
    [PostgresFact]
    public async Task VisitEditAfterAutomaticClosureKeepsObservationAndPrivatePhotos()
    {
        var start = new DateTimeOffset(2026, 11, 30, 10, 17, 23, TimeSpan.Zero);
        var noon = start.UtcDateTime.Date.AddHours(12);
        await using var scenario = await StartAsync(new TimelineFixtureClock(start.AddHours(2)));
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var stay = await JournalVisitAsync(db, scenario, place.Id, start);
        var store = new VisitPhotoStore(db);
        var attached = AddIndexed(scenario.Provider, start);
        await DelayAsync(db, stay.UserId, "1d");
        db.Add(new HiddenArea { UserId = stay.UserId, Name = "Photo point", Area = HidePhotoPoint() });
        await db.SaveChangesAsync();
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        await AddJournalAsync(scenario, stay.Id, Assert.Single(await CatalogJournalAsync(scenario)));
        await ChangeSwitchesAsync(scenario, false, true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, stay.Id, "share"), true);
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, stay.Id, "delay-on"));
        await ApplyJournalAsync(scenario, await JournalReviewAsync(scenario, stay.Id, "area-on"));
        var url = await JournalUrlAsync(db, scenario, stay.Id);
        await AssertJournalAsync(scenario, url, true);
        using var settings = await scenario.OwnerClient.PostAsJsonAsync(JournalOwner + "/settings",
            new { Revision = Guid.Empty, Enabled = true, Metres = 100, Minutes = 15 });
        Assert.Equal(HttpStatusCode.NoContent, settings.StatusCode);
        var candidate = AddIndexed(scenario.Provider, new DateTimeOffset(noon.AddMinutes(15)));

        await CorrectArrivalAsync(scenario, stay.Id, noon);
        var open = await ReadStayAsync();
        Assert.Equal(noon, open.ArrivedAtUtc);
        Assert.Equal(start.AddMinutes(3).UtcDateTime, open.LastSeenAtUtc);
        Assert.Null(open.EndedAtUtc);
        var retired = await PrivateAttachmentAsync();
        var calls = scenario.Provider.Credentials.Count;
        await using var writer = fixture.CreateContext();
        await NonmatchingPingAsync(writer, stay.UserId);
        Assert.Equal(calls, scenario.Provider.Credentials.Count);
        var closed = await ReadStayAsync();
        Assert.Equal(noon, closed.ArrivedAtUtc);
        Assert.Equal(noon, closed.EndedAtUtc);
        Assert.Equal(open.LastSeenAtUtc, closed.LastSeenAtUtc);
        Assert.Null(closed.ObservedDwellMinutes);
        Assert.NotEqual(retired.Revision, (await PrivateAttachmentAsync()).Revision);

        await EditVisitNotesAsync(scenario, closed, closed.EndedAtUtc);
        Assert.Equal("<p>Notes remain</p>", (await ReadStayAsync()).NotesHtml);
        await AssertJournalAsync(scenario, url, false);
        var batch = await ReadAsync<JournalBatch>(scenario.OwnerClient, JournalOwner + $"/suggested/{stay.Id}");
        var match = Assert.Single(Assert.Single(batch.Photos).Matches);
        Assert.Equal(stay.Id, match.Visit.Id);
        Assert.False(match.Added);
        var tokens = scenario.Services.GetRequiredService<VisitPhotoTokens>();
        Assert.Equal(candidate, tokens.Read<JournalMedia>("media", match.Handle)?.Media.Asset);
        await PrivateAttachmentAsync();

        Task<PlaceVisitEvent> ReadStayAsync() => db.PlaceVisitEvents.AsNoTracking().SingleAsync(v => v.Id == stay.Id);

        async Task<JournalUse> PrivateAttachmentAsync()
        {
            var use = Assert.Single(await store.AtAsync(stay.UserId, stay.Id, default));
            Assert.Equal(attached, use.Asset);
            Assert.True(use is { KeepPrivate: true, PublicId: null, Verified: null, DelayApproval: null, AreaApproval: null });
            return use;
        }
    }

    /// <summary>The blocked expiry must reevaluate all three rows after the other writer commits.</summary>
    [PostgresFact]
    public async Task VisitExpiryWaitsForCorrectionAndRechecksEligibility()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var corrected = await JournalVisitAsync(db, scenario, place.Id, PhotoTime, false);
        var ended = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddDays(1), false);
        var refreshed = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddDays(2), false);
        await using var tx = await db.Database.BeginTransactionAsync();
        corrected.ArrivedAtUtc = PhotoTime.UtcDateTime.Date.AddHours(12);
        ended.EndedAtUtc = ended.LastSeenAtUtc.AddHours(1);
        refreshed.LastSeenAtUtc = await db.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync();
        await db.SaveChangesAsync();

        await using var writer = fixture.CreateContext();
        var expiry = NonmatchingPingAsync(writer, corrected.UserId);
        try { await ObserveVisitWaitAsync(db); }
        finally { await tx.CommitAsync(); }
        await expiry;

        var rows = await db.PlaceVisitEvents.AsNoTracking().Where(v => v.UserId == corrected.UserId).ToDictionaryAsync(v => v.Id);
        var closed = rows[corrected.Id];
        Assert.Equal(corrected.ArrivedAtUtc, closed.ArrivedAtUtc);
        Assert.Equal(corrected.ArrivedAtUtc, closed.EndedAtUtc);
        Assert.Equal(corrected.LastSeenAtUtc, closed.LastSeenAtUtc);
        Assert.Equal(ended.EndedAtUtc, rows[ended.Id].EndedAtUtc);
        Assert.Equal(refreshed.LastSeenAtUtc, rows[refreshed.Id].LastSeenAtUtc);
        Assert.Null(rows[refreshed.Id].EndedAtUtc);
    }

    /// <summary>A POST racing an uncommitted close must apply its blank end even if the form saw null.</summary>
    [PostgresFact]
    public async Task VisitEditWaitsForClosureAndReopensAtCorrectedArrival()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await scenario.AddPlanningAsync();
        var stay = await JournalVisitAsync(db, scenario, place.Id, PhotoTime, false);
        var noon = stay.ArrivedAtUtc.Date.AddHours(12);
        await using var writer = fixture.CreateContext();
        await using var tx = await writer.Database.BeginTransactionAsync();
        await NonmatchingPingAsync(writer, stay.UserId);
        Assert.Equal(stay.LastSeenAtUtc, await writer.PlaceVisitEvents.Where(v => v.Id == stay.Id)
            .Select(v => v.EndedAtUtc).SingleAsync());

        var edit = CorrectArrivalAsync(scenario, stay.Id, noon);
        try { await ObserveVisitWaitAsync(writer); }
        finally { await tx.CommitAsync(); }
        await edit;

        var saved = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(v => v.Id == stay.Id);
        Assert.Equal(noon, saved.ArrivedAtUtc);
        Assert.Null(saved.EndedAtUtc);
        Assert.Equal(stay.LastSeenAtUtc, saved.LastSeenAtUtc);
    }

    /// <summary>Observe a second PostgreSQL session queued behind this Visit transaction before releasing it.</summary>
    private async Task ObserveVisitWaitAsync(ApplicationDbContext holder)
    {
        await using var observer = fixture.CreateContext();
        var blocker = ((NpgsqlConnection)holder.Database.GetDbConnection()).ProcessID;
        var waiting = await WaitForPhotoBlockAsync(observer, blocker);
        Console.WriteLine($"Visit writer {waiting} blocked by {blocker} before commit.");
    }

    /// <summary>Exercise the authenticated minute-resolution editor with no departure.</summary>
    private static async Task CorrectArrivalAsync(TripPhotoScenario scenario, Guid id, DateTime noon)
    {
        using var response = await scenario.OwnerClient.PostAsync("/User/Visit/Edit", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Id"] = id.ToString(), ["Latitude"] = "35.30", ["Longitude"] = "25.16",
                ["ArrivedAtUtc"] = noon.ToString("yyyy-MM-ddTHH:mm"), ["EndedAtUtc"] = "" }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    /// <summary>Run expiry only for this fixture owner without touching global Visit data.</summary>
    private static Task NonmatchingPingAsync(ApplicationDbContext db, string owner)
    {
        var settings = Mock.Of<IApplicationSettingsService>(s =>
            s.GetSettings() == new ApplicationSettings { LocationTimeThresholdMinutes = 5 });
        var detector = new PlaceVisitDetectionService(db, settings, NullLogger<PlaceVisitDetectionService>.Instance);
        return detector.ProcessPingAsync(owner, new AutomaticVisitObservation(
            new Point(0, 0) { SRID = 4326 }, DateTime.UtcNow), 5);
    }
}
