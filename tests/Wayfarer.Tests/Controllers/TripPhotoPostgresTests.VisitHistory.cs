using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    private const string VisitApi = "https://wayfarer.test/api/mobile/visits/v1/";

    /// <summary>Check privacy on every success and refusal, including missing targets.</summary>
    private static async Task<JsonElement> VisitRead(HttpClient client, object body, string action = "history",
        int status = 200, string? code = null)
    {
        using HttpContent content = body is string raw ? new StringContent(raw, Encoding.UTF8, "application/json") : JsonContent.Create(body);
        using var response = await client.PostAsync(VisitApi + action, content);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.InRange(bytes.Length, 1, 4194304);
        var json = JsonSerializer.Deserialize<JsonElement>(bytes);
        Assert.Equal("owner-visits-1", json.GetProperty("contract").GetString());
        if (code != null)
        {
            Assert.Equal(2, json.EnumerateObject().Count());
            Assert.Equal(code, json.GetProperty("code").GetString());
        }
        return json;
    }

    /// <summary>Unlinked rows can share an instant. Each page must match the independent UUID slice.</summary>
    [PostgresFact]
    public async Task VisitHistoryTiedPages()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var rows = Enumerable.Range(0, 50).Select(_ => new PlaceVisitEvent
        {
            Id = Guid.NewGuid(), UserId = s.Trip.UserId, TripIdSnapshot = s.Trip.Id,
            ArrivedAtUtc = DateTime.UnixEpoch, LastSeenAtUtc = DateTime.UnixEpoch
        }).ToArray();
        db.AddRange(rows);
        await db.SaveChangesAsync();
        var ids = rows.Select(v => v.Id).OrderDescending().ToArray();
        for (var page = 1; page <= 4; page++)
        {
            var expected = ids.Skip(20 * (page - 1)).Take(20).ToArray();
            var web = await s.OwnerClient.GetFromJsonAsync<JsonElement>($"/api/Visit/search?page={page}");
            Assert.Equal(50, web.GetProperty("totalItems").GetInt32());
            Assert.Equal(expected, web.GetProperty("data").EnumerateArray().Select(v => v.GetProperty("id").GetGuid()));
            var mobile = await VisitRead(owner, page == 1 ? new { } : new { page });
            Assert.Equal(s.Trip.UserId, mobile.GetProperty("subjectId").GetString());
            Assert.Equal(page, mobile.GetProperty("page").GetInt32());
            Assert.Equal(20, mobile.GetProperty("pageSize").GetInt32());
            Assert.Equal(page < 3, mobile.GetProperty("hasMore").GetBoolean());
            Assert.Equal(expected, VisitIds(mobile));
        }
    }

    /// <summary>Keep order and duplicates visible in membership assertions.</summary>
    private static Guid[] VisitIds(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(v => v.GetProperty("visitId").GetGuid()).ToArray();

    /// <summary>Deleted roots, unknown associations and migration matches belong to different filter scopes.</summary>
    [PostgresFact]
    public async Task VisitHistoryRecordedAssociations()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var tripId = s.Trip.Id;
        var old = await JournalVisitAsync(db, s, place.Id, PhotoTime);
        await db.Trips.Where(t => t.Id == tripId).ExecuteDeleteAsync();
        var oldScope = new { tripId, tripInstanceId = s.Trip.TripInstanceId };
        await VisitRead(owner, oldScope, "progress", 404, "target_unavailable");
        var deleted = Assert.Single((await VisitRead(owner, oldScope)).GetProperty("items").EnumerateArray());
        Assert.Equal(old.Id, deleted.GetProperty("visitId").GetGuid());
        Assert.Equal(JsonValueKind.Null, deleted.GetProperty("placeId").ValueKind);
        var unknown = Unlinked(tripId, 1);
        var other = Unlinked(Guid.NewGuid(), 2);
        db.AddRange(unknown, other);
        await db.SaveChangesAsync();

        var current = new Trip { Id = tripId, UserId = s.Trip.UserId, Name = "Replacement" };
        db.Add(current);
        await db.SaveChangesAsync();
        Assert.NotEqual(oldScope.tripInstanceId, current.TripInstanceId);
        await VisitRead(owner, oldScope, "progress", 404, "target_unavailable");
        // Model the recorded pair produced by migration matching even with no surviving Place.
        var matched = Unlinked(tripId, 3);
        db.Add(matched);
        await db.SaveChangesAsync();
        var (_, replacement) = await s.AddPlanningAsync();
        var linked = await JournalVisitAsync(db, s, replacement.Id, PhotoTime.AddDays(4));
        var all = await VisitRead(owner, new { });
        Assert.Equal(new[] { linked.Id, matched.Id, other.Id, unknown.Id, old.Id }, VisitIds(all));
        Assert.Equal(JsonValueKind.Null, all.GetProperty("items")[3].GetProperty("tripInstanceId").ValueKind);
        Assert.Equal(new[] { linked.Id, matched.Id, unknown.Id, old.Id }, VisitIds(await VisitRead(owner, new { tripId })));
        Assert.Equal(new[] { old.Id }, VisitIds(await VisitRead(owner, oldScope)));
        var pair = await VisitRead(owner, new { tripId, current.TripInstanceId });
        Assert.Equal(new[] { linked.Id, matched.Id }, VisitIds(pair));
        Assert.Equal(JsonValueKind.Null, pair.GetProperty("items")[1].GetProperty("placeId").ValueKind);
        Assert.Empty(VisitIds(await VisitRead(owner, new { tripId, tripInstanceId = Guid.NewGuid() })));
        await VisitRead(owner, new { current.TripInstanceId }, "history", 400, "invalid_request");
        var progress = await VisitRead(owner, new { tripId, current.TripInstanceId }, "progress");
        Assert.Equal(1, progress.GetProperty("visitedPlaces").GetInt32());
        var indicator = Assert.Single(progress.GetProperty("places").EnumerateArray());
        Assert.Equal(replacement.Id, indicator.GetProperty("placeId").GetGuid());
        Assert.Equal(replacement.PhotoInstanceId, indicator.GetProperty("placeInstanceId").GetGuid());
        Assert.Equal(1, indicator.GetProperty("visitCount").GetInt32());

        PlaceVisitEvent Unlinked(Guid trip, int day) => new()
        {
            UserId = s.Trip.UserId, TripIdSnapshot = trip, ArrivedAtUtc = PhotoTime.AddDays(day).UtcDateTime,
            LastSeenAtUtc = PhotoTime.AddDays(day).UtcDateTime
        };
    }

    /// <summary>UTC midnight, literal labels and open status select a stay independently of its live Place.</summary>
    [PostgresFact]
    public async Task VisitHistoryCorrectionAndUnlink()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (_, place) = await s.AddPlanningAsync();
        var midnight = new DateTimeOffset(2021, 3, 5, 0, 0, 0, TimeSpan.Zero);
        var previous = await JournalVisitAsync(db, s, place.Id, midnight.AddTicks(-10));
        var stay = await JournalVisitAsync(db, s, place.Id, midnight, false);
        stay.PlaceNameSnapshot = "Museum%_";
        stay.RegionNameSnapshot = "Saved Coast";
        stay.NotesHtml = "<p>kept</p><script>hidden</script>";
        stay.Source = "manual";
        await db.SaveChangesAsync();
        await s.MovePinAsync(place.Id, 41);
        s.Provider.Outage = true;
        var filter = new { fromDate = "2021-03-05", toDate = "2021-03-05", status = "open",
            tripId = s.Trip.Id, placeName = "UM%_", regionName = "coast" };
        var selected = Assert.Single((await VisitRead(owner, filter)).GetProperty("items").EnumerateArray());
        Assert.Equal(stay.Id, selected.GetProperty("visitId").GetGuid());
        Assert.False(selected.TryGetProperty("notesHtml", out _));
        var earlier = await VisitRead(owner, new { toDate = "2021-03-04" });
        Assert.Equal(new[] { previous.Id }, VisitIds(earlier));
        Assert.Equal("2021-03-04T23:59:59.999999Z", earlier.GetProperty("items")[0].GetProperty("arrivedAtUtc").GetString());
        Assert.Equal(new[] { stay.Id }, VisitIds(await VisitRead(owner, new { fromDate = "2021-03-05", toDate = "9999-12-31" })));
        Assert.Empty(VisitIds(await VisitRead(owner, filter with { regionName = "Crete" })));
        Assert.Empty(VisitIds(await VisitRead(owner, filter with { placeName = "M_s%" })));
        var key = new { visitId = stay.Id, photoInstanceId = selected.GetProperty("photoInstanceId").GetGuid() };
        var detail = await VisitRead(owner, key, "open");
        Assert.Equal(35.30, detail.GetProperty("latitude").GetDouble(), 6);
        Assert.Equal(25.16, detail.GetProperty("longitude").GetDouble(), 6);
        Assert.Equal("Museum%_", detail.GetProperty("placeNameSnapshot").GetString());
        Assert.Equal("Saved Coast", detail.GetProperty("regionNameSnapshot").GetString());
        Assert.Equal("manual", detail.GetProperty("source").GetString());
        Assert.Equal("<p>kept</p>", detail.GetProperty("notesHtml").GetString());
        stay.NotesHtml = "<p>updated</p>";
        await db.SaveChangesAsync();
        var edited = await VisitRead(owner, key, "open");
        Assert.Equal(detail.GetProperty("photoVersion").GetGuid(), edited.GetProperty("photoVersion").GetGuid());
        Assert.Equal("<p>updated</p>", edited.GetProperty("notesHtml").GetString());
        stay.ArrivedAtUtc = midnight.AddDays(1).UtcDateTime;
        stay.EndedAtUtc = stay.ArrivedAtUtc.AddMinutes(2);
        await db.SaveChangesAsync();
        await db.Places.Where(p => p.Id == place.Id).ExecuteDeleteAsync();
        Assert.Empty(VisitIds(await VisitRead(owner, filter)));
        Assert.Equal(new[] { stay.Id, previous.Id }, VisitIds(await VisitRead(owner, new { status = "closed" })));
        var changed = await VisitRead(owner, key, "open");
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("placeId").ValueKind);
        Assert.Equal(35.30, changed.GetProperty("latitude").GetDouble(), 6);
        Assert.Equal(stay.EndedAtUtc, changed.GetProperty("endedAtUtc").GetDateTime());
        Assert.NotEqual(detail.GetProperty("photoVersion").GetGuid(), changed.GetProperty("photoVersion").GetGuid());
        db.Remove(stay);
        await db.SaveChangesAsync();
        await VisitRead(owner, key, "open", 404, "target_unavailable");
        stay.PlaceId = null;
        stay.PlaceLocationSnapshot = null;
        db.Add(stay);
        await db.SaveChangesAsync();
        await VisitRead(owner, key, "open", 404, "target_unavailable");
        var recreated = await VisitRead(owner, new { key.visitId }, "open");
        Assert.NotEqual(key.photoInstanceId, recreated.GetProperty("photoInstanceId").GetGuid());
        Assert.Equal(JsonValueKind.Null, recreated.GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, recreated.GetProperty("longitude").ValueKind);
        Assert.Empty(s.Provider.Credentials);
    }
}
