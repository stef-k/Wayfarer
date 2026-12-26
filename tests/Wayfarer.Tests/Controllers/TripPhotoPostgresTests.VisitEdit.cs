using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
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
}
