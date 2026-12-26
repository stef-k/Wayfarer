using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>A real candidate transaction wins the account fence before switching. Captures during the wait stay historical.</summary>
    [PostgresFact]
    public async Task ActiveTrip_SwitchWaitsForVisitAndUsesFinalDatabaseCutoff()
    {
        var a = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (b, placeA, placeB) = await SeedMatchingAsync(db, a);
        var visit = new CandidateGate();
        var fence = new ActiveReceiptProbe();
        await using var app = await StartAsync(db, [visit, fence], servicesOverride: IdentityRouteHost.WithStartupSettings);
        using var phone = Bearer(app, a.UserId);
        using var web = await WebAsync(app, a.UserId);
        var empty = await phone.GetFromJsonAsync<JsonElement>(Active);
        var selected = await ActiveSend(phone, Active, await ActivePermit(phone, Active, empty, a));
        var switchToB = await ActivePermit(web, WebActive, selected.GetProperty("selectionAtCommit"), b);
        visit.Armed = true;
        // B is closer, but this write is limited to A before ranking.
        var ping = SendCapture(phone, DateTime.UtcNow);
        Assert.Equal(placeA.Id, await visit.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        fence.AccountWait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var switching = ActiveSend(web, WebActive, switchToB);
        DateTime capturedDuringWait;
        try
        {
            await WaitForBlockAsync(await fence.AccountWait.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            capturedDuringWait = await DatabaseNow(db);
        }
        finally { visit.Release.TrySetResult(); }
        await ping;
        var switched = await switching;
        var cutoff = await ActiveCutoffAsync(db, a.UserId);
        Assert.True(capturedDuringWait < cutoff);
        await SendCapture(phone, capturedDuringWait);
        await SendCapture(phone, cutoff);
        Assert.False(await db.PlaceVisitCandidates.AnyAsync(candidate => candidate.UserId == a.UserId));
        Assert.False(await db.PlaceVisitEvents.AnyAsync(row => row.UserId == a.UserId));
        // Identical coordinates now match both lifetimes. Confirm B, then reactivate A and B.
        await db.Places.Where(p => p.Id == placeA.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Location, placeB.Location));
        await SendCapture(phone, DateTime.UtcNow);
        await SendCapture(phone, DateTime.UtcNow);
        var original = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal(placeB.Id, original.PlaceId);
        // A legacy open Visit at A is eligible too, even with no inactivity or outgoing Trip match.
        var corrected = (PlaceVisitEvent)db.Entry(original).CurrentValues.ToObject();
        corrected.Id = Guid.NewGuid();
        corrected.PlaceId = placeA.Id;
        corrected.TripIdSnapshot = a.Id;
        corrected.Source = null;
        corrected.AutomaticSelectionRevision = null;
        corrected.ArrivedAtUtc = original.LastSeenAtUtc.AddMinutes(1).AddMicroseconds(123456);
        db.Add(corrected);
        await db.SaveChangesAsync();
        var reactivated = await ActiveSend(phone, Active, await ActivePermit(phone, Active, switched.GetProperty("selectionAtCommit"), a));
        var closed = await db.PlaceVisitEvents.AsNoTracking().Where(row => row.UserId == a.UserId).ToDictionaryAsync(row => row.Id);
        Assert.Equal(2, closed.Count);
        Assert.Equal(original.LastSeenAtUtc, closed[original.Id].EndedAtUtc);
        Assert.Equal(original.ArrivedAtUtc, closed[original.Id].ArrivedAtUtc);
        Assert.Equal(original.LastSeenAtUtc, closed[original.Id].LastSeenAtUtc);
        Assert.Equal(corrected.ArrivedAtUtc, closed[corrected.Id].EndedAtUtc);
        Assert.Equal(corrected.ArrivedAtUtc, closed[corrected.Id].ArrivedAtUtc);
        Assert.Equal(corrected.LastSeenAtUtc, closed[corrected.Id].LastSeenAtUtc);
        await SendCapture(phone, DateTime.UtcNow);
        Assert.Equal(placeA.Id, (await db.PlaceVisitCandidates.SingleAsync(row => row.UserId == a.UserId)).PlaceId);
        await ActiveSend(phone, Active, await ActivePermit(phone, Active, reactivated.GetProperty("selectionAtCommit"), b));
        await SendCapture(phone, DateTime.UtcNow);
        var candidate = await db.PlaceVisitCandidates.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal((placeB.Id, 1), (candidate.PlaceId, candidate.ConsecutiveHits));
        Assert.False(await db.PlaceVisitEvents.AnyAsync(row => row.UserId == a.UserId && row.EndedAtUtc == null));
    }

    /// <summary>Only a visit recorded in the selected period may extend, even if an owner reopens an older visit.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActiveTrip_OpenVisitMustBelongToCurrentPeriod(bool reactivate)
    {
        var a = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (b, placeA, _) = await SeedMatchingAsync(db, a);
        await using var app = await StartAsync(db, servicesOverride: IdentityRouteHost.WithStartupSettings);
        using var phone = Bearer(app, a.UserId);
        using var web = await WebAsync(app, a.UserId);
        var empty = await phone.GetFromJsonAsync<JsonElement>(Active);
        var selected = (await ActiveSend(phone, Active, await ActivePermit(phone, Active, empty, a))).GetProperty("selectionAtCommit");
        await SendCapture(phone, await DatabaseNow(db));
        await SendCapture(phone, await DatabaseNow(db));
        var visit = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal(placeA.Id, visit.PlaceId);
        Assert.Equal(selected.GetProperty("revision").GetGuid(), visit.AutomaticSelectionRevision);

        await SendCapture(phone, await DatabaseNow(db));
        var extended = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal(visit.Id, extended.Id);
        Assert.True(extended.LastSeenAtUtc > visit.LastSeenAtUtc);
        Assert.Empty(await db.PlaceVisitCandidates.Where(row => row.UserId == a.UserId).ToListAsync());
        if (reactivate)
        {
            var switched = (await ActiveSend(web, WebActive, await ActivePermit(web, WebActive, selected, b))).GetProperty("selectionAtCommit");
            await ActiveSend(phone, Active, await ActivePermit(phone, Active, switched, a));
            Assert.Equal(extended.LastSeenAtUtc, await db.PlaceVisitEvents.Where(row => row.Id == visit.Id)
                .Select(row => row.EndedAtUtc).SingleAsync());
            await ReopenVisitAsync(web, extended);
        }
        else
        {
            // An unmarked visit must not match even when its timestamps are inside this period.
            await db.PlaceVisitEvents.Where(row => row.Id == visit.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.AutomaticSelectionRevision, (Guid?)null));
        }

        await SendCapture(phone, await DatabaseNow(db));
        var hit = await db.PlaceVisitCandidates.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal((placeA.Id, 1), (hit.PlaceId, hit.ConsecutiveHits));
        var prior = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal((visit.Id, extended.LastSeenAtUtc), (prior.Id, prior.LastSeenAtUtc));
        Assert.Null(prior.EndedAtUtc);
    }

    /// <summary>Concurrent filtered sends, restart, changed payload and a later stored winner have a single visit effect.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActiveTrip_FilteredKeySurvivesRestartSwitchAndLaterSave(bool switchTrip)
    {
        var a = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (b, placeA, _) = await SeedMatchingAsync(db, a);
        var key = Guid.NewGuid();
        var captured = DateTime.UtcNow;
        await using (var app = await StartAsync(db, servicesOverride: IdentityRouteHost.WithStartupSettings))
        {
            using var phone = Bearer(app, a.UserId);
            using var web = await WebAsync(app, a.UserId);
            // Ordinary location admission and deliberate Backfill work with an empty selection.
            await SendCapture(phone, captured, Guid.NewGuid(), longitude: 19.99);
            Assert.Equal(1, await db.Locations.CountAsync(row => row.UserId == a.UserId));
            Assert.False(await db.PlaceVisitCandidates.AnyAsync(row => row.UserId == a.UserId));
            using var applied = await web.PostAsJsonAsync($"/api/backfill/apply/{a.Id}", new { createVisits = new[] {
                new { placeId = placeA.Id, firstSeenUtc = captured.AddDays(-1), lastSeenUtc = captured.AddDays(-1) } } });
            applied.EnsureSuccessStatusCode();
            Assert.Equal(placeA.Id, (await db.PlaceVisitEvents.SingleAsync(row => row.UserId == a.UserId)).PlaceId);
            var empty = await phone.GetFromJsonAsync<JsonElement>(Active);
            var active = await ActiveSend(phone, Active, await ActivePermit(phone, Active, empty, a));
            captured = DateTime.UtcNow;
            var replies = await Task.WhenAll(SendCapture(phone, captured, key), SendCapture(phone, captured, key));
            Assert.All(replies, reply => Assert.True(reply.GetProperty("skipped").GetBoolean()));
            var hit = await db.PlaceVisitCandidates.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
            Assert.Equal((placeA.Id, 1), (hit.PlaceId, hit.ConsecutiveHits));
            using var status = await phone.PostAsJsonAsync("/api/location/key-status", new { keys = new[] { key } });
            Assert.Equal("unknown", (await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("results")[0].GetProperty("state").GetString());
            if (switchTrip) await ActiveSend(phone, Active, await ActivePermit(phone, Active, active.GetProperty("selectionAtCommit"), b));
        }
        await using var restarted = await StartAsync(db, servicesOverride: IdentityRouteHost.WithStartupSettings);
        using var again = Bearer(restarted, a.UserId);
        Assert.True((await SendCapture(again, DateTime.UtcNow, key)).GetProperty("skipped").GetBoolean());
        await db.Locations.Where(row => row.UserId == a.UserId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Timestamp, captured.AddHours(-1)));
        Assert.False((await SendCapture(again, switchTrip ? DateTime.UtcNow : captured, key)).GetProperty("skipped").GetBoolean());
        Assert.Equal(switchTrip ? 0 : 1, await db.PlaceVisitCandidates.CountAsync(row => row.UserId == a.UserId));
        Assert.Equal(1, await db.PlaceVisitEvents.CountAsync(row => row.UserId == a.UserId));
    }

    /// <summary>A row wait that consumes the freshness window rolls back the staged hit and filtered key.</summary>
    [PostgresFact]
    public async Task ActiveTrip_ObservationAgesOutDuringVisitWrite()
    {
        var a = await SeedAsync();
        await using var db = fixture.CreateContext();
        await SeedMatchingAsync(db, a);
        var gate = new CandidateGate();
        await using var app = await StartAsync(db, [gate], servicesOverride: IdentityRouteHost.WithStartupSettings);
        using var phone = Bearer(app, a.UserId);
        await ActiveSend(phone, Active, await ActivePermit(phone, Active, await phone.GetFromJsonAsync<JsonElement>(Active), a));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.active_trip_selections SET started_at = clock_timestamp() - interval '1 hour' WHERE subject_id = {a.UserId}
            """);
        var observed = (await DatabaseNow(db)).AddMinutes(-5).AddSeconds(2);
        gate.Armed = true;
        var write = SendCapture(phone, observed);
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var remaining = observed.AddMinutes(5) - await DatabaseNow(db);
            Assert.True(remaining > TimeSpan.Zero);
            await Task.Delay(remaining + TimeSpan.FromMilliseconds(20));
        }
        finally { gate.Release.TrySetResult(); }
        await write;
        Assert.False(await db.PlaceVisitCandidates.AnyAsync(row => row.UserId == a.UserId));
        Assert.Equal(1, await db.Locations.CountAsync(row => row.UserId == a.UserId));
    }

    private static Task<DateTime> DatabaseNow(ApplicationDbContext db) =>
        db.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync();

    /// <summary>Reads the cutoff actually persisted for the current period.</summary>
    private static Task<DateTime> ActiveCutoffAsync(ApplicationDbContext db, string subject) =>
        db.Database.SqlQuery<DateTime>($"""
            SELECT started_at AS "Value" FROM public.active_trip_selections WHERE subject_id = {subject}
            """).SingleAsync();

    /// <summary>Clears the end time using the owner-facing Visit editor rather than editing the event directly.</summary>
    private static async Task ReopenVisitAsync(HttpClient web, PlaceVisitEvent visit)
    {
        using var edit = await web.PostAsync("/User/Visit/Edit/" + visit.Id, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Id"] = visit.Id.ToString(), ["PlaceNameSnapshot"] = visit.PlaceNameSnapshot,
            ["TripNameSnapshot"] = visit.TripNameSnapshot, ["RegionNameSnapshot"] = visit.RegionNameSnapshot,
            ["ArrivedAtUtc"] = visit.ArrivedAtUtc.ToString("yyyy-MM-ddTHH:mm:ss"), ["EndedAtUtc"] = "",
            ["Latitude"] = "10", ["Longitude"] = "20"
        }));
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
    }

    /// <summary>Routes the capture through normal authentication, storage admission and the real PostGIS detector.</summary>
    private static async Task<JsonElement> SendCapture(HttpClient client, DateTime captured, Guid? key = null, double longitude = 20)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/location/log-location");
        request.Content = JsonContent.Create(new { latitude = 10, longitude, accuracy = 5, timestamp = captured });
        if (key.HasValue) request.Headers.Add("Idempotency-Key", key.ToString());
        using var reply = await client.SendAsync(request);
        Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync());
        return await reply.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Seeds an inactive closer stop within the same spatial radius as the selected stop.</summary>
    private async Task<(Trip B, Place PlaceA, Place PlaceB)> SeedMatchingAsync(ApplicationDbContext db, Trip a)
    {
        var b = new Trip { Id = Guid.NewGuid(), Name = "Closer matching stop", UserId = a.UserId };
        fixture.RegisterTrip(b.Id);
        var regionA = TestDataFixtures.CreateRegion(a);
        var regionB = TestDataFixtures.CreateRegion(b);
        var placeA = TestDataFixtures.CreatePlace(regionA, latitude: 10, longitude: 20.0001);
        var placeB = TestDataFixtures.CreatePlace(regionB, latitude: 10, longitude: 20);
        db.Attach(a);
        db.AddRange(b, regionA, regionB, placeA, placeB);
        await db.SaveChangesAsync();
        return (b, placeA, placeB);
    }

    /// <summary>Holds the detector immediately before its actual candidate insert under the account fence.</summary>
    private sealed class CandidateGate : SaveChangesInterceptor
    {
        internal bool Armed;
        internal TaskCompletionSource<Guid> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken token = default)
        {
            if (!Armed) return result;
            var candidate = data.Context!.ChangeTracker.Entries<PlaceVisitCandidate>().SingleOrDefault(entry => entry.State == EntityState.Added);
            if (candidate == null) return result;
            Armed = false;
            Reached.TrySetResult(candidate.Entity.PlaceId);
            await Release.Task.WaitAsync(token);
            return result;
        }
    }
}
