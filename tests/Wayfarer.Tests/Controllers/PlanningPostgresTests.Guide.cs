using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Planning;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    /// <summary>Exercise real permits, server previews and public bytes across independent review sessions.</summary>
    [PostgresFact]
    public async Task GuideOnlyMovesOnExplicitConsent()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var reader = app.GetTestClient();
        using var client = app.GetTestClient();
        var route = $"/api/trips/{trip.Id}/editor/guide";
        var url = $"/Public/Trips/{trip.Id}/schedule";
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
        Assert.False((await reader.PostAsJsonAsync(route + "/operations", new { })).IsSuccessStatusCode);
        UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        var identity = new TripMetadataIdentity(TripMetadataIdentity.StructureVersion, trip.UserId, "web",
            "guide-save", trip.Id, "", Guid.Empty, default) { Target = new("trip", trip.Id) };
        async Task<Func<Task<HttpResponseMessage>>> Review(string mode, params int[] selected)
        {
            var response = await client.GetAsync(route);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            var review = await response.Content.ReadFromJsonAsync<JsonElement>();
            var choices = review.GetProperty("rows").EnumerateArray().Select(row =>
            {
                var index = int.Parse(row.GetProperty("label").GetString()![^1..]);
                return new { index, key = row.GetProperty("key").GetString() };
            }).Where(x => selected.Contains(x.index)).Select(x =>
                new { x.key, update = true, clock = mode == "times" && x.index != 0, until = false }).ToArray();
            var snapshot = review.GetProperty("snapshot").GetString();
            string? preview = null;
            if (mode != "hidden")
            {
                var proposal = await client.PostAsJsonAsync(route + "/preview", new { snapshot, mode, choices });
                proposal.EnsureSuccessStatusCode();
                preview = (await proposal.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("preview").GetString();
            }
            return await TripMetadataReceiptHttp.PrepareTypedAsync(client, identity, HttpMethod.Patch, route,
                JsonSerializer.Serialize(new { snapshot, mode, choices, preview }));
        }
        var root = await db.Trips.SingleAsync(t => t.Id == trip.Id);
        PlanningEntry Stop(int day, string clock) => new(Guid.NewGuid(),
            new("at", new("dateTime", $"2027-06-{day:00}T{clock}")), "PRIVATE-" + (day - 9));
        var museum = Stop(10, "10:00");
        var lunch = Stop(11, "13:00");
        var ferry = Stop(12, "17:00");
        root.Planning = new(1, [museum, lunch, ferry]);
        await db.SaveChangesAsync();
        var publish = await Review("times", 1, 2, 3);
        await TripMetadataReceiptHttp.StructureResultAsync(await publish());
        var first = await reader.GetStringAsync(url);
        Assert.DoesNotContain("PRIVATE", first);
        Assert.DoesNotContain("2027", first);
        Assert.DoesNotContain(museum.Id.ToString(), first);
        Assert.Contains("17:00", first);
        var stale = await Review("times", 1, 2);
        var appointment = Stop(9, "08:00");
        root.Planning = new(1, [appointment, museum, lunch, ferry]);
        await db.SaveChangesAsync();
        Assert.Equal(first, await reader.GetStringAsync(url));
        Assert.Equal(HttpStatusCode.Conflict, (await stale()).StatusCode);
        root.Planning = new(1, [appointment, museum, lunch, ferry with { When = Stop(12, "18:00").When }]);
        await db.SaveChangesAsync();
        var other = await Review("days", 1);
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("times", 1, 2, 3))());
        Assert.Equal(first.Replace("17:00", "18:00"), await reader.GetStringAsync(url));
        Assert.Equal(HttpStatusCode.Conflict, (await other()).StatusCode);
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("times", 0, 1, 2, 3))());
        Assert.DoesNotContain("08:00", await reader.GetStringAsync(url));
        await TripMetadataReceiptHttp.StructureResultAsync(await (await Review("days", 0, 1, 3))());
        var days = await reader.GetFromJsonAsync<JsonElement[]>(url);
        Assert.Equal([1, 2, 4], days!.Select(d => d.GetProperty("day").GetInt32()));
        Assert.DoesNotContain("18:00", await reader.GetStringAsync(url));
        var revoke = await Review("hidden");
        await TripMetadataReceiptHttp.StructureResultAsync(await revoke());
        await TripMetadataReceiptHttp.StructureResultAsync(await publish());
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url)).StatusCode);
    }
}
