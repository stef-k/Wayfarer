using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Planning;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    private const string OpenPath = "/api/trips/planning/schedule/v1/open";

    /// <summary>A later Museum visit follows its UUID through index shifts. Changes remain visible to the client.</summary>
    [PostgresFact]
    public async Task ScheduleOpenReturnsCurrentOccurrenceAndOwnerSnapshot()
    {
        var trip = await SeedAsync();
        var place = trip.Regions.Single().Places.First();
        var first = Plan().Entries.Single();
        var selected = new PlanningEntry(Guid.NewGuid(), new("at", new("date", "2027-08-03")), "Museum", AllocationMinutes: 0);
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        // A namesake with the same aggregate cannot replace the selected target.
        await db.Places.Where(p => p.RegionId == place.RegionId).ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, "Museum"));
        var key = new { tripId = trip.Id, trip.TripInstanceId, type = "place", place.Id, entryId = selected.Id };

        async Task<JsonElement> Current(params PlanningEntry[] entries)
        {
            var plan = new PlanningAggregate(1, entries);
            await db.Places.Where(p => p.Id == place.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Planning, plan));
            using var response = await client.PostAsJsonAsync(OpenPath, key);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("owner-schedule-1", body.GetProperty("contract").GetString());
            Assert.Equal("owner-photos-1", body.GetProperty("photoHints").GetString());
            Assert.Equal(trip.UserId, body.GetProperty("subjectId").GetString());
            Assert.Equal(trip.TripInstanceId, body.GetProperty("tripInstanceId").GetGuid());
            Assert.Equal(trip.Id, body.GetProperty("trip").GetProperty("id").GetGuid());
            Assert.True(PlanningCodec.Equal(plan, body.GetProperty("planning").GetProperty("places")
                .GetProperty(place.Id.ToString()).Deserialize<PlanningAggregate>(PlanningCodec.Json)));
            var target = body.GetProperty("target");
            Assert.Equal(place.Id, target.GetProperty("id").GetGuid());
            Assert.False(target.TryGetProperty("photoHint", out _));
            return Assert.Single(target.GetProperty("entries").EnumerateArray());
        }

        Assert.Equal(1, (await Current(first, selected)).GetProperty("index").GetInt32());
        await db.Trips.Where(t => t.Id == trip.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.IsPublic, false));
        var shifted = await Current(selected);
        Assert.Equal(0, shifted.GetProperty("index").GetInt32());
        Assert.Equal(selected, shifted.GetProperty("item").GetProperty("entry").Deserialize<PlanningEntry>(PlanningCodec.Json));
        var changed = await Current(selected with { Label = "Gallery" });
        Assert.Equal("Gallery", changed.GetProperty("item").GetProperty("entry").GetProperty("label").GetString());
        await db.Places.Where(p => p.Id == place.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Planning, Plan()));
        await db.Places.Where(p => p.RegionId == place.RegionId && p.Id != place.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Planning, new PlanningAggregate(1, new[] { selected })));
        using var missing = await client.PostAsJsonAsync(OpenPath, key);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Equal("{\"code\":\"selection_stale\"}", await missing.Content.ReadAsStringAsync());
    }

    /// <summary>Cookies cannot authorize a public root or override a foreign bearer. Null is an explicit choice.</summary>
    [PostgresFact]
    public async Task ScheduleOpenChecksBearerBeforeDisclosingDestination()
    {
        var trip = await SeedAsync();
        var other = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        var key = new { tripId = trip.Id, trip.TripInstanceId, type = "trip", trip.Id, entryId = (Guid?)null };
        using var cookie = await client.PostAsJsonAsync(OpenPath, key);
        Assert.Equal(HttpStatusCode.Unauthorized, cookie.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", other.UserId);
        using var foreign = await client.PostAsJsonAsync(OpenPath, key);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("{\"code\":\"destination_unavailable\"}", await foreign.Content.ReadAsStringAsync());
        Assert.True(foreign.Headers.CacheControl is { Private: true, NoStore: true });
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        using var omitted = await client.PostAsJsonAsync(OpenPath, new { key.tripId, key.TripInstanceId, key.type, key.Id });
        Assert.Equal(HttpStatusCode.BadRequest, omitted.StatusCode);
        using var stale = await client.PostAsJsonAsync(OpenPath, key with { TripInstanceId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var current = await client.PostAsJsonAsync(OpenPath, key);
        current.EnsureSuccessStatusCode();
        await db.ApiTokens.Where(t => t.UserId == trip.UserId).ExecuteDeleteAsync();
        using var revoked = await client.PostAsJsonAsync(OpenPath, key);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }
}
