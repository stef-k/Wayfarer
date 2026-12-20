using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Use the required viewer zone and take both generations from one selected history response.</summary>
    private static async Task<JsonElement> SelectedStop(HttpClient client, int id, int status = 200, string header = "1")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://wayfarer.test/api/location/history/{id}?viewerZone=UTC");
        request.Headers.Add(PhotoHeader + "Context", header);
        using var response = await client.SendAsync(request);
        Console.WriteLine($"history detail opt-in {(int)response.StatusCode}");
        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        if (status != 200) return default;
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, body.GetProperty("record").GetProperty("locationId").GetInt32());
        return JsonSerializer.SerializeToElement(new { kind = "location", id,
            instance = body.GetProperty("photoInstanceId").GetGuid(), version = body.GetProperty("photoVersion").GetGuid() });
    }

    /// <summary>Only attached scoped uses can be discovered. No page needs upstream service.</summary>
    private static async Task<JsonElement> StopPage(TripPhotoScenario s, HttpClient client, JsonElement target,
        string? cursor = null, int status = 200, string? error = null)
    {
        var subjectId = s.Trip.UserId;
        using var request = new HttpRequestMessage(HttpMethod.Post, Mobile + "/list")
        {
            Content = cursor == null ? JsonContent.Create(new { subjectId, target }) : JsonContent.Create(new { subjectId, target, cursor })
        };
        var calls = s.Provider.Credentials.Count;
        var body = await MobileJson(client, request, status, error);
        Assert.Equal(calls, s.Provider.Credentials.Count);
        if (status == 200)
        {
            Assert.True(JsonElement.DeepEquals(target, body.GetProperty("target")));
            foreach (var item in body.GetProperty("items").EnumerateArray())
                Assert.Equal(new[] { "useId", "state", "reference" }, item.EnumerateObject().Select(p => p.Name));
        }
        return body;
    }

    /// <summary>A private manual placement without GPS stays discoverable when the provider is offline.</summary>
    [PostgresFact]
    public async Task MobileTimelineManualOwnerOnly()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var stop = await StopAsync(db, s.Trip.UserId, PhotoTime);
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        var selection = await ManualSelectionAsync(s.OwnerClient);
        Assert.Equal("applied", (await TimelineEditAsync(s, stop.Id, "choose", selection)).State);
        var calls = s.Provider.Credentials.Count;
        var path = $"https://wayfarer.test/api/location/history/{stop.Id}?viewerZone=UTC";
        Assert.DoesNotContain("photoInstanceId", await owner.GetStringAsync(path));
        var target = await SelectedStop(owner, stop.Id);
        Assert.Equal(calls, s.Provider.Credentials.Count);
        var item = Assert.Single((await StopPage(s, owner, target)).GetProperty("items").EnumerateArray());
        await FetchMobile(s, owner, item, 400, "invalid_request", check: true);
        await FetchMobile(s, owner, item, 200, size: "preview");
        Assert.Empty(await VisitorPhotosAsync(s, stop.Id));
        await SelectedStop(s.OwnerClient, stop.Id, 401);
        s.Visitor.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        await SelectedStop(s.Visitor, stop.Id, 401);
        await SelectedStop(owner, stop.Id, 400, "2");
        s.Provider.Outage = true;
        await FetchMobile(s, owner, item, 503, "preview_unavailable");
        Assert.True(JsonElement.DeepEquals(target, await SelectedStop(owner, stop.Id)));
        await StopPage(s, owner, target);
        s.Provider.Outage = false;
        await FetchMobile(s, owner, item, 200);
    }
}
