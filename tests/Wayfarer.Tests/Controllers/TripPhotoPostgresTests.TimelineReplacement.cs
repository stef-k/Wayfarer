using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>A private in-place replacement requires a fresh manual preview and remains an exact protected attempt.</summary>
    [PostgresFact]
    public async Task TimelinePrivateReplacementDoesNotOverwriteNewerWorkOnRetry()
    {
        await using var scenario = await StartAsync(new TimelineFixtureClock(PhotoTime.AddHours(2)));
        await using var db = fixture.CreateContext();
        var owner = scenario.Trip.UserId;
        await SetTimelineAsync(db, owner);
        var stop = await StopAsync(db, owner, PhotoTime);
        var client = scenario.OwnerClient;
        var asset = AddIndexed(scenario.Provider, PhotoTime);
        var original = scenario.Provider.Assets[asset];
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var unchanged = await ManualSelectionAsync(client);
        Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "choose", unchanged)).State);
        Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "share")).State);
        var retired = Assert.Single(await VisitorPhotosAsync(scenario, stop.Id));
        await scenario.AssertImageAsync(retired, HttpStatusCode.OK, conditional: false);
        await AssertReplacementChoiceRefusedAsync(client, stop.Id, unchanged);

        scenario.Provider.Assets[asset] = original with { Changed = true };
        await MatchingAsync(client, true);
        const string day = TimelineOwner + "/day?dateType=day&year=2026&month=10&day=29&timeBasis=viewer&viewerZone=Etc%2FUTC";
        var suggestion = Assert.Single((await ReadAsync<TimelinePhotoBatch>(client, day)).Photos);
        using var preview = await ReferenceAsync(client, TimelineOwner + "/preview", suggestion.Handle);
        preview.EnsureSuccessStatusCode();
        await AssertReplacementChoiceRefusedAsync(client, stop.Id, preview.Headers.GetValues("X-Wayfarer-Photo-Selection").Single());

        var review = await ReviewAsync(client, stop.Id, "choose", await ManualSelectionAsync(client));
        Assert.Equal("replace", review.GetProperty("kind").GetString());
        Assert.Equal(stop.Id, review.GetProperty("target").GetProperty("id").GetInt32());
        var failed = await PrepareTimelineAsync(client, review, false);
        scenario.Provider.Assets[asset] = original;
        Assert.Equal("photo-unavailable", (await SendTimelineAsync(client, failed)).Reason);
        Assert.Equal(retired, Assert.Single(await VisitorPhotosAsync(scenario, stop.Id)));

        scenario.Provider.Assets[asset] = original with { Changed = true };
        var attempt = await PrepareTimelineAsync(client, review, false);
        var stale = await PrepareTimelineAsync(client, review, false);
        var replaced = await SendTimelineAsync(client, attempt);
        Assert.Equal(("applied", "replace", stop.Id), (replaced.State, replaced.Kind, replaced.Location));
        Assert.False((await AddedPhotoAsync(client, stop.Id)).GetProperty("shared").GetBoolean());
        Assert.Empty(await VisitorPhotosAsync(scenario, stop.Id));

        var shared = await TimelineEditAsync(scenario, stop.Id, "share");
        var fresh = Assert.Single(await VisitorPhotosAsync(scenario, stop.Id));
        Assert.NotEqual(retired, fresh);
        Assert.Equal("placement-changed", (await SendTimelineAsync(client, stale)).Reason);
        var reads = scenario.Provider.Credentials.Count;
        Assert.Equal(replaced, await ReadAsync<TimelinePhotoOutcome>(client, TimelineOwner + "/receipt", attempt.Proof));
        Assert.Equal(replaced, await SendTimelineAsync(client, attempt));
        Assert.Equal(reads, scenario.Provider.Credentials.Count);
        var placement = await ReadAsync<JsonElement>(client, TimelineOwner + "/placement", replaced.Asset);
        Assert.Equal(stop.Id, placement.GetProperty("location").GetProperty("id").GetInt32());
        Assert.Equal(shared.SavedUse, placement.GetProperty("revision").GetGuid());
        Assert.Equal(fresh, Assert.Single(await VisitorPhotosAsync(scenario, stop.Id)));
        await scenario.AssertImageAsync(retired, HttpStatusCode.NotFound);
    }

    /// <summary>An unchanged selection or a preview from matching cannot enter replacement review.</summary>
    private static async Task AssertReplacementChoiceRefusedAsync(HttpClient client, int location, string selection)
    {
        var stop = (await ReadAsync<JsonElement>(client, $"{TimelineOwner}/stop/{location}")).GetProperty("stop");
        using var review = await client.PostAsJsonAsync(TimelineOwner + "/review", new
        {
            location, version = stop.GetProperty("version").GetGuid(), kind = "choose", handle = selection
        });
        Assert.Equal(HttpStatusCode.Conflict, review.StatusCode);
    }
}
