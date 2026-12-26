using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Only the authored archive image signals an omission, independently of private and live photos.</summary>
    [PostgresFact]
    public async Task OfflineDownload_LeavesPhotoAuthorityAndProviderAlone()
    {
        await using var scenario = await StartAsync();
        await EnableCoverPhotosAsync(scenario);
        var id = scenario.Trip.Id;
        await ShareCoverAsync(scenario, new PlanningPhotoScope("trip-cover", id));
        await scenario.EditAsync("add", selections: await scenario.SelectionsAsync());
        Assert.False(Assert.Single((await scenario.OwnerAsync()).Photos).Shared);
        var visitor = scenario.Visitor;
        using var detail = await visitor.GetAsync($"/api/trips/{id}");
        using var publicJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var live = publicJson.RootElement.GetProperty("liveCoverPreviewUrl").GetString();
        Assert.False(string.IsNullOrEmpty(live));
        var caller = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext();
        db.ApiTokens.Add(new ApiToken { UserId = caller.Id, User = null!, Name = "Traveller", TokenHash = ApiTokenService.HashToken(caller.Id) });
        var trip = await db.Trips.SingleAsync(t => t.Id == id);
        trip.ContributionPolicy = "CC0-1.0";
        var prefixed = $"https://wayfarer.test/deployment{live.ToUpperInvariant()}";
        var member = $"/api/mobile/groups/{id}/members/local%2Fuser/photo/{Guid.NewGuid():N}";
        trip.Notes = $"""<img src="{prefixed}"><a href="{live}">Beach</a><a href="{member}">Member</a>""";
        await db.SaveChangesAsync();
        var calls = scenario.Provider.Credentials.Count;
        visitor.DefaultRequestHeaders.Remove("Cookie");
        visitor.DefaultRequestHeaders.Authorization = new("Bearer", caller.Id);
        visitor.DefaultRequestHeaders.Add("X-Wayfarer-Offline-Source", detail.Headers.GetValues("X-Wayfarer-Offline-Source"));
        var path = $"https://wayfarer.test/api/trips/{id}/offline";
        using var response = await visitor.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.False(json.RootElement.GetProperty("mediaOmitted").GetBoolean());
        Assert.Equal("BeachMember", json.RootElement.GetProperty("trip").GetProperty("notes").GetString());
        Assert.DoesNotContain(live, text);
        Assert.DoesNotContain("photoHint", text);
        Assert.DoesNotContain("photoInstanceId", text);

        // Refresh the same lifetime with an ordinary archive credit and exactly one authored image.
        const string archive = "https://archive.example.org/trip-photos/crete";
        const string index = "https://archive.example.org/members/crete/photo/index";
        trip.Credits = TripCreditCodec.Read($$"""[{"sourceTitle":"Archive","sourceUrl":"{{archive}}"}]""");
        trip.Notes = $"""
            <p><a href="{archive}">Archive</a><img src="{archive}.jpg"><a href="{index}">Index</a></p>
            <p><a href="/deployment/Timeline-Photos/owner/day">Day</a><a href="{archive}?signature=private">Signed</a></p>
            """;
        await db.SaveChangesAsync();
        var refresh = await visitor.GetFromJsonAsync<JsonElement>(path);
        var graph = refresh.GetProperty("trip");
        Assert.Equal(archive, graph.GetProperty("credits")[0].GetProperty("sourceUrl").GetString());
        Assert.Equal($"""<p><a href="{archive}">Archive</a><a href="{index}">Index</a></p>""" + "\n<p>DaySigned</p>",
            graph.GetProperty("notes").GetString());
        Assert.True(refresh.GetProperty("mediaOmitted").GetBoolean());

        // A genuine live URL in required attribution must still refuse the entire candidate.
        trip.Credits = [trip.Credits[0] with { SourceUrl = prefixed }];
        await db.SaveChangesAsync();
        using var refused = await visitor.GetAsync(path);
        Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(calls, scenario.Provider.Credentials.Count);
    }
}
