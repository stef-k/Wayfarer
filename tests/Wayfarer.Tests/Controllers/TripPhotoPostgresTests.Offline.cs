using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Util;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>A real private attachment and a shared live cover neither signal omissions nor trigger provider work.</summary>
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
        trip.Notes = $"<img src=\"https://wayfarer.test{live}\"><a href=\"{live}\">Beach</a>";
        await db.SaveChangesAsync();
        var calls = scenario.Provider.Credentials.Count;
        visitor.DefaultRequestHeaders.Remove("Cookie");
        visitor.DefaultRequestHeaders.Authorization = new("Bearer", caller.Id);
        visitor.DefaultRequestHeaders.Add("X-Wayfarer-Offline-Source", detail.Headers.GetValues("X-Wayfarer-Offline-Source"));
        using var response = await visitor.GetAsync($"https://wayfarer.test/api/trips/{id}/offline");
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        Assert.False(json.RootElement.GetProperty("mediaOmitted").GetBoolean());
        Assert.Equal("Beach", json.RootElement.GetProperty("trip").GetProperty("notes").GetString());
        Assert.DoesNotContain(live, text);
        Assert.DoesNotContain("photoHint", text);
        Assert.DoesNotContain("photoInstanceId", text);
        Assert.Equal(calls, scenario.Provider.Credentials.Count);
    }
}
