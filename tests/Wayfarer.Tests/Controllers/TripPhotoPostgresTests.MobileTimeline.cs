using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Services.TimelinePhotos;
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
        Assert.DoesNotContain("photoVersion", await s.OwnerClient.GetStringAsync(path));
        var target = await SelectedStop(owner, stop.Id);
        Assert.Equal(calls, s.Provider.Credentials.Count);
        var item = Assert.Single((await StopPage(s, owner, target)).GetProperty("items").EnumerateArray());
        await StopPage(s, owner, target, item.GetProperty("reference").GetString(), 404, "target_unavailable");
        await FetchMobile(s, owner, item, 400, "invalid_request", check: true);
        await FetchMobile(s, owner, item, 200, size: "preview");
        Assert.Empty(await VisitorPhotosAsync(s, stop.Id));
        await using var other = await StartAsync();
        await other.GrantUserAsync();
        using var foreign = await other.BearerAsync();
        await SelectedStop(foreign, stop.Id, 404);
        await StopPage(other, foreign, target, status: 404, error: "target_unavailable");
        await FetchMobile(s, foreign, item, 404, "target_unavailable");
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
        s.Provider.PausePreview = () => db.ApiTokens.Where(t => t.UserId == s.Trip.UserId).ExecuteDeleteAsync();
        await FetchMobile(s, owner, item, 401, "unauthorized");
    }

    /// <summary>Page past two boundaries using the PostgreSQL order, then reject reused or expired proofs.</summary>
    [PostgresFact]
    public async Task MobileTimelinePagesAreBoundedAndScoped()
    {
        var clock = new TimelineFixtureClock(DateTimeOffset.UtcNow);
        await using var s = await StartAsync(clock);
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var subject = s.Trip.UserId;
        var stop = await StopAsync(db, subject, PhotoTime);
        var target = await SelectedStop(owner, stop.Id);
        var other = await SelectedStop(owner, (await StopAsync(db, subject, PhotoTime.AddHours(1))).Id);
        // Send literal escapes so the serializer cannot replace an unpaired surrogate before routing.
        var query = JsonSerializer.Serialize(new { subjectId = subject, target });
        foreach (var body in new[]
        {
            query.Replace("\"location\"", "\"\\uD800\""),
            query[..^1] + ",\"cursor\":\"\\uD800\"}"
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Mobile + "/list")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            var error = await MobileJson(owner, request, 400, "invalid_request");
            Assert.Equal("""{"code":"invalid_request"}""", error.GetRawText());
        }
        Assert.Empty(s.Provider.Credentials);
        var empty = await StopPage(s, owner, target);
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("next").ValueKind);
        // Seed disconnected saved rows directly. No provider or editor loop is needed for pagination.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.timeline_photo_placements (owner, connection, asset, revision, location, digest, label)
            SELECT {subject}, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), {stop.Id}, 'saved', 'Photo'
            FROM generate_series(1,61)
            """);
        var store = new TimelinePhotoStore(db);
        var expected = await store.AtAsync(subject, stop.Id, false, default);
        Assert.Equal(31, (await store.PageAsync(subject, stop.Id, Guid.Empty, default)).Count);
        var seen = new List<Guid>();
        string? cursor = null;
        string? first = null;
        foreach (var count in new[] { 30, 30, 1 })
        {
            var page = await StopPage(s, owner, target, cursor);
            Assert.Equal(count, page.GetProperty("items").GetArrayLength());
            foreach (var item in page.GetProperty("items").EnumerateArray())
            {
                Assert.Equal("unavailable", item.GetProperty("state").GetString());
                Assert.Equal(JsonValueKind.Null, item.GetProperty("reference").ValueKind);
                seen.Add(item.GetProperty("useId").GetGuid());
            }
            cursor = page.GetProperty("next").GetString();
            Assert.Equal(count == 30, cursor != null);
            first ??= cursor;
        }
        Assert.Equal(expected.Select(u => u.Revision), seen);
        await StopPage(s, owner, other, first, 404, "target_unavailable");
        await FetchMobile(s, owner, JsonSerializer.SerializeToElement(new { useId = seen[0], reference = first }),
            404, "target_unavailable");
        await StopPage(s, owner, target, first + "x", 404, "target_unavailable");
        clock.Now = clock.Now.AddMinutes(5);
        await StopPage(s, owner, target, first, 409, "refresh_required");
        stop.LocalTimestamp = stop.LocalTimestamp.AddMinutes(1);
        await db.SaveChangesAsync();
        await StopPage(s, owner, target, first, 409, "refresh_required");
        Assert.Empty(s.Provider.Credentials);
    }

    /// <summary>Correction, movement, removal and repeated IDs each require current placement evidence.</summary>
    [PostgresFact]
    public async Task MobileTimelineRechecksPlacementThroughRecreation()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var a = await StopAsync(db, s.Trip.UserId, PhotoTime);
        var b = await StopAsync(db, s.Trip.UserId, PhotoTime.AddHours(1));
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        var selection = await ManualSelectionAsync(s.OwnerClient);
        Assert.Equal("applied", (await TimelineEditAsync(s, a.Id, "choose", selection)).State);
        var target = await SelectedStop(owner, a.Id);
        var original = (await StopPage(s, owner, target)).GetProperty("items")[0];
        s.Provider.PausePreview = async () =>
        {
            s.Provider.PausePreview = null;
            a.LocalTimestamp = a.LocalTimestamp.AddMinutes(1);
            await db.SaveChangesAsync();
        };
        await FetchMobile(s, owner, original, 409, "refresh_required");
        await StopPage(s, owner, target, status: 409, error: "refresh_required");
        var corrected = await SelectedStop(owner, a.Id);
        Assert.Equal(target.GetProperty("instance").GetGuid(), corrected.GetProperty("instance").GetGuid());
        Assert.NotEqual(target.GetProperty("version").GetGuid(), corrected.GetProperty("version").GetGuid());
        var retained = (await StopPage(s, owner, corrected)).GetProperty("items")[0];
        await FetchMobile(s, owner, retained, 200);
        Assert.Equal("move", (await TimelineEditAsync(s, b.Id, "choose", selection)).Kind);
        await FetchMobile(s, owner, retained, 409, "refresh_required");
        Assert.Empty((await StopPage(s, owner, corrected)).GetProperty("items").EnumerateArray());
        var moved = await SelectedStop(owner, b.Id);
        var previous = (await StopPage(s, owner, moved)).GetProperty("items")[0];
        Assert.Equal("applied", (await TimelineEditAsync(s, b.Id, "remove")).State);
        Assert.Empty((await StopPage(s, owner, moved)).GetProperty("items").EnumerateArray());
        Assert.Equal("applied", (await TimelineEditAsync(s, b.Id, "choose", selection)).State);
        await FetchMobile(s, owner, previous, 409, "refresh_required");
        var replacement = (await StopPage(s, owner, moved)).GetProperty("items")[0];
        await FetchMobile(s, owner, replacement, 200);
        db.Remove(b);
        await db.SaveChangesAsync();
        await FetchMobile(s, owner, replacement, 404, "target_unavailable");
        db.Add(b);
        await db.SaveChangesAsync();
        var recreated = await SelectedStop(owner, b.Id);
        Assert.NotEqual(moved.GetProperty("instance").GetGuid(), recreated.GetProperty("instance").GetGuid());
        await StopPage(s, owner, moved, status: 409, error: "refresh_required");
        await FetchMobile(s, owner, replacement, 409, "refresh_required");
        Assert.Empty((await StopPage(s, owner, recreated)).GetProperty("items").EnumerateArray());
    }

    /// <summary>Visitor gates are independent of bearer access. Even a confirmed change needs current role.</summary>
    [PostgresFact]
    public async Task MobileTimelineSharingAndWithdrawal()
    {
        await using var s = await StartAsync(new TimelineFixtureClock(PhotoTime.AddHours(2)));
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var subject = s.Trip.UserId;
        await SetTimelineAsync(db, subject);
        var stop = await StopAsync(db, subject, PhotoTime);
        AddIndexed(s.Provider, PhotoTime);
        await s.ConnectAsync("original-key");
        await s.RulesAsync(true);
        var selection = await ManualSelectionAsync(s.OwnerClient);
        Assert.Equal("applied", (await TimelineEditAsync(s, stop.Id, "choose", selection)).State);
        Assert.Equal("applied", (await TimelineEditAsync(s, stop.Id, "share")).State);
        var warm = Assert.Single(await VisitorPhotosAsync(s, stop.Id));
        await s.AssertImageAsync(warm, HttpStatusCode.OK, conditional: false);
        var target = await SelectedStop(owner, stop.Id);
        var use = (await StopPage(s, owner, target)).GetProperty("items")[0];
        await db.Users.Where(u => u.Id == subject).ExecuteUpdateAsync(q => q.SetProperty(u => u.IsTimelinePublic, false));
        await s.AssertImageAsync(warm, HttpStatusCode.NotFound);
        await FetchMobile(s, owner, use, 200);
        await SetTimelineAsync(db, subject);
        await s.AssertImageAsync(warm, HttpStatusCode.OK);
        Assert.Equal("applied", (await TimelineEditAsync(s, stop.Id, "unshare")).State);
        await s.AssertImageAsync(warm, HttpStatusCode.NotFound);
        var current = (await StopPage(s, owner, target)).GetProperty("items")[0];
        await FetchMobile(s, owner, current, 200, size: "thumbnail");
        s.Provider.PreviewBody = TripPhotoImmichFixture.Image(true);
        await FetchMobile(s, owner, current, 409, "preview_changed");
        s.Provider.PausePreview = () => db.UserRoles.Where(r => r.UserId == subject).ExecuteDeleteAsync();
        await FetchMobile(s, owner, current, 403, "forbidden");
        await SelectedStop(owner, stop.Id, 403);
        await StopPage(s, owner, target, status: 403, error: "forbidden");
        await FetchMobile(s, owner, current, 403, "forbidden");
    }
}
