using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Planning;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Use the role-aware HTTPS host with a monitored provider and a separate cookie editor.</summary>
    [PostgresFact]
    public async Task MobileCheckReconstructsWebAndReopensStaleMovementOnly()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        await s.SetPublicAsync(false);
        var (region, place) = await s.AddPlanningAsync();
        var (_, destination) = await s.AddPlanningAsync();
        var trip = s.Trip;
        await using var db = fixture.CreateContext();
        PlanningAggregate Rough() => new(1, [new(Guid.NewGuid(), new("at", new("month", "2027-03")))]);
        var segment = new Segment { TripId = trip.Id, UserId = trip.UserId, FromPlaceId = place.Id,
            ToPlaceId = destination.Id, Mode = "walk", EstimatedDurationSource = EstimatedDurationSource.Manual,
            EstimatedDuration = TimeSpan.FromMinutes(45), Planning = Rough() };
        db.AddRange(segment, new Area { RegionId = region.Id, Planning = Rough(),
            Geometry = new Polygon(new LinearRing([new(1, 1), new(1, 2), new(2, 1), new(1, 1)])) { SRID = 4326 } });
        var departure = new PlanningEntry(Guid.NewGuid(), new("at", new("dateTime", "2027-03-02T14:00", "UTC")), AllocationMinutes: 0);
        var visits = new PlanningAggregate(1, [departure, Rough().Entries.Single()]);
        (await db.Trips.SingleAsync(t => t.Id == trip.Id)).Planning = Rough();
        (await db.Regions.SingleAsync(r => r.Id == region.Id)).Planning = Rough();
        (await db.Places.SingleAsync(p => p.Id == place.Id)).Planning = visits;
        (await db.Places.SingleAsync(p => p.Id == destination.Id)).Planning = Rough();
        await db.SaveChangesAsync();

        using var owner = await s.BearerAsync();
        var root = $"https://wayfarer.test/api/trips/{trip.Id}";
        async Task<PlanningCheckResult> Compare(object setup)
        {
            using var response = await owner.PostAsJsonAsync(root + "/planning/check", setup);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            Assert.Null(response.Headers.ETag);
            var body = (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("mobile-planning-check-1", body["contract"]!.GetValue<string>());
            var lists = body["parentWindowLists"]!.AsArray();
            Assert.Equal(3, lists.Count);
            foreach (var row in body["inventory"]!.AsArray().Select(n => n!.AsObject()))
            {
                Assert.False(row.ContainsKey("parentWindows"));
                var index = row["parentWindowListIndex"]!.GetValue<int>();
                row.Remove("parentWindowListIndex");
                row.Add("parentWindows", lists[index]!.DeepClone());
            }
            body.Remove("parentWindowLists");
            body["contract"] = "planning-check-1";
            using var web = await s.OwnerClient.PostAsJsonAsync(root + "/editor/planning/check", setup);
            Assert.True(JsonNode.DeepEquals(body, await web.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonObject>()));
            return body.Deserialize<PlanningCheckResult>(JsonSerializerOptions.Web)!;
        }

        var first = await Compare(new { });
        Assert.Equal(5, first.Inventory.Select(i => i.Kind).Distinct().Count());
        var from = first.Inventory.Single(i => i.Entry.Id == departure.Id);
        var to = first.Inventory.Single(i => i.TargetId == destination.Id);
        Assert.Equal(new[] { "trip", "region" }, from.ParentWindows.Select(k => k.Split('/')[0]));
        var display = await Compare(new PlanningCheckSetup
        {
            Selection = [from.Key, to.Key], SingleTraveller = true,
            Transfers = [new(from.Key, to.Key, segment.Id, ArrivalDeadline: new("dateTime", "2027-03-02T14:30", "UTC"))]
        });
        var shown = Assert.Single(display.MovementEvidence);
        var confirm = display.Setup with { Transfers = [display.Setup.Transfers.Single() with
            { Relevant = true, Dependency = shown.Dependency, Allowance = "none", Connection = "none" }] };
        var checkedPlan = await Compare(confirm);
        Assert.Contains(checkedPlan.Findings, f => f.Movement?.Deadline != null && f.Result is { Status: "risk", Minutes: 15 });
        Assert.Contains(checkedPlan.Findings, f => f.Movement is { Deadline: null } && f.Result.Status == "unknown");
        Assert.Contains(checkedPlan.Findings, f => f.Result.Status == "excluded");
        segment.Mode = "cycle";
        await db.SaveChangesAsync();
        var stale = await Compare(confirm);
        Assert.NotEqual(shown.Dependency, stale.MovementEvidence.Single().Dependency);
        Assert.True(stale.Setup.Transfers.Single() is { Relevant: false, Allowance: "unknown", Connection: "unknown" });
        Assert.Contains(stale.Invalidated, i => i.Contains("Movement"));
        Assert.Contains("Single-traveller premise", stale.Reused);
        Assert.True(PlanningCodec.Equal(visits, (await db.Places.AsNoTracking().SingleAsync(p => p.Id == place.Id)).Planning));
        Assert.Empty(s.Provider.Credentials);
    }

    /// <summary>Check refusals disclose no assessment or validator, including a supported long Place name.</summary>
    [PostgresFact]
    public async Task MobileCheckRequiresOwnerAndBoundsBothBodies()
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        var path = $"https://wayfarer.test/api/trips/{s.Trip.Id}/planning/check";
        async Task Refused(HttpClient client, int status, string code, string json = "{}", string? url = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url ?? path)
                { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.TransferEncodingChunked = true;
            using var response = await client.SendAsync(request);
            Assert.Equal(status, (int)response.StatusCode);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            Assert.Null(response.Headers.ETag);
            Assert.Equal(JsonSerializer.Serialize(new { code }), await response.Content.ReadAsStringAsync());
        }
        await Refused(owner, 403, "forbidden");
        await s.GrantUserAsync();
        await Refused(s.OwnerClient, 401, "unauthorized");
        s.Visitor.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        await Refused(s.Visitor, 401, "unauthorized");
        await Refused(owner, 401, "unauthorized", url: path.Replace("https:", "http:"));
        await using var foreign = await StartAsync();
        await Refused(owner, 404, "destination_unavailable", url: path.Replace(s.Trip.Id.ToString(), foreign.Trip.Id.ToString()));
        await Refused(owner, 404, "destination_unavailable", url: path.Replace(s.Trip.Id.ToString(), Guid.NewGuid().ToString()));
        await Refused(owner, 400, "planning-check-invalid", """{"graph":{}}""");
        await Refused(owner, 400, "planning-check-invalid", """{"transfers":[{"from":"a","to":"a"}]}""");
        await Refused(owner, 413, "request_too_large", "{}".PadRight(262145));
        var (_, place) = await s.AddPlanningAsync();
        await using var db = fixture.CreateContext();
        var saved = await db.Places.SingleAsync(p => p.Id == place.Id);
        saved.Name = new string('α', 710000);
        saved.Planning = new(1, [new(Guid.NewGuid(), new("at", new("date", "2027-03-02")))]);
        await db.SaveChangesAsync();
        await Refused(owner, 503, "planning-check-too-large");
        Assert.Empty(s.Provider.Credentials);
    }

    /// <summary>Withdraw authority on another connection after the owner snapshot has started.</summary>
    [PostgresTheory]
    [InlineData("role", 403)]
    [InlineData("token", 401)]
    [InlineData("account", 401)]
    public async Task MobileCheckRevalidatesBeforeDisclosure(string change, int status)
    {
        var barrier = new WithdrawDuringRead();
        await using var s = await StartAsync(interceptors: [barrier]);
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var id = s.Trip.UserId;
        barrier.Withdraw = () => change switch
        {
            "role" => db.UserRoles.Where(r => r.UserId == id).ExecuteDeleteAsync(),
            "token" => db.ApiTokens.Where(t => t.UserId == id).ExecuteDeleteAsync(),
            _ => db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, false))
        };
        using var response = await owner.PostAsJsonAsync($"https://wayfarer.test/api/trips/{s.Trip.Id}/planning/check", new { });
        Assert.Null(barrier.Withdraw);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.DoesNotContain("inventory", await response.Content.ReadAsStringAsync());
    }

    /// <summary>One-shot concurrent commit after PostgreSQL establishes the repeatable-read view.</summary>
    private sealed class WithdrawDuringRead : DbCommandInterceptor
    {
        internal Func<Task<int>>? Withdraw { get; set; }

        /// <inheritdoc/>
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Withdraw != null && command.CommandText.Contains("FROM \"Trips\""))
            {
                Assert.Equal(1, await Withdraw());
                Withdraw = null;
            }
            return result;
        }
    }
}
