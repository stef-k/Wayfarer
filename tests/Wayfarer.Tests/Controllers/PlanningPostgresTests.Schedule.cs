using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    /// <summary>A later batch carries a stay into April. The selection cannot widen active ownership.</summary>
    [PostgresFact]
    public async Task MyScheduleStreamsOnlyOwnedCandidatesUntilCompletion()
    {
        const string path = "/api/trips/planning/schedule";
        var trip = await SeedAsync();
        var foreign = await SeedAsync();
        await using var db = fixture.CreateContext();
        var extra = Enumerable.Range(1, 26).Select(i => new Wayfarer.Models.Trip {
            Id = Guid.NewGuid(), Name = $"Stop {i}", UserId = trip.UserId, Planning = Plan()
        }).OrderBy(t => t.Id).ToArray();
        Wayfarer.Models.Planning.PlanningAggregate stay = new(1, [new(Guid.NewGuid(), new("period",
            Start: new("known", new("date", "2027-01-02")), End: new("known", new("date", "2027-05-01"))), Kind: "stay")]);
        await db.Trips.Where(t => t.Id == trip.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.Planning, Plan()));
        await db.Regions.Where(r => r.TripId == trip.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Planning, stay));
        db.Trips.AddRange(extra);
        await db.SaveChangesAsync();
        foreach (var item in extra) fixture.RegisterTrip(item.Id);
        await using var app = await HostAsync(db);
        using var owner = app.GetTestClient();
        var body = new { trips = extra.Select(t => t.Id).Append(trip.Id).Append(foreign.Id).ToArray(), first = "2027-04", last = "2027-04" };
        using var anonymous = await owner.PostAsJsonAsync(path, body);
        Assert.False(anonymous.IsSuccessStatusCode);
        Assert.True(anonymous.Headers.CacheControl is { Private: true, NoStore: true });
        UserConnectionTokenHttpTests.Cookie(owner, app.Services, trip.UserId);
        using var response = await owner.PostAsJsonAsync(path, body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.DoesNotContain(foreign.Id.ToString(), text);
        var frames = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.Empty(frames[1].GetProperty("targets").EnumerateArray());
        Assert.Contains(frames.Skip(2), frame => frame.ToString().Contains("2027-01-02"));
        Assert.Equal(2, frames.Count(frame => frame.TryGetProperty("trips", out _)));
        Assert.True(frames[^1].GetProperty("complete").GetBoolean());
        using var all = await owner.PostAsJsonAsync(path, new { trips = Array.Empty<Guid>() });
        var inventory = await all.Content.ReadAsStringAsync();
        Assert.Contains(trip.Segments.Single().Id.ToString(), inventory);
        Assert.DoesNotContain(foreign.Id.ToString(), inventory);
        Assert.DoesNotContain("geometry", inventory, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Public visibility never grants Schedule access. Even refusals bypass shared caches.</summary>
    [PostgresFact]
    public async Task ScheduleRequiresActiveOwnerForEitherVisibility()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        var path = $"/api/trips/{trip.Id}/editor/planning/schedule";
        using var anonymous = await client.GetAsync(path);
        Assert.False(anonymous.IsSuccessStatusCode);
        Assert.True(anonymous.Headers.CacheControl is { Private: true, NoStore: true });
        UserConnectionTokenHttpTests.Cookie(client, app.Services, (await fixture.CreateUserAsync()).Id);
        using var other = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.True(other.Headers.CacheControl is { Private: true, NoStore: true });
        using var owner = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(owner, app.Services, trip.UserId);
        var before = await owner.GetByteArrayAsync($"/api/trips/{trip.Id}");
        var saved = Plan();
        // Match the protected writer's column-only update so fixture setup leaves public freshness alone.
        var region = trip.Regions.Single();
        var placeId = region.Places.First().Id;
        await db.Trips.Where(t => t.Id == trip.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Planning, saved));
        await db.Regions.Where(r => r.TripId == trip.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Planning, saved));
        await db.Places.Where(p => p.Id == placeId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Planning, saved));
        await db.Areas.Where(a => a.RegionId == region.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Planning, saved));
        await db.Segments.Where(t => t.TripId == trip.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Planning, saved));
        using var result = await owner.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.True(result.Headers.CacheControl is { Private: true, NoStore: true });
        var targets = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("targets");
        Assert.Equal(["trip", "region", "place", "place", "area", "segment"],
            targets.EnumerateArray().Select(t => t.GetProperty("type").GetString()));
        Assert.Equal(5, targets.EnumerateArray().Sum(t => t.GetProperty("entries").GetArrayLength()));
        Assert.Equal(before, await owner.GetByteArrayAsync($"/api/trips/{trip.Id}"));
        await db.Trips.Where(t => t.Id == trip.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsPublic, false));
        using var privateRead = await owner.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, privateRead.StatusCode);
        var user = await db.Users.FindAsync(trip.UserId);
        Assert.NotNull(user);
        user.IsActive = false;
        await db.SaveChangesAsync();
        using var inactive = await owner.GetAsync(path);
        Assert.False(inactive.IsSuccessStatusCode);
        Assert.True(inactive.Headers.CacheControl is { Private: true, NoStore: true });
    }

    /// <summary>Moving the last Place removes only the unused category, never saved Planning or Areas.</summary>
    [PostgresFact]
    public async Task ScheduleTracksUnassignedViewerDestinations()
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        await using var db = fixture.CreateContext();
        var shadow = new Wayfarer.Models.Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = trip.UserId, Name = "Unassigned Places" };
        var empty = new Wayfarer.Models.Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = trip.UserId, Name = "Empty" };
        db.Regions.AddRange(shadow, empty);
        await db.SaveChangesAsync();
        await using var app = await HostAsync(db);
        using var owner = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(owner, app.Services, trip.UserId);
        async Task<Dictionary<Guid, JsonElement>> ReadAsync() =>
            (await owner.GetFromJsonAsync<JsonElement>($"/api/trips/{trip.Id}/editor/planning/schedule"))
                .GetProperty("targets").EnumerateArray().ToDictionary(t => t.GetProperty("id").GetGuid());

        var place = db.Places.Where(p => p.Id == region.Places.First().Id);
        await place.ExecuteUpdateAsync(s => s.SetProperty(p => p.RegionId, shadow.Id));
        var populated = await ReadAsync();
        Assert.Contains(shadow.Id, populated.Keys);
        Assert.Contains(empty.Id, populated.Keys);
        await place.ExecuteUpdateAsync(s => s.SetProperty(p => p.RegionId, region.Id));
        Assert.DoesNotContain(shadow.Id, (await ReadAsync()).Keys);
        Assert.False(populated[shadow.Id].GetProperty("viewerMissing").GetBoolean());

        shadow.Planning = Plan();
        await db.SaveChangesAsync();
        Assert.True((await ReadAsync())[shadow.Id].GetProperty("viewerMissing").GetBoolean());
        var areaId = region.Areas.Single().Id;
        await db.Areas.Where(a => a.Id == areaId).ExecuteUpdateAsync(s => s.SetProperty(a => a.RegionId, shadow.Id));
        var retained = await ReadAsync();
        Assert.Equal(1, retained[shadow.Id].GetProperty("entries").GetArrayLength());
        Assert.True(retained[shadow.Id].GetProperty("viewerMissing").GetBoolean());
        Assert.True(retained[areaId].GetProperty("viewerMissing").GetBoolean());

        owner.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        using var calendar = await owner.PostAsJsonAsync(CalendarPath, new { from = "2027-03-01",
            to = "2027-03-31", tripIds = new[] { trip.Id }, includeLoose = true });
        calendar.EnsureSuccessStatusCode();
        var page = await calendar.Content.ReadFromJsonAsync<JsonElement>();
        var hidden = page.GetProperty("targets").EnumerateArray().Where(t =>
            t.GetProperty("details").TryGetProperty("viewerMissing", out var missing) && missing.GetBoolean()).ToArray();
        Assert.Equal(2, hidden.Length);
        foreach (var card in hidden)
        {
            using var refused = await owner.PostAsJsonAsync(OpenPath, new { tripId = trip.Id, trip.TripInstanceId,
                type = card.GetProperty("type"), id = card.GetProperty("id"),
                entryId = card.GetProperty("id").GetGuid() == shadow.Id ? shadow.Planning.Entries.Single().Id : (Guid?)null });
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }
    }
}
