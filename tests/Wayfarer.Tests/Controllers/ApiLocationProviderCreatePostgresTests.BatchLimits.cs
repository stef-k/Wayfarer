using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiLocationProviderCreatePostgresTests
{
    /// <summary>Revocation after a committed winner conceals results at either the next item or final disclosure.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BatchRevocation_DoesNotDiscloseCommittedPrefix(bool hasSuffix)
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        Guid[] keys = hasSuffix ? [Guid.NewGuid(), Guid.NewGuid()] : [Guid.NewGuid()];
        using var provider = new ControlledProvider
        {
            BeforeResponse = async token =>
            {
                await using var revoked = fixture.CreateContext();
                await revoked.ApiTokens.Where(row => row.UserId == owner.UserId).ExecuteDeleteAsync(token);
            }
        };
        await WithHostAsync(protection, provider, [], async client =>
        {
            await AssertBatchRefusal(client, BatchRequest(owner.Token, Envelope(keys.Select(key => Item(key)).ToArray())),
                HttpStatusCode.Unauthorized);
            await using var db = fixture.CreateContext();
            var row = await db.Locations.AsNoTracking().SingleAsync(row => row.UserId == owner.UserId);
            Assert.Equal(keys[0], row.IdempotencyKey);
            Assert.Equal(1, provider.Calls);
            Assert.Equal(1, await AdmissionCountAsync(owner.UserId, "geoapify"));
        });
    }

    /// <summary>Account deletion during provider work can remove the committed winner without a per-key marker.</summary>
    [PostgresFact]
    public async Task BatchAccountDeletionDuringProviderWork_ReturnsUnauthorized()
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        var firstKey = Guid.NewGuid();
        using var provider = new ControlledProvider
        {
            BeforeResponse = async token =>
            {
                await using var revoked = fixture.CreateContext();
                Assert.True(await revoked.Locations.AnyAsync(row => row.UserId == owner.UserId && row.IdempotencyKey == firstKey, token));
                Assert.Equal(1, await revoked.Users.Where(row => row.Id == owner.UserId).ExecuteDeleteAsync(token));
            }
        };
        await WithHostAsync(protection, provider, [], async client =>
        {
            await AssertBatchRefusal(client, BatchRequest(owner.Token, Envelope(Item(firstKey), Item(Guid.NewGuid()))),
                HttpStatusCode.Unauthorized);
            await using var db = fixture.CreateContext();
            Assert.False(await db.Users.AnyAsync(row => row.Id == owner.UserId));
            Assert.False(await db.Locations.AnyAsync(row => row.UserId == owner.UserId));
            Assert.Equal(1, provider.Calls);
        });
    }

    /// <summary>An ordinary individual send holds the shared permit through provider HTTP.</summary>
    [PostgresTheory(Timeout = 30_000)]
    [InlineData(2, "account-capacity")]
    [InlineData(1, "server-capacity")]
    public async Task BatchCapacity_UsesIndividualPool_AndStopsUntouchedSuffix(int globalLimit, string reason)
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new ControlledProvider
        {
            BeforeResponse = async token =>
            {
                reached.TrySetResult();
                await release.Task.WaitAsync(token);
            }
        };
        var admission = new ApiWorkAdmission(globalLimit, 1);
        Guid[] keys = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        await WithHostAsync(protection, provider, [], async client =>
        {
            using var first = Request("check-in", owner.Token, keys[0]);
            var inFlight = client.SendAsync(first);
            int durableId;
            try
            {
                await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
                using var batch = BatchRequest(owner.Token, Envelope(keys.Select(key => Item(key)).ToArray()));
                using var reply = await client.SendAsync(batch);
                var envelope = await BatchReplyAsync(reply);
                Assert.Equal(12, envelope.GetProperty("retryAfterSeconds").GetInt32());
                var results = envelope.GetProperty("results");
                Assert.Equal(keys, results.EnumerateArray().Select(result => result.GetProperty("key").GetGuid()));
                AssertBatchResult(results[0], "stored");
                durableId = results[0].GetProperty("locationId").GetInt32();
                AssertBatchResult(results[1], "notAttempted", reason);
                AssertBatchResult(results[2], "notAttempted", reason);
                Assert.Equal(1, provider.Calls);
                var status = await KeyStatusesAsync(client, owner.Token, keys);
                Assert.Equal(new[] { "present", "unknown", "unknown" }, status.Select(result => result.GetProperty("state").GetString()));
            }
            finally
            {
                release.TrySetResult();
                using var individual = await inFlight;
                Assert.Equal(HttpStatusCode.OK, individual.StatusCode);
            }
            Assert.Equal(0, admission.IdentityCount);
            Assert.True(durableId > 0);
        }, ingestion: admission);
    }

    /// <summary>An admitted item may cross the monotonic start deadline without canceling its ordinary work.</summary>
    [PostgresFact(Timeout = 30_000)]
    public async Task BatchDeadline_AllowsSlowAdmittedItemToFinish()
    {
        var protection = new EphemeralDataProtectionProvider();
        var owner = await SeedAsync("geoapify", protection);
        using var provider = new ControlledProvider
        {
            BeforeResponse = token => Task.Delay(TimeSpan.FromMilliseconds(4_100), token)
        };
        Guid[] keys = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        await WithHostAsync(protection, provider, [], async client =>
        {
            using var request = BatchRequest(owner.Token, Envelope(keys.Select(key => Item(key)).ToArray()));
            using var response = await client.SendAsync(request);
            var reply = await BatchReplyAsync(response);
            Assert.False(reply.TryGetProperty("retryAfterSeconds", out _));
            var results = reply.GetProperty("results");
            AssertBatchResult(results[0], "stored");
            AssertBatchResult(results[1], "notAttempted", "time-budget");
            AssertBatchResult(results[2], "notAttempted", "time-budget");
            var status = await KeyStatusesAsync(client, owner.Token, keys);
            Assert.Equal(new[] { "present", "unknown", "unknown" }, status.Select(result => result.GetProperty("state").GetString()));
            await using var db = fixture.CreateContext();
            var saved = await db.Locations.AsNoTracking().SingleAsync(row => row.UserId == owner.UserId);
            Assert.Equal("Controlled address", saved.FullAddress);
            Assert.Equal(1, provider.Calls);
        });
    }

    /// <summary>Measures the same forty frozen captures via both routed transports and equal provider delay.</summary>
    [PostgresFact(Timeout = 60_000)]
    public async Task BatchDrain_ReportsMeasuredPackingAndElapsedTime()
    {
        var protection = new EphemeralDataProtectionProvider();
        var single = await SeedAsync("geoapify", protection);
        var batch = await SeedAsync("geoapify", protection);
        const int delayMs = 25;
        using var provider = new ControlledProvider { BeforeResponse = token => Task.Delay(delayMs, token) };
        var keys = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid()).ToArray();
        await WithHostAsync(protection, provider, [], async client =>
        {
            // Warm both routing/product paths and the respective owner/provider selections outside timing.
            var warmKey = Guid.NewGuid();
            using (var first = Request("check-in", single.Token, warmKey))
            using (var reply = await client.SendAsync(first)) reply.EnsureSuccessStatusCode();
            using (var first = BatchRequest(batch.Token, Envelope(Item(warmKey))))
            using (var reply = await client.SendAsync(first)) AssertBatchResult((await BatchReplyAsync(reply)).GetProperty("results")[0], "stored");

            var singleRequests = 0;
            var timer = Stopwatch.StartNew();
            foreach (var key in keys)
            {
                using var request = Request("check-in", single.Token, key);
                using var response = await client.SendAsync(request);
                singleRequests++;
                response.EnsureSuccessStatusCode();
                await response.Content.ReadAsByteArrayAsync();
            }
            var singleElapsed = timer.Elapsed;

            var batchRequests = 0;
            timer.Restart();
            foreach (var chunk in keys.Chunk(8))
            {
                using var request = BatchRequest(batch.Token, Envelope(chunk.Select(key => Item(key)).ToArray()));
                using var response = await client.SendAsync(request);
                batchRequests++;
                var results = (await BatchReplyAsync(response)).GetProperty("results").EnumerateArray().ToArray();
                Assert.Equal(chunk, results.Select(result => result.GetProperty("key").GetGuid()));
                Assert.All(results, result => AssertBatchResult(result, "stored"));
            }
            var batchElapsed = timer.Elapsed;
            output.WriteLine("40 originals, controlled {0} ms/provider contact: individual {1} requests, {2:F1} ms; batch {3} requests, {4:F1} ms.",
                delayMs, singleRequests, singleElapsed.TotalMilliseconds, batchRequests, batchElapsed.TotalMilliseconds);
            Assert.Equal((40, 5), (singleRequests, batchRequests));

            await using var db = fixture.CreateContext();
            foreach (var owner in new[] { single.UserId, batch.UserId })
            {
                Assert.Equal(40, await db.Locations.CountAsync(row => row.UserId == owner && row.IdempotencyKey.HasValue
                    && keys.Contains(row.IdempotencyKey.Value)));
                Assert.Equal(41, await AdmissionCountAsync(owner, "geoapify"));
            }
            Assert.Equal(82, provider.Calls);
        });
    }
}
