using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiLocationProviderCreatePostgresTests
{
    /// <summary>Confirms independent commits, typed refusal after a real FK rollback, and owner/key precedence.</summary>
    [PostgresFact]
    public async Task BatchMixed_UsesExistingWinners_AndContinuesAfterRollback()
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        var other = await SeedAsync("geoapify", protection);
        using var provider = new ControlledProvider();
        var keys = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var captured = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        foreach (var index in new[] { 1, 4 })
            await ApiLocationIdempotencyPostgresTests.ImportWinner(fixture, owner.UserId, keys[index], captured);
        await using var db = fixture.CreateContext();
        var file = await db.Locations.AsNoTracking().SingleAsync(row => row.UserId == owner.UserId && row.IdempotencyKey == keys[1]);
        var deleted = await db.Locations.AsNoTracking().SingleAsync(row => row.UserId == owner.UserId && row.IdempotencyKey == keys[4]);
        await LocationDeletionFence.DeleteAsync(db, owner.UserId, [deleted.Id], null, default);
        const string deferred = """
            {"latitude":0,"longitude":23.7,"timestamp":"2026-12-01T14:00:00.123456789+02:00",
             "originalLocalTimestamp":"2026-12-01T14:00:00.123456789","originalTimeZoneId":"UTC+02:00","originalUtcOffsetSeconds":7200,
             "coordinateOrigin":"sensor","observedAtUtc":"2026-12-01T12:00:00.023456789Z","observedAgeAtEventMs":100,
             "submittedAtUtc":"2026-12-01T12:00:01.789654321Z","notes":"<b>frozen</b>","accuracy":0,"altitude":1.5,
             "speed":0,"bearing":0,"locationType":"Walk","source":"queued-sensor","isUserInvoked":false,
             "provider":"gps","appVersion":"1.0","appBuild":"42","deviceModel":"fixture","osVersion":"1","batteryLevel":0,"isCharging":false}
            """;
        var body = Envelope(Item(keys[0], deferred), Item(keys[1], """{"latitude":[]}"""),
            Item(keys[2], """{"latitude":0,"longitude":0}"""),
            Item(keys[3], BatchCapture[..^1] + ",\"activityTypeId\":2147483647}"),
            Item(keys[4], "{}"), Item(keys[5], """{"latitude":1,"longitude":2,"timestamp":[]}"""),
            Item(keys[6], """{"latitude":-17.7,"longitude":178.1,"timestamp":"0001-01-01T00:00:00"}"""), Item(keys[7]));

        await WithHostAsync(protection, provider, [], async client =>
        {
            using var request = BatchRequest(owner.Token, body);
            using var response = await client.SendAsync(request);
            var results = (await BatchReplyAsync(response)).GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(keys, results.Select(result => result.GetProperty("key").GetGuid()));
            AssertBatchResult(results[0], "stored");
            AssertBatchResult(results[1], "stored");
            AssertBatchResult(results[2], "rejected", "invalid-capture");
            AssertBatchResult(results[3], "rejected", "invalid-capture");
            AssertBatchResult(results[4], "deleted");
            AssertBatchResult(results[5], "rejected", "invalid-capture");
            AssertBatchResult(results[6], "rejected", "invalid-capture");
            AssertBatchResult(results[7], "stored");

            var rows = await db.Locations.AsNoTracking().Where(row => row.UserId == owner.UserId).ToListAsync();
            Assert.Equal(3, rows.Count);
            var saved = Assert.Single(rows, row => row.IdempotencyKey == keys[0]);
            Assert.Equal(saved.Id, results[0].GetProperty("locationId").GetInt32());
            AssertDeferredFields(saved, captured);
            var unchangedFile = Assert.Single(rows, row => row.IdempotencyKey == keys[1]);
            Assert.Equal(file.Id, results[1].GetProperty("locationId").GetInt32());
            Assert.Equal((file.Id, file.Notes, file.DeviceModel), (unchangedFile.Id, unchangedFile.Notes, unchangedFile.DeviceModel));
            Assert.True(Assert.Single(rows, row => row.IdempotencyKey == keys[7]).IsUserInvoked);

            using var invalidText = BatchRequest(owner.Token, Envelope(
                Item(Guid.NewGuid(), BatchCapture[..^1] + ""","source":"bad\u0000text"}"""),
                Item(Guid.NewGuid(), BatchCapture[..^1] + ""","source":"bad\uD800text"}""")));
            using var invalidTextResponse = await client.SendAsync(invalidText);
            var invalidTextResults = (await BatchReplyAsync(invalidTextResponse)).GetProperty("results");
            Assert.All(invalidTextResults.EnumerateArray(), result => AssertBatchResult(result, "rejected", "invalid-capture"));

            // The same key suppressed for this owner is eligible for another owner.
            using var isolated = BatchRequest(other.Token, Envelope(Item(keys[4])));
            using var isolatedResponse = await client.SendAsync(isolated);
            var isolatedResult = (await BatchReplyAsync(isolatedResponse)).GetProperty("results")[0];
            AssertBatchResult(isolatedResult, "stored");
            Assert.Equal(isolatedResult.GetProperty("locationId").GetInt32(),
                (await db.Locations.SingleAsync(row => row.UserId == other.UserId && row.IdempotencyKey == keys[4])).Id);
            Assert.Equal(3, provider.Calls);
            Assert.Equal(2, await AdmissionCountAsync(owner.UserId, "geoapify"));
            Assert.Equal(1, await AdmissionCountAsync(other.UserId, "geoapify"));
        });
    }

    /// <summary>Freezes clocks, precision, source, notes and zero/false across the routed creation boundary.</summary>
    private static void AssertDeferredFields(Location row, DateTime captured)
    {
        Assert.Equal(captured.AddTicks(1_234_560), row.LocalTimestamp);
        Assert.Equal("2026-12-01T14:00:00.123456789", row.OriginalLocalTimestamp);
        Assert.Equal("UTC+02:00", row.OriginalTimeZoneId);
        Assert.Equal(7200, row.OriginalUtcOffsetSeconds);
        Assert.Equal(new DateTimeOffset(captured.AddTicks(234_560)), row.ObservedAtUtc);
        Assert.Equal(100, row.ObservedAgeAtEventMs);
        Assert.Equal(new DateTimeOffset(captured.AddTicks(17_896_540)), row.SubmittedAtUtc);
        Assert.Equal((23.7, 0d), (row.Coordinates.X, row.Coordinates.Y));
        Assert.Equal(("Walk", "queued-sensor", false, "sensor", "gps"), (row.LocationType, row.Source, row.IsUserInvoked, row.CoordinateOrigin, row.Provider));
        Assert.Equal(("1.0", "42", "fixture", "1"), (row.AppVersion, row.AppBuild, row.DeviceModel, row.OsVersion));
        Assert.Equal((0d, 1.5, 0d, 0d, 0, false), (row.Accuracy, row.Altitude, row.Speed, row.Bearing, row.BatteryLevel, row.IsCharging));
        Assert.Contains("frozen", row.Notes);
    }

    /// <summary>Cancels a request in the first admitted provider call, then reconciles every submitted key.</summary>
    [PostgresFact(Timeout = 30_000)]
    public async Task BatchLostReply_ReconcilesPrefix_AndRetryRacesIndividual()
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        var keys = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var body = Envelope(keys.Select(key => Item(key)).ToArray());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new ControlledProvider
        {
            BeforeResponse = async token =>
            {
                if (!entered.TrySetResult()) return;
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { interrupted.TrySetResult(); }
            }
        };
        await WithHostAsync(protection, provider, [], async client =>
        {
            using var cancelled = new CancellationTokenSource();
            using var original = BatchRequest(owner.Token, body);
            var lost = client.SendAsync(original, cancelled.Token);
            try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally { cancelled.Cancel(); }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lost);
            await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var status = await KeyStatusesAsync(client, owner.Token, keys);
            Assert.Equal(new[] { "present", "unknown" }, status.Select(result => result.GetProperty("state").GetString()));
            var prefixId = status[0].GetProperty("locationId").GetInt32();

            await WebCookieAsync(client, owner.UserId);
            var edit = await ProtectedLocationRequest.CreateAsync(client, prefixId, new { notes = new { op = "set", html = "Later Web edit" } }, "web-edit");
            await AppliedAsync(await edit.SendAsync(client));

            using var retry = BatchRequest(owner.Token, body);
            using var competing = Request("check-in", owner.Token, keys[1]);
            var replies = await Task.WhenAll(client.SendAsync(retry), client.SendAsync(competing));
            using var retryReply = replies[0];
            using var individual = replies[1];
            var results = (await BatchReplyAsync(retryReply)).GetProperty("results");
            Assert.Equal(prefixId, results[0].GetProperty("locationId").GetInt32());
            var secondId = results[1].GetProperty("locationId").GetInt32();
            await AssertResponseAsync(individual, "check-in", secondId);
            await using var db = fixture.CreateContext();
            var rows = await db.Locations.AsNoTracking().Where(row => row.UserId == owner.UserId).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Contains("Later Web edit", Assert.Single(rows, row => row.Id == prefixId).Notes);
            Assert.Equal(keys[1], Assert.Single(rows, row => row.Id == secondId).IdempotencyKey);
            Assert.Equal(2, provider.Calls);
            Assert.Equal(2, await AdmissionCountAsync(owner.UserId, "geoapify"));
        });
    }

    /// <summary>Simulates lost commit acknowledgement without falsely reporting rollback or touching the suffix.</summary>
    [PostgresFact]
    public async Task BatchUnknownCommit_StopsUnadmittedSuffix()
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        using var provider = new ControlledProvider();
        Guid[] keys = [Guid.NewGuid(), Guid.NewGuid()];
        await WithHostAsync(protection, provider, [new LoseFirstCommitAcknowledgement()], async client =>
        {
            using var request = BatchRequest(owner.Token, Envelope(Item(keys[0]), Item(keys[1])));
            using var response = await client.SendAsync(request);
            var reply = await BatchReplyAsync(response);
            AssertBatchResult(reply.GetProperty("results")[0], "unknown");
            AssertBatchResult(reply.GetProperty("results")[1], "notAttempted", "stopped");
            Assert.False(reply.TryGetProperty("retryAfterSeconds", out _));
            var status = await KeyStatusesAsync(client, owner.Token, keys);
            Assert.Equal(new[] { "present", "unknown" }, status.Select(result => result.GetProperty("state").GetString()));
            Assert.Equal(0, provider.Calls);
        });
    }

    /// <summary>Throws after PostgreSQL commits but before the caller can use that acknowledgement.</summary>
    private sealed class LoseFirstCommitAcknowledgement : DbTransactionInterceptor
    {
        private int _commits;

        /// <summary>Injects ambiguity only at the first successful commit.</summary>
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _commits) == 1) throw new IOException("Synthetic commit acknowledgement loss.");
            return Task.CompletedTask;
        }
    }

    /// <summary>Reads all original bindings through the published, owner-scoped discovery route.</summary>
    private static async Task<JsonElement[]> KeyStatusesAsync(HttpClient client, string token, Guid[] keys)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/location/key-status")
        {
            Headers = { Authorization = new("Bearer", token) },
            Content = JsonContent.Create(new { keys })
        };
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(reply.GetProperty("success").GetBoolean());
        var results = reply.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(keys, results.Select(result => result.GetProperty("key").GetGuid()));
        return results;
    }
}
