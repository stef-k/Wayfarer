using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Compare real editor summaries and lifetime-bound owner indicators through same-ID replacement.</summary>
    [PostgresFact]
    public async Task VisitProgressCurrentLinks()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        s.Provider.Outage = true;
        Assert.True(s.Trip.IsPublic);
        Assert.False(s.Trip.ShareProgressEnabled);
        var key = new { tripId = s.Trip.Id, s.Trip.TripInstanceId };
        await Check(0);
        var (_, first) = await s.AddPlanningAsync();
        var region = new Region { TripId = key.tripId, UserId = s.Trip.UserId, Name = "Unassigned Places" };
        var second = new Place { Region = region, UserId = s.Trip.UserId, Name = "Pier" };
        var third = new Place { Region = region, UserId = s.Trip.UserId, Name = "Port" };
        db.AddRange(second, third);
        await db.SaveChangesAsync();
        await Check(0, (first, 0), (second, 0), (third, 0));

        var stay = await JournalVisitAsync(db, s, second.Id, PhotoTime);
        stay.Source = "manual";
        await JournalVisitAsync(db, s, second.Id, PhotoTime.AddDays(1), closed: false);
        Assert.True((await VisitRead(owner, new { pageSize = 1 })).GetProperty("hasMore").GetBoolean());
        await Check(33.3, (first, 0), (second, 2), (third, 0));

        await db.Places.Where(p => p.Id == second.Id).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        var next = new Place { Id = second.Id, UserId = s.Trip.UserId, RegionId = region.Id, Name = "New pier" };
        db.Add(next);
        await db.SaveChangesAsync();
        Assert.NotEqual(second.PhotoInstanceId, next.PhotoInstanceId);
        var last = await JournalVisitAsync(db, s, first.Id, PhotoTime);
        await Check(33.3, (first, 1), (next, 0), (third, 0));
        await db.PlaceVisitEvents.Where(v => v.Id == last.Id).ExecuteDeleteAsync();
        await Check(0, (first, 0), (next, 0), (third, 0));
        Assert.Equal(2, VisitIds(await VisitRead(owner, key)).Length);
        Assert.Empty(s.Provider.Credentials);

        // Independent expected membership prevents coincident totals from concealing stale credits.
        async Task Check(double percent, params (Place Place, int Count)[] expected)
        {
            var json = await VisitRead(owner, key, "progress");
            var editor = (await ReadPhotoEditorAsync(s)).VisitProgress;
            Assert.Equal(s.Trip.UserId, json.GetProperty("subjectId").GetString());
            Assert.Equal(key.tripId, json.GetProperty("tripId").GetGuid());
            Assert.Equal(key.TripInstanceId, json.GetProperty("tripInstanceId").GetGuid());
            Assert.Equal(expected.Length, editor.TotalPlaces);
            Assert.Equal(expected.Count(x => x.Count > 0), editor.VisitedPlaces);
            Assert.Equal(percent, editor.PercentVisited);
            Assert.Equal(editor.TotalPlaces, json.GetProperty("totalPlaces").GetInt32());
            Assert.Equal(editor.VisitedPlaces, json.GetProperty("visitedPlaces").GetInt32());
            Assert.Equal(editor.PercentVisited, json.GetProperty("percentVisited").GetDouble());
            Assert.True(json.GetProperty("placesComplete").GetBoolean());
            foreach (var (place, count) in expected)
                Assert.Equal(count, editor.PlaceSummariesByPlaceId[place.Id].VisitCount);
            Assert.Equal(expected.OrderBy(x => x.Place.Id).Select(x => (x.Place.Id, x.Place.PhotoInstanceId, x.Count)),
                json.GetProperty("places").EnumerateArray().Select(Indicator));
        }
    }

    /// <summary>Read ordered identity pairs without collapsing duplicate rows.</summary>
    private static (Guid, Guid, int) Indicator(JsonElement item) =>
        (item.GetProperty("placeId").GetGuid(), item.GetProperty("placeInstanceId").GetGuid(), item.GetProperty("visitCount").GetInt32());

    /// <summary>One extra Place suppresses every badge while preserving all positive credit.</summary>
    [PostgresFact]
    public async Task VisitProgressIndicatorLimit()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var (region, first) = await s.AddPlanningAsync();
        var key = new { tripId = s.Trip.Id, s.Trip.TripInstanceId };
        await JournalVisitAsync(db, s, first.Id, PhotoTime);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."Places" ("Id", "RegionId", "UserId", "Name")
            SELECT gen_random_uuid(), {region.Id}, {s.Trip.UserId}, 'Stop' FROM generate_series(1,24999)
            """);
        var expected = await db.Places.Where(p => p.RegionId == region.Id).OrderBy(p => p.Id)
            .Select(p => new { p.Id, p.PhotoInstanceId }).ToArrayAsync();
        var full = await VisitRead(owner, key, "progress");
        Assert.True(full.GetProperty("placesComplete").GetBoolean());
        Assert.Equal(25000, full.GetProperty("totalPlaces").GetInt32());
        Assert.Equal(1, full.GetProperty("visitedPlaces").GetInt32());
        Assert.Equal(expected.Select(p => (p.Id, p.PhotoInstanceId, p.Id == first.Id ? 1 : 0)),
            full.GetProperty("places").EnumerateArray().Select(Indicator));

        var extra = new Place { RegionId = region.Id, UserId = s.Trip.UserId, Name = "Beyond" };
        db.Add(extra);
        await db.SaveChangesAsync();
        await JournalVisitAsync(db, s, extra.Id, PhotoTime);
        var totals = await VisitRead(owner, key, "progress");
        Assert.False(totals.GetProperty("placesComplete").GetBoolean());
        Assert.Equal(JsonValueKind.Null, totals.GetProperty("places").ValueKind);
        Assert.Equal(25001, totals.GetProperty("totalPlaces").GetInt32());
        Assert.Equal(2, totals.GetProperty("visitedPlaces").GetInt32());
        Assert.Equal(0, totals.GetProperty("percentVisited").GetDouble());
    }

    /// <summary>A public root never grants Progress to a different bearer or substitutes for a missing lifetime.</summary>
    [PostgresFact]
    public async Task VisitProgressRequiresExactOwnedRoot()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var other = await fixture.CreateUserAsync();
        var foreign = new Trip { Id = Guid.NewGuid(), UserId = other.Id, Name = "Shared", IsPublic = true };
        fixture.RegisterTrip(foreign.Id);
        db.Add(foreign);
        await db.SaveChangesAsync();
        var key = new { tripId = s.Trip.Id, s.Trip.TripInstanceId };
        await VisitRead(owner, new { key.tripId }, "progress", 400, "invalid_request");
        await VisitRead(owner, new { key.TripInstanceId }, "progress", 400, "invalid_request");
        await VisitRead(owner, key with { TripInstanceId = Guid.Empty }, "progress", 400, "invalid_request");
        await VisitRead(owner, "{}".PadRight(262145), "progress", 413, "request_too_large");
        await VisitRead(s.OwnerClient, key, "progress", 401, "unauthorized");
        await VisitRead(owner, key with { tripId = Guid.NewGuid() }, "progress", 404, "target_unavailable");
        await VisitRead(owner, new { tripId = foreign.Id, foreign.TripInstanceId }, "progress", 404, "target_unavailable");
    }
}
