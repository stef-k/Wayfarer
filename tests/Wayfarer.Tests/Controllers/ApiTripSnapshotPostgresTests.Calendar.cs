using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiTripSnapshotPostgresTests
{
    private const string CalendarPath = "/api/trips/planning/schedule/v1";

    /// <summary>A device with five downloads can browse all 100 roots, including the last matching page.</summary>
    [PostgresFact]
    public async Task ScheduleCalendarPagesWholeTargetsWithConstantQueryCount()
    {
        var user = await fixture.CreateUserAsync();
        await TokenAsync(user.Id);
        await using var db = fixture.CreateContext();
        var roots = Enumerable.Range(1, 100).Select(i => new Trip
        {
            Id = Guid.NewGuid(), UserId = user.Id, Name = $"Trip {i}",
            Planning = new(1, [new(Guid.NewGuid(), new("at", new("date", "2027-06-01")))])
        }).OrderBy(t => t.Id).ToArray();
        db.Trips.AddRange(roots);
        foreach (var trip in roots) fixture.RegisterTrip(trip.Id);
        await db.SaveChangesAsync();
        var gate = new ReadGate(pause: false);
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Id);

        async Task<Guid[]> Page(int page, int? next, Guid[]? selection = null, string? search = null)
        {
            gate.Commands.Clear();
            using var response = await client.PostAsJsonAsync(CalendarPath, new { from = "2027-06-01",
                to = "2027-06-30", tripIds = selection ?? [], page, search });
            using var json = await ReadJsonAsync(response);
            Assert.Equal(next, json.RootElement.GetProperty("nextPage").Deserialize<int?>());
            Assert.InRange(gate.Commands.Count, 1, 9);
            return json.RootElement.GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToArray();
        }

        var ids = roots.Select(t => t.Id).ToArray();
        var seen = new List<Guid>();
        for (var page = 1; page <= 9; page++) seen.AddRange(await Page(page, page < 9 ? page + 1 : null));
        Assert.Equal(ids, seen);
        Assert.Equal(ids[..5], await Page(1, null, ids[..5]));
        Assert.Equal(ids[12..24], await Page(2, null, ids[..24]));
        Assert.Empty(await Page(int.MaxValue, null));
        Assert.Equal(roots.Single(t => t.Name == "Trip 100").Id, Assert.Single(await Page(1, null, search: "Trip 100")));
        AssertNoWrites(gate);
    }
}
