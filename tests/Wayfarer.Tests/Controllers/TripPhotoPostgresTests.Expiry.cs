using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Services.VisitPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Real owner routes contend at the signed deadline. Only the first fenced decision takes effect.</summary>
    [PostgresTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PhotoReceiptAndDelayedSaveAgreeAtDeadline(bool timeline, bool writerFirst)
    {
        await using var scenario = await StartAsync();
        await using var seed = fixture.CreateContext();
        var client = scenario.OwnerClient;
        var route = timeline ? TimelineOwner : JournalOwner;
        var (attempt, targetLock) = await PrepareAttachmentAsync(scenario, seed, timeline);
        using (var pending = await ReferenceAsync(client, route + "/receipt", attempt.Proof))
            Assert.Equal(HttpStatusCode.NoContent, pending.StatusCode);

        await using var blocker = fixture.CreateContext();
        await using var tx = await blocker.Database.BeginTransactionAsync();
        var pid = ((NpgsqlConnection)blocker.Database.GetDbConnection()).ProcessID;
        if (writerFirst) await blocker.Database.ExecuteSqlInterpolatedAsync(targetLock);
        else await new TripPhotoStore(blocker).LockOwnerUsesAsync(scenario.Trip.UserId, default);
        var deadline = (await new TripPhotoStore(seed).ClockAsync(default)).AddSeconds(6);
        var proof = WithPhotoDeadlines(scenario, timeline, attempt.Proof, deadline);

        Task<HttpResponseMessage> Save() => ReferenceAsync(client, route + "/save", proof, attempt.Body);
        Task<HttpResponseMessage> Lookup() => ReferenceAsync(client, route + "/receipt", proof);
        var first = writerFirst ? Save() : Lookup();
        var firstPid = await WaitForPhotoBlockAsync(seed, pid);
        var second = writerFirst ? Lookup() : Save();
        await WaitForPhotoBlockAsync(seed, firstPid);
        await seed.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_sleep(GREATEST(0, EXTRACT(epoch FROM ({deadline} - clock_timestamp()))))
            """);
        await tx.CommitAsync();

        var initial = await ReadPhotoResponseAsync(writerFirst ? "writer first" : "lookup first", await first);
        var delayed = await ReadPhotoResponseAsync(writerFirst ? "lookup second" : "writer second", await second);
        var receipt = await ReadPhotoResponseAsync("later lookup", await Lookup());
        Assert.Equal(initial.GetRawText(), delayed.GetRawText());
        Assert.Equal(initial.GetRawText(), receipt.GetRawText());
        Assert.Equal(writerFirst ? "applied" : "refused", receipt.GetProperty("state").GetString());
        Assert.Equal(writerFirst ? "saved" : "attempt-expired", receipt.GetProperty("reason").GetString());
        var placement = await ReadAsync<JsonElement>(client, route + "/placement", receipt.GetProperty("asset").GetString());
        Assert.Equal(writerFirst ? "attached" : "not-attached", placement.GetProperty("state").GetString());
        if (writerFirst) await AssertRetiredPhotoReceiptAsync(scenario, seed, timeline, route, proof, deadline, receipt);
    }

    /// <summary>Gets genuine review and prepare responses before changing only the deadline in the signed proof.</summary>
    private static async Task<((string Body, string Proof) Attempt, FormattableString TargetLock)> PrepareAttachmentAsync(
        TripPhotoScenario scenario, ApplicationDbContext db, bool timeline)
    {
        AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        if (timeline)
        {
            var stop = await StopAsync(db, scenario.Trip.UserId, PhotoTime);
            var selection = await ManualSelectionAsync(scenario.OwnerClient);
            var reviewed = await ReviewAsync(scenario.OwnerClient, stop.Id, "choose", selection);
            return (await PrepareTimelineAsync(scenario.OwnerClient, reviewed, false),
                $"""SELECT 1 FROM public."Locations" WHERE "Id" = {stop.Id} FOR UPDATE""");
        }
        var (_, place) = await scenario.AddPlanningAsync();
        var visit = await JournalVisitAsync(db, scenario, place.Id, PhotoTime.AddMinutes(-4));
        var review = await JournalManualReviewAsync(scenario, visit.Id, Assert.Single(await CatalogJournalAsync(scenario)));
        return (await PrepareJournalAsync(scenario, [Token(review)]),
            $"""SELECT 1 FROM public."PlaceVisitEvents" WHERE "Id" = {visit.Id} FOR UPDATE""");
    }

    /// <summary>Shortens the genuine execution window without changing exact-byte correlation or the target.</summary>
    private static string WithPhotoDeadlines(TripPhotoScenario scenario, bool timeline, string proof,
        DateTimeOffset expires, DateTimeOffset? retain = null)
    {
        if (timeline)
        {
            var tokens = scenario.Services.GetRequiredService<TimelinePhotoTokens>();
            var attempt = Assert.IsType<TimelinePhotoAttempt>(tokens.Read<TimelinePhotoAttempt>("attempt", proof));
            return tokens.Write("attempt", attempt with { Expires = expires, RetainUntil = retain ?? attempt.RetainUntil });
        }
        var journal = scenario.Services.GetRequiredService<VisitPhotoTokens>();
        var visit = Assert.IsType<JournalAttempt>(journal.Read<JournalAttempt>("attempt", proof));
        return journal.Write("attempt", visit with { Expires = expires, RetainUntil = retain ?? visit.RetainUntil });
    }

    /// <summary>A committed edit is not reclassified as refused once its historical evidence retires.</summary>
    private static async Task AssertRetiredPhotoReceiptAsync(TripPhotoScenario scenario, ApplicationDbContext db,
        bool timeline, string route, string proof, DateTimeOffset deadline, JsonElement receipt)
    {
        var operation = receipt.GetProperty("operation").GetGuid();
        if (timeline)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.timeline_photo_receipts SET retain_until = {deadline} WHERE operation = {operation}
                """);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.visit_photo_receipts SET retain_until = {deadline} WHERE operation = {operation}
                """);
        var retired = WithPhotoDeadlines(scenario, timeline, proof, deadline, deadline);
        var result = await ReadPhotoResponseAsync("after retention",
            await ReferenceAsync(scenario.OwnerClient, route + "/receipt", retired));
        Assert.Equal(operation, result.GetProperty("operation").GetGuid());
        Assert.Equal("unknown", result.GetProperty("state").GetString());
        Assert.Equal("receipt-retired", result.GetProperty("reason").GetString());
    }

    /// <summary>Waits for the actual PostgreSQL lock queue so the assay does not infer order from delays.</summary>
    private static async Task<int> WaitForPhotoBlockAsync(ApplicationDbContext db, int blocker)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (;;)
        {
            var waiter = await db.Database.SqlQuery<int>($"""
                SELECT pid AS "Value" FROM pg_stat_activity WHERE {blocker} = ANY(pg_blocking_pids(pid))
                """).FirstOrDefaultAsync(limit.Token);
            if (waiter != 0) return waiter;
            await Task.Delay(20, limit.Token);
        }
    }

    /// <summary>Retains the routed response body for direct before-and-after comparison.</summary>
    private static async Task<JsonElement> ReadPhotoResponseAsync(string phase, HttpResponseMessage response)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Console.WriteLine($"{response.RequestMessage?.RequestUri?.AbsolutePath} ({phase}): HTTP {(int)response.StatusCode} {body}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonSerializer.Deserialize<JsonElement>(body);
        }
    }
}
