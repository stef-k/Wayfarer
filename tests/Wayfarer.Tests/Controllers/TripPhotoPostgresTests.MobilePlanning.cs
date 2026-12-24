using System.Net.Http.Json;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Local context and discovery cover all independent attachments before any lazy provider work.</summary>
    [PostgresFact]
    public async Task MobilePlanningIncludesOnlyEligibleSavedUses()
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        var (region, place) = await s.AddPlanningAsync();
        await using var db = fixture.CreateContext();
        var shadow = new Region { TripId = s.Trip.Id, UserId = s.Trip.UserId, Name = "Unassigned Places" };
        var area = new Area { RegionId = region.Id, Geometry = new Polygon(new LinearRing(
            [new(1, 1), new(1, 2), new(2, 1), new(1, 1)])) { SRID = 4326 } };
        db.AddRange(shadow, area);
        await db.SaveChangesAsync();
        var root = s.Trip.Id;
        var empty = (await ContextAsync(owner, root)).GetProperty("trip");
        Assert.False(empty.TryGetProperty("photoHint", out _));
        Assert.Empty(await ListMobile(s, owner));
        await ListMobile(s, owner, "region", shadow.Id, shadow.PhotoInstanceId, 404, "target_unavailable");
        await ListMobile(s, owner, "segment", Guid.NewGuid(), Guid.NewGuid(), 404, "target_unavailable");
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        var targets = new[] { ("trip", root, s.Trip.TripInstanceId), ("trip-cover", root, s.Trip.TripInstanceId),
            ("region", region.Id, region.PhotoInstanceId), ("region-cover", region.Id, region.PhotoInstanceId),
            ("place", place.Id, place.PhotoInstanceId), ("area", area.Id, area.PhotoInstanceId) };
        foreach (var (kind, id, _) in targets)
        {
            var scope = kind == "trip" ? null : new PlanningPhotoScope(kind, id);
            await s.EditAsync(scope?.IsCover == true ? "cover-photo" : "add",
                selections: await s.SelectionsAsync(scope), scope: scope);
        }
        var calls = s.Provider.Credentials.Count;
        var graph = (await ContextAsync(owner, root)).GetProperty("trip");
        var regions = graph.GetProperty("regions").EnumerateArray().ToArray();
        var normal = regions.Single(r => r.GetProperty("id").GetGuid() == region.Id);
        Assert.False(regions.Single(r => r.GetProperty("id").GetGuid() == shadow.Id).TryGetProperty("photoInstanceId", out _));
        Assert.Equal(calls, s.Provider.Credentials.Count);
        // The selected Place and owner graph share one saved use, without live provider resolution.
        async Task<JsonElement> OpenPlace()
        {
            using var response = await owner.PostAsJsonAsync("/api/trips/planning/schedule/v1/open",
                new { tripId = root, s.Trip.TripInstanceId, type = "place", place.Id, entryId = (Guid?)null });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        using var calendar = await owner.PostAsJsonAsync("/api/trips/planning/schedule/v1", new
        {
            from = "2027-06-01", to = "2027-06-30", tripIds = new[] { root }, includeLoose = true
        });
        calendar.EnsureSuccessStatusCode();
        var page = await calendar.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("owner-photos-1", page.GetProperty("photoHints").GetString());
        foreach (var (kind, id, instance) in targets.Where(t => !t.Item1.EndsWith("-cover", StringComparison.Ordinal)))
        {
            var card = page.GetProperty("targets").EnumerateArray().Single(t =>
                t.GetProperty("type").GetString() == kind && t.GetProperty("id").GetGuid() == id);
            Assert.Equal(new PlanningPhotoHint(instance, true, kind is "trip" or "region"),
                card.GetProperty("photoHint").Deserialize<PlanningPhotoHint>(JsonSerializerOptions.Web));
        }
        var opened = await OpenPlace();
        Assert.True(JsonElement.DeepEquals(normal.GetProperty("places")[0].GetProperty("photoHint"),
            opened.GetProperty("target").GetProperty("photoHint")));
        Assert.Equal(calls, s.Provider.Credentials.Count);
        var uses = new HashSet<Guid>();
        foreach (var (kind, id, instance) in targets)
        {
            var item = kind switch
            {
                "place" => normal.GetProperty("places")[0],
                "area" => normal.GetProperty("areas")[0],
                _ => id == root ? graph : normal
            };
            Assert.Equal(instance, item.GetProperty("photoInstanceId").GetGuid());
            Assert.Equal(new PlanningPhotoHint(instance, true, kind is not ("place" or "area")),
                item.GetProperty("photoHint").Deserialize<PlanningPhotoHint>(JsonSerializerOptions.Web));
            var use = Assert.Single(await ListMobile(s, owner, kind, id, instance));
            Assert.True(uses.Add(use.GetProperty("useId").GetGuid()));
            await FetchMobile(s, owner, use, 200);
        }
        await s.SetPublicAsync(false);
        await FetchMobile(s, owner, Assert.Single(await ListMobile(s, owner)), 200);

        // A reused child ID cannot inherit retained authority even when the Trip stays the same.
        var old = Assert.Single(await ListMobile(s, owner, "place", place.Id, place.PhotoInstanceId));
        var replacement = Guid.NewGuid();
        s.Provider.PausePreview = () => db.Places.Where(p => p.Id == place.Id)
            .ExecuteUpdateAsync(q => q.SetProperty(p => p.PhotoInstanceId, replacement));
        await FetchMobile(s, owner, old, 409, "refresh_required");
        Assert.Empty(await ListMobile(s, owner, "place", place.Id, replacement));
        var refreshed = await OpenPlace();
        Assert.False(refreshed.GetProperty("target").TryGetProperty("photoHint", out _));
        var current = refreshed.GetProperty("trip").GetProperty("regions").EnumerateArray()
            .Single(r => r.GetProperty("id").GetGuid() == region.Id).GetProperty("places")[0];
        Assert.Equal(replacement, current.GetProperty("photoInstanceId").GetGuid());
    }

    /// <summary>Keep ordinary and filtered reads separate from authenticated root loss and session suspension.</summary>
    [PostgresFact]
    public async Task MobilePlanningDistinguishesRootLossAndCredentialLoss()
    {
        await using var s = await StartAsync();
        await using var other = await StartAsync();
        using var owner = await s.BearerAsync();
        using var foreign = await other.BearerAsync();
        var root = s.Trip.Id;
        var path = $"https://wayfarer.test/api/trips/{root}/planning";
        var before = await owner.GetStringAsync(path);
        Assert.DoesNotContain("photoInstanceId", before);
        using var comparison = new HttpRequestMessage(HttpMethod.Get, path + "?contract=trip-region-place-area-receipt-1");
        comparison.Headers.Add(PhotoHeader + "Context", "1");
        using var filtered = await owner.SendAsync(comparison);
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        Assert.False(filtered.Headers.Contains(PhotoHeader + "Contract"));
        Assert.DoesNotContain("photoHint", await filtered.Content.ReadAsStringAsync());
        var missing = await ContextAsync(owner, Guid.NewGuid(), 404, "target_unavailable");
        var denied = await ContextAsync(foreign, root, 404, "target_unavailable");
        Assert.Equal(missing.GetRawText(), denied.GetRawText());
        await ListMobile(s, foreign, status: 404, error: "target_unavailable");
        await ContextAsync(s.OwnerClient, root, 401, "unauthorized");
        await MobileJson(s.OwnerClient, new(HttpMethod.Get, Mobile), 401, "unauthorized");
        s.Visitor.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        await ContextAsync(s.Visitor, root, 401, "unauthorized");
        var marker = await MobileJson(s.Visitor, new(HttpMethod.Get, Mobile));
        Assert.Equal(s.Trip.UserId, marker.GetProperty("subjectId").GetString());
        Assert.Equal(new[] { "trip", "location", "visit" }, marker.GetProperty("domains").EnumerateArray().Select(d => d.GetString()));
        Assert.Empty(s.Provider.Credentials);
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        await s.EditAsync("add", selections: await s.SelectionsAsync());
        var item = Assert.Single(await ListMobile(s, owner));
        var calls = s.Provider.Credentials.Count;
        await FetchMobile(s, foreign, item, 404, "target_unavailable");
        await FetchMobile(s, s.OwnerClient, item, 401, "unauthorized");
        Assert.Equal(calls, s.Provider.Credentials.Count);
        await using var db = fixture.CreateContext();
        var user = db.Users.Where(u => u.Id == s.Trip.UserId);
        await user.ExecuteUpdateAsync(q => q.SetProperty(u => u.IsActive, false));
        await ContextAsync(owner, root, 401, "unauthorized");
        await MobileJson(owner, new(HttpMethod.Get, Mobile), 401, "unauthorized");
        await user.ExecuteUpdateAsync(q => q.SetProperty(u => u.IsActive, true));
        await db.ApiTokens.Where(t => t.UserId == s.Trip.UserId).ExecuteDeleteAsync();
        await ContextAsync(owner, root, 401, "unauthorized");
        await MobileJson(owner, new(HttpMethod.Get, Mobile), 401, "unauthorized");
        using var renewed = await s.BearerAsync();
        await ContextAsync(renewed, root);
    }

    /// <summary>Transport errors, invalid shapes and capacity never masquerade as an empty collection.</summary>
    [PostgresFact]
    public async Task MobileStrictInputAndAdmission()
    {
        await using var s = await StartAsync();
        using var client = await s.BearerAsync();
        using var head = await client.SendAsync(new(HttpMethod.Head, Mobile + "/preview"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, head.StatusCode);
        Assert.True(head.Headers.CacheControl?.NoStore);
        using var duplicate = new HttpRequestMessage(HttpMethod.Get, $"https://wayfarer.test/api/trips/{s.Trip.Id}/planning");
        duplicate.Headers.Add(PhotoHeader + "Context", new[] { "1", "1" });
        await MobileJson(client, duplicate, 400, "invalid_request", true);
        var credential = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = null;
        await MobileJson(client, new(HttpMethod.Get, Mobile), 401, "unauthorized");
        foreach (var bad in new[] { $"Basic {credential?.Parameter}", $"{credential}, {credential}", $"{credential} extra" })
        {
            using var invalid = new HttpRequestMessage(HttpMethod.Get, Mobile);
            invalid.Headers.TryAddWithoutValidation("Authorization", bad);
            await MobileJson(client, invalid, 401, "unauthorized");
        }
        client.DefaultRequestHeaders.Authorization = credential;
        await MobileJson(client, new(HttpMethod.Get, Mobile + "?query=1"), 400, "invalid_request");
        var json = TripPhotoStore.Json(new { subjectId = s.Trip.UserId,
            target = new MobilePhotoTarget("trip", s.Trip.Id, s.Trip.TripInstanceId, s.Trip.Id, s.Trip.TripInstanceId) });
        foreach (var body in new[] { json.Replace("subjectId", "SubjectId"), json.Replace("{\"subjectId", "{\"subjectId\":\"x\",\"subjectId"),
            json.Replace("target", "extra"), json.Replace("tripId", "other") })
            await MobileJson(client, new(HttpMethod.Post, Mobile + "/list") { Content = new StringContent(body, Encoding.UTF8, "application/json") },
                400, "invalid_request");
        await MobileJson(client, new(HttpMethod.Post, Mobile + "/list") { Content = new StringContent(json) }, 415, "unsupported_media_type");
        await MobileJson(client, new(HttpMethod.Post, Mobile + "/list") { Content = new StringContent(new string(' ', 16385), Encoding.UTF8, "application/json") },
            413, "request_too_large");
        foreach (var (size, check) in new[] { ("other", "1"), ("thumbnail", "1"), ("detail", "1, 1"), ("detail", "2") })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Mobile + "/preview");
            request.Headers.Add(PhotoHeader + "Size", size);
            request.Headers.Add(PhotoHeader + "Check", check);
            request.Headers.Add(PhotoHeader + "Reference", "proof");
            await MobileJson(client, request, 400, "invalid_request");
        }
        var held = new List<IDisposable>();
        try
        {
            for (var i = 0; i < 12; i++)
            {
                held.Add(MobilePhotoProtocol.Previews.TryAcquire(i < 4 ? s.Trip.UserId : $"other{i}", out _) ?? throw new InvalidOperationException());
                if (i is 3 or 11) await MobileJson(client, new(HttpMethod.Get, Mobile + "/preview"), i == 3 ? 429 : 503, "busy");
            }
            for (var i = 0; i < 16; i++)
                held.Add(ApiWorkAdmission.TokenLookups.TryAcquire("192.0.2.20", out _) ?? throw new InvalidOperationException());
            await ContextAsync(client, s.Trip.Id, 429, "busy");
        }
        finally { held.ForEach(permit => permit.Dispose()); }
        Assert.Empty(s.Provider.Credentials);
    }
}
