using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.VisitPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    private const string RecentVisits = "https://wayfarer.test/api/mobile/visits/recent";

    /// <summary>Compare routed discovery against the persisted owner row including trigger generations.</summary>
    private static async Task<JsonElement> SavedVisit(ApplicationDbContext db, PlaceVisitEvent visit)
    {
        var row = await new VisitPhotoStore(db).VisitAsync(visit.UserId, visit.Id, false, default);
        Assert.NotNull(row);
        return JsonSerializer.SerializeToElement(new { kind = "visit", row.Id, instance = row.Lifetime, row.Version },
            JsonSerializerOptions.Web);
    }

    /// <summary>Take context from the selected event and compare the ordinary representation.</summary>
    private static async Task<JsonElement> RecentVisit(HttpClient client, Guid id)
    {
        var ordinary = await client.GetFromJsonAsync<JsonElement>(RecentVisits);
        var original = Assert.Single(ordinary.GetProperty("visits").EnumerateArray());
        Assert.False(original.TryGetProperty("photoInstanceId", out _));
        Assert.False(original.TryGetProperty("photoVersion", out _));
        using var request = new HttpRequestMessage(HttpMethod.Get, RecentVisits + "?since=999");
        request.Headers.Add(PhotoHeader + "Context", "1");
        var body = await MobileJson(client, request);
        var selected = Assert.Single(body.GetProperty("visits").EnumerateArray());
        Assert.Equal(id, selected.GetProperty("visitId").GetGuid());
        foreach (var field in original.EnumerateObject())
            Assert.True(JsonElement.DeepEquals(field.Value, selected.GetProperty(field.Name)));
        return JsonSerializer.SerializeToElement(new { kind = "visit", id,
            instance = selected.GetProperty("photoInstanceId"), version = selected.GetProperty("photoVersion") });
    }

    /// <summary>Legacy polling remains independent of opt-in syntax, cookie conflict and membership.</summary>
    [PostgresFact]
    public async Task MobileVisitsContextRequiresOneVerifiedOwner()
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        using var ordinary = await owner.GetAsync(RecentVisits);
        ordinary.EnsureSuccessStatusCode();
        await Denied(owner, 403, "1");
        await s.GrantUserAsync();
        await Denied(owner, 400, "1", "1");
        await Denied(s.OwnerClient, 401, "1");
        s.Visitor.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        await Denied(s.Visitor, 401, "1");
        owner.DefaultRequestHeaders.Authorization = new("Basic", owner.DefaultRequestHeaders.Authorization?.Parameter);
        await Denied(owner, 401, "1");
        Assert.Empty(s.Provider.Credentials);

        // These failures belong to the existing recent feed, which retains its own error shape.
        static async Task Denied(HttpClient client, int status, params string[] headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, RecentVisits);
            request.Headers.Add(PhotoHeader + "Context", headers);
            using var response = await client.SendAsync(request);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        }
    }

    /// <summary>Two stays at the same Place remain distinct across outage and loss of the live link.</summary>
    [PostgresFact]
    public async Task MobileVisitsRecentAndHistorical()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var old = await JournalVisitAsync(db, s, place.Id, DateTimeOffset.UtcNow.AddYears(-3));
        s.Provider.Add();
        s.Provider.Add("/library/photos/Crete/post/ruins.jpg");
        await s.ConnectAsync("original-key");
        var catalog = await CatalogJournalAsync(s);
        await AddJournalAsync(s, old.Id, catalog[0]);
        var open = await JournalVisitAsync(db, s, place.Id, DateTimeOffset.UtcNow.AddMinutes(-3), false);
        await AddJournalAsync(s, open.Id, catalog[1]);
        var calls = s.Provider.Credentials.Count;
        var target = await RecentVisit(owner, open.Id);
        Assert.True(JsonElement.DeepEquals(await SavedVisit(db, open), target));
        Assert.Equal(calls, s.Provider.Credentials.Count);
        // Select the three-year-old stay through history and carry its exact lifetime through open.
        var page = await VisitRead(owner, new { status = "closed" });
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        var detail = await VisitRead(owner, new { visitId = item.GetProperty("visitId"),
            photoInstanceId = item.GetProperty("photoInstanceId") }, "open");
        var historical = JsonSerializer.SerializeToElement(new { kind = "visit", id = detail.GetProperty("visitId"),
            instance = detail.GetProperty("photoInstanceId"), version = detail.GetProperty("photoVersion") });
        Assert.True(JsonElement.DeepEquals(await SavedVisit(db, old), historical));
        Assert.Equal(calls, s.Provider.Credentials.Count);
        var first = Assert.Single((await StopPage(s, owner, historical)).GetProperty("items").EnumerateArray());
        var second = Assert.Single((await StopPage(s, owner, target)).GetProperty("items").EnumerateArray());
        var store = new VisitPhotoStore(db);
        Assert.Equal(Assert.Single(await store.AtAsync(old.UserId, old.Id, default)).Revision, first.GetProperty("useId").GetGuid());
        Assert.Equal(Assert.Single(await store.AtAsync(open.UserId, open.Id, default)).Revision, second.GetProperty("useId").GetGuid());
        await FetchMobile(s, owner, first, 200);
        await FetchMobile(s, owner, second, 200, size: "thumbnail");
        Assert.Empty(await JournalListingAsync(s.Visitor, s));
        await using var other = await StartAsync();
        await other.GrantUserAsync();
        using var foreign = await other.BearerAsync();
        Assert.Empty(VisitIds(await VisitRead(foreign, new { })));
        await VisitRead(foreign, new { visitId = old.Id }, "open", 404, "target_unavailable");
        await StopPage(other, foreign, historical, status: 404, error: "target_unavailable");
        await FetchMobile(s, foreign, first, 404, "target_unavailable");
        old.PlaceId = null;
        await db.SaveChangesAsync();
        await FetchMobile(s, owner, first, 409, "refresh_required");
        var unlinked = await SavedVisit(db, old);
        s.Provider.Outage = true;
        await FetchMobile(s, owner, second, 503, "preview_unavailable");
        Assert.True(JsonElement.DeepEquals(target, await RecentVisit(owner, open.Id)));
        var retained = (await StopPage(s, owner, unlinked)).GetProperty("items")[0];
        s.Provider.Outage = false;
        await FetchMobile(s, owner, retained, 200, size: "preview");
        await FetchMobile(s, owner, second, 200);
    }

    /// <summary>Exercise the Visit SQL boundary and reject a continuation for another stop or generation.</summary>
    [PostgresFact]
    public async Task MobileVisitsPageByRevision()
    {
        var clock = new TimelineFixtureClock(DateTimeOffset.UtcNow);
        await using var s = await StartAsync(clock);
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, s, place.Id, PhotoTime);
        var target = await SavedVisit(db, visit);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.visit_photo_placements (owner, connection, asset, revision, visit, digest, label, keep_private, area_rules)
            SELECT {visit.UserId}, gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), {visit.Id}, 'saved', 'Photo', true, gen_random_uuid()
            FROM generate_series(1,32)
            """);
        var store = new VisitPhotoStore(db);
        Assert.Equal(31, (await store.PageAsync(visit.UserId, visit.Id, Guid.Empty, default)).Count);
        var first = await StopPage(s, owner, target);
        Assert.Equal(30, first.GetProperty("items").GetArrayLength());
        var cursor = first.GetProperty("next").GetString();
        var last = await StopPage(s, owner, target, cursor);
        Assert.Equal(JsonValueKind.Null, last.GetProperty("next").ValueKind);
        var expected = await store.AtAsync(visit.UserId, visit.Id, default);
        Assert.Equal(expected.Select(u => u.Revision), new[] { first, last }
            .SelectMany(page => page.GetProperty("items").EnumerateArray()).Select(u => u.GetProperty("useId").GetGuid()));
        var stop = await StopAsync(db, visit.UserId, PhotoTime);
        await StopPage(s, owner, await SelectedStop(owner, stop.Id), cursor, 404, "target_unavailable");
        var before = clock.Now;
        clock.Now = before.AddMinutes(5);
        await StopPage(s, owner, target, cursor, 409, "refresh_required");
        clock.Now = before;
        visit.ArrivedAtUtc = visit.ArrivedAtUtc.AddMinutes(-1);
        await db.SaveChangesAsync();
        await StopPage(s, owner, await SavedVisit(db, visit), cursor, 409, "refresh_required");
        Assert.Empty(s.Provider.Credentials);
    }

    /// <summary>Only the Trip use admits retention. Removing a journal use leaves both independent uses intact.</summary>
    [PostgresFact]
    public async Task MobileVisitsIndependentDuringRemoval()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, s, place.Id, PhotoTime);
        var stop = await StopAsync(db, visit.UserId, PhotoTime);
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        await AddJournalAsync(s, visit.Id, (await CatalogJournalAsync(s)).Single());
        Assert.Single((await s.EditAsync("add", selections: await s.SelectionsAsync())).Changed);
        Assert.Equal("applied", (await TimelineEditAsync(s, stop.Id, "choose", await ManualSelectionAsync(s.OwnerClient))).State);
        var trip = Assert.Single(await ListMobile(s, owner));
        var location = (await StopPage(s, owner, await SelectedStop(owner, stop.Id))).GetProperty("items")[0];
        var target = await SavedVisit(db, visit);
        var item = (await StopPage(s, owner, target)).GetProperty("items")[0];
        await FetchMobile(s, owner, item, 400, "invalid_request", check: true);
        await FetchMobile(s, owner, item, 200);
        var destination = await JournalVisitAsync(db, s, place.Id, PhotoTime.AddDays(1));
        await AddJournalAsync(s, destination.Id, (await CatalogJournalAsync(s)).Single());
        await FetchMobile(s, owner, item, 409, "refresh_required");
        Assert.Empty((await StopPage(s, owner, target)).GetProperty("items").EnumerateArray());
        var moved = await SavedVisit(db, destination);
        var pending = (await StopPage(s, owner, moved)).GetProperty("items")[0];
        var remove = await JournalReviewAsync(s, destination.Id, "remove");
        s.Provider.PausePreview = async () =>
        {
            s.Provider.PausePreview = null;
            await ApplyJournalAsync(s, remove);
        };
        await FetchMobile(s, owner, pending, 409, "refresh_required");
        Assert.Empty((await StopPage(s, owner, moved)).GetProperty("items").EnumerateArray());
        await FetchMobile(s, owner, trip, 204, check: true);
        await FetchMobile(s, owner, location, 200);
    }

    /// <summary>Committed corrections and recreation defeat old references even with the same Visit ID.</summary>
    [PostgresFact]
    public async Task MobileVisitsRevalidateAfterProviderWait()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, s, place.Id, PhotoTime);
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        await AddJournalAsync(s, visit.Id, (await CatalogJournalAsync(s)).Single());
        var target = await SavedVisit(db, visit);
        var item = (await StopPage(s, owner, target)).GetProperty("items")[0];
        s.Provider.PausePreview = () => EditVisitNotesAsync(s, visit, visit.EndedAtUtc?.AddMinutes(1));
        await FetchMobile(s, owner, item, 409, "refresh_required");
        s.Provider.PausePreview = null;
        await StopPage(s, owner, target, status: 409, error: "refresh_required");
        var corrected = await SavedVisit(db, visit);
        var current = (await StopPage(s, owner, corrected)).GetProperty("items")[0];
        await FetchMobile(s, owner, current, 200);
        s.Provider.PausePreview = () => db.PlaceVisitEvents.Where(v => v.Id == visit.Id).ExecuteDeleteAsync();
        await FetchMobile(s, owner, current, 404, "target_unavailable");
        s.Provider.PausePreview = null;
        db.Entry(visit).State = EntityState.Added;
        await db.SaveChangesAsync();
        var replacement = await SavedVisit(db, visit);
        Assert.NotEqual(corrected.GetProperty("instance").GetGuid(), replacement.GetProperty("instance").GetGuid());
        await FetchMobile(s, owner, current, 409, "refresh_required");
        Assert.Empty((await StopPage(s, owner, replacement)).GetProperty("items").EnumerateArray());
        await AddJournalAsync(s, visit.Id, (await CatalogJournalAsync(s)).Single());
        var fresh = (await StopPage(s, owner, replacement)).GetProperty("items")[0];
        s.Provider.PreviewBody = TripPhotoImmichFixture.Image(true);
        await FetchMobile(s, owner, fresh, 409, "preview_changed");
        s.Provider.PausePreview = () => db.UserRoles.Where(r => r.UserId == visit.UserId).ExecuteDeleteAsync();
        await FetchMobile(s, owner, fresh, 403, "forbidden");
        await StopPage(s, owner, replacement, status: 403, error: "forbidden");
    }
}
