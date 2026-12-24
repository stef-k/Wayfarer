using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Areas.Api.Controllers;
using Wayfarer.Models.Planning;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    private const string CalendarPath = "/api/trips/planning/schedule/v1";

    /// <summary>Only reliable continuous periods contribute interior days. A hidden stop remains searchable.</summary>
    [Fact]
    public void ScheduleCalendarSeparatesEndpointsAndComparesLongTrails()
    {
        var day = new ScheduleRange(new(2027, 6, 2), new(2027, 6, 2), []);
        ScheduleOccurrence Period(string zone) => ScheduleOccurrence.Read(new(Guid.NewGuid(), new("period",
            Start: new("known", new("dateTime", "2027-06-01T10:00", "UTC")),
            End: new("known", new("dateTime", "2027-06-03T10:00", zone)))));
        Assert.True(day.Includes(Period("UTC")));
        Assert.False(day.Includes(Period("Europe/Athens")));
        var anchors = Enumerable.Repeat<string?>("Port", 32).Append(null).Append("Lunch").ToArray();
        var card = new ScheduleCard(Guid.NewGuid(), Guid.NewGuid(), "Harbour", "segment", Guid.NewGuid(),
            null, null, Anchors: anchors);
        Assert.Null(card.Matches(day, "", default));
        Assert.NotNull(card.Matches(day with { IncludeLoose = true }, "port → lunch", default));
        var before = card.Project([]);
        anchors[^1] = "Crete";
        Assert.NotEqual(before.TextMatch!["anchors"], card.Project([]).TextMatch!["anchors"]);
    }

    /// <summary>Carry-in, month and loose membership precede search, with the same previews on deliberate open.</summary>
    [PostgresFact]
    public async Task ScheduleCalendarFiltersFullSourcesAndOpensEveryKind()
    {
        var trip = await SeedAsync();
        var foreign = await SeedAsync();
        await using var db = fixture.CreateContext();
        var place = trip.Segments.Single().FromPlaceId;
        var prefix = new string('α', 199) + "🚢";
        var night = new PlanningEntry(Guid.NewGuid(), new("at", new("dateTime", "2027-02-28T23:30")), "ΦΩΣ", AllocationMinutes: 90);
        var plan = new PlanningAggregate(1, [Plan().Entries.Single(), night,
            new(Guid.NewGuid(), new("unknown")), new(Guid.NewGuid(), new("at", new("date", "2027-03-02")))]);
        await db.Places.Where(p => p.Id == place).ExecuteUpdateAsync(set => set.SetProperty(p => p.Planning, plan)
            .SetProperty(p => p.Name, prefix + "Harbour").SetProperty(p => p.Notes, "not searchable"));
        await db.Segments.Where(s => s.TripId == trip.Id).ExecuteUpdateAsync(set => set.SetProperty(s => s.Mode, "walk"));
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);

        async Task<JsonElement[]> Read(string? search = null, bool includeLoose = true, Guid[]? selection = null)
        {
            using var response = await client.PostAsJsonAsync(CalendarPath, new { from = "2027-03-01", to = "2027-03-01",
                search, includeLoose, tripIds = selection ?? [foreign.Id, trip.Id, trip.Id] });
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("owner-schedule-1", body.GetProperty("contract").GetString());
            Assert.Equal(trip.UserId, body.GetProperty("subjectId").GetString());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("nextPage").ValueKind);
            return body.GetProperty("targets").EnumerateArray().ToArray();
        }

        Assert.Empty(await Read(selection: [foreign.Id]));
        Assert.Empty(await Read("not searchable"));
        Assert.Empty(await Read("Unlinked end"));
        Assert.Equal(2, Assert.Single(await Read(null, false)).GetProperty("entries").GetArrayLength());
        var hit = Assert.Single(await Read(" φώ\U0001D165ς "));
        Assert.Equal(1, Assert.Single(hit.GetProperty("entries").EnumerateArray()).GetProperty("index").GetInt32());
        Assert.Equal(2, (await Read("Harbour")).Length);
        Assert.Equal("segment", Assert.Single(await Read("walk")).GetProperty("type").GetString());
        var journey = Assert.Single(await Read("Harbour → Two"));
        var all = await Read("\u0301");
        Assert.Equal(6, all.Length);
        foreach (var target in all)
        {
            var entries = target.GetProperty("entries");
            Guid? entryId = null;
            if (entries.GetArrayLength() > 0)
            {
                Assert.Equal(3, entries.GetArrayLength());
                entryId = night.Id;
            }
            using var open = await client.PostAsJsonAsync(OpenPath, new { tripId = trip.Id, trip.TripInstanceId,
                type = target.GetProperty("type"), id = target.GetProperty("id"), entryId });
            open.EnsureSuccessStatusCode();
            var current = (await open.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("target");
            Assert.True(JsonElement.DeepEquals(entries.GetArrayLength() == 0 ? target : hit, current));
        }
        await db.Places.Where(p => p.Id == place).ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, prefix + "Crete"));
        var changed = Assert.Single(await Read("Crete → Two"));
        Assert.True(JsonElement.DeepEquals(journey.GetProperty("details"), changed.GetProperty("details")));
        Assert.False(JsonElement.DeepEquals(journey.GetProperty("textMatch"), changed.GetProperty("textMatch")));
    }

    /// <summary>Body-only private requests reject coercion, malformed authority and inactive credentials.</summary>
    [PostgresFact]
    public async Task ScheduleCalendarRejectsInvalidInputsPrivately()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        const string fields = "\"from\":\"0001-01-01\",\"to\":\"9999-12-31\",\"tripIds\":[]";
        async Task Check(int expected, string extra = "", string media = "application/json")
        {
            using var response = await client.PostAsync(CalendarPath, new StringContent("{" + fields + extra + "}", Encoding.UTF8, media));
            Assert.Equal((HttpStatusCode)expected, response.StatusCode);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        }
        await Check(401);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", new[] { "Bearer " + trip.UserId, "Bearer other" });
        await Check(401);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "invalid");
        await Check(401);
        client.DefaultRequestHeaders.Authorization = new("bEaReR", trip.UserId);
        await Check(200);
        foreach (var extra in new[] { ",\"page\":0", ",\"page\":\"1\"", ",\"tripIds\":[]", ",\"subjectId\":\"other\"", ",\"includeLoose\":null" })
            await Check(400, extra);
        await Check(415, media: "text/plain");
        await Check(413, new string(' ', 262144));
        await db.Users.Where(u => u.Id == trip.UserId).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, false));
        await Check(401);
    }
}
