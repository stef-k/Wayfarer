using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Batch check-ins use the current Visit selection period, independently of saved history and presence.</summary>
    [PostgresFact]
    public async Task BatchCheckIn_DelayedFixCannotCreditNewTrip_ButFreshFixCan()
    {
        var a = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (b, _, placeB) = await SeedMatchingAsync(db, a);
        var afterCommit = new AfterBatchCommit();
        await using var app = await StartAsync(db, [afterCommit], servicesOverride: IdentityRouteHost.WithStartupSettings);
        using var phone = Bearer(app, a.UserId);
        using var web = await WebAsync(app, a.UserId);
        var empty = await phone.GetFromJsonAsync<JsonElement>(Active);
        var selected = await ActiveSend(phone, Active, await ActivePermit(phone, Active, empty, a));
        var switchToB = await ActivePermit(web, WebActive, selected.GetProperty("selectionAtCommit"), b);
        var delayed = await DatabaseNow(db);
        JsonElement current = default;
        afterCommit.OnNextCommit = async () =>
        {
            var switched = await ActiveSend(web, WebActive, switchToB);
            current = switched.GetProperty("selectionAtCommit");
        };

        var firstKey = Guid.NewGuid();
        var oldKey = Guid.NewGuid();
        await StoreBatchAsync(phone, (firstKey, delayed.AddDays(-1)), (oldKey, delayed));
        Assert.Equal(JsonValueKind.Object, current.ValueKind);
        Assert.True(delayed < await ActiveCutoffAsync(db, a.UserId));
        Assert.False(await db.PlaceVisitCandidates.AnyAsync(row => row.UserId == a.UserId));
        Assert.False(await db.PlaceVisitEvents.AnyAsync(row => row.UserId == a.UserId));

        // This fix is still fresh enough for ordinary presence, but precedes the new Trip period.
        var freshKey = Guid.NewGuid();
        await StoreBatchAsync(phone, (freshKey, await DatabaseNow(db)));
        var hit = await db.PlaceVisitCandidates.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal((placeB.Id, 1), (hit.PlaceId, hit.ConsecutiveHits));
        Assert.False(await db.PlaceVisitEvents.AnyAsync(row => row.UserId == a.UserId));
        var history = await db.Locations.AsNoTracking().Where(row => row.UserId == a.UserId).OrderBy(row => row.Id).ToListAsync();
        Assert.Equal(new Guid?[] { firstKey, oldKey, freshKey }, history.Select(row => row.IdempotencyKey));
        Assert.Null(history[0].PresenceObservedAtUtc);
        Assert.Equal(ObservationEvidence.Truncate(delayed), history[1].LocalTimestamp);
        Assert.All(history.Skip(1), row =>
        {
            Assert.False(row.IsUserInvoked);
            Assert.Equal(row.ObservedAtUtc?.UtcDateTime, row.PresenceObservedAtUtc);
            Assert.NotNull(row.PresenceObservedAtUtc);
        });
        Assert.Equal(freshKey, (await LocationPresence.Current(db.Locations.Where(row => row.UserId == a.UserId))
            .FirstAsync()).IdempotencyKey);

        await StoreBatchAsync(phone, (Guid.NewGuid(), await DatabaseNow(db)));
        var visit = await db.PlaceVisitEvents.AsNoTracking().SingleAsync(row => row.UserId == a.UserId);
        Assert.Equal(placeB.Id, visit.PlaceId);
        Assert.Equal(current.GetProperty("revision").GetGuid(), visit.AutomaticSelectionRevision);
    }

    /// <summary>Switches through the real Web route after the first item commits and before the next item starts.</summary>
    private sealed class AfterBatchCommit : DbTransactionInterceptor
    {
        internal Func<Task>? OnNextCommit;

        /// <summary>Consumes the hook before its nested, independently committed Active Trip request.</summary>
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            Interlocked.Exchange(ref OnNextCommit, null)?.Invoke() ?? Task.CompletedTask;
    }

    /// <summary>Uses the shared sensor evidence and verifies independent ordered storage in the real batch route.</summary>
    private static async Task StoreBatchAsync(HttpClient client, params (Guid Key, DateTime Fix)[] captures)
    {
        var items = captures.Select(item => new
        {
            key = item.Key,
            capture = new { latitude = 10, longitude = 20, accuracy = 5, timestamp = item.Fix,
                coordinateOrigin = "sensor", observedAtUtc = item.Fix, observedAgeAtEventMs = 0, isUserInvoked = false }
        });
        using var response = await client.PostAsJsonAsync("/api/location/check-in/batch", new { items });
        response.EnsureSuccessStatusCode();
        var results = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(captures.Select(item => item.Key), results.Select(result => result.GetProperty("key").GetGuid()));
        Assert.All(results, result => Assert.Equal("stored", result.GetProperty("state").GetString()));
    }
}
