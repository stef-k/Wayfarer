using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>A failed receipt insert rolls back selection. History then wins over the deadline and retirement.</summary>
    [PostgresFact]
    public async Task ActiveTrip_RollbackAndHistoryPrecedence()
    {
        var trip = await SeedAsync();
        var probe = new ActiveReceiptProbe();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, [probe]);
        using var phone = Bearer(app, trip.UserId);
        var empty = await phone.GetFromJsonAsync<JsonElement>(Active);
        var permit = await ActivePermit(phone, Active, empty, trip);
        var unused = await ActivePermit(phone, Active, empty, trip);
        probe.RefuseInsert = true;
        var failed = await ActiveSend(phone, Active, permit, status: HttpStatusCode.ServiceUnavailable);
        Assert.Equal("trip-attempt-unavailable", failed.GetProperty("code").GetString());
        Assert.Single(failed.EnumerateObject());
        Assert.True(JsonElement.DeepEquals(empty, await phone.GetFromJsonAsync<JsonElement>(Active)));
        Assert.Equal("unobserved", (await ActiveSend(phone, Active, permit, true)).GetProperty("state").GetString());
        var applied = await ActiveSend(phone, Active, permit);
        probe.Expired = true;
        Assert.True(JsonElement.DeepEquals(applied, await ActiveSend(phone, Active, permit)));
        Assert.Equal("trip-attempt-awaiting-retirement", (await ActiveSend(phone, Active, unused)).GetProperty("code").GetString());
        probe.Retired = true;
        Assert.Equal("retired", (await ActiveSend(phone, Active, unused, true)).GetProperty("state").GetString());
        Assert.True(JsonElement.DeepEquals(applied, await ActiveSend(phone, Active, permit, true)));
    }

    /// <summary>The blocked original retains the operation fence, while revocation during the wait excludes its write.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActiveTrip_ConcurrentPutAndRevocationAtWrite(bool cookie)
    {
        var trip = await SeedAsync();
        var probe = new ActiveReceiptProbe();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, [probe]);
        using var client = cookie ? await WebAsync(app, trip.UserId) : Bearer(app, trip.UserId);
        var path = cookie ? WebActive : Active;
        var empty = await client.GetFromJsonAsync<JsonElement>(path);
        var permit = await ActivePermit(client, path, empty, trip);
        await using var held = await LocationDeletionFence.BeginAsync(db, trip.UserId, default);
        var pending = ActiveSend(client, path, permit, status: HttpStatusCode.Unauthorized);
        try
        {
            await WaitForBlockAsync(await probe.AccountWait.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            var inFlight = await ActiveSend(client, path, permit);
            Assert.Equal("trip-attempt-in-flight", inFlight.GetProperty("code").GetString());
            if (cookie) await db.Users.Where(u => u.Id == trip.UserId).ExecuteUpdateAsync(
                update => update.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString()));
            else await db.ApiTokens.Where(t => t.UserId == trip.UserId).ExecuteDeleteAsync();
        }
        finally { await held!.CommitAsync(); }
        var refused = await pending;
        Assert.Single(refused.EnumerateObject());
        Assert.Equal("mutation-authority-unavailable", refused.GetProperty("code").GetString());
        using var fresh = await WebAsync(app, trip.UserId);
        Assert.True(JsonElement.DeepEquals(empty, await fresh.GetFromJsonAsync<JsonElement>(WebActive)));
    }

    /// <summary>Per-request test clock and fault injection without mutating the shared database authority singleton.</summary>
    private sealed class ActiveReceiptProbe : DbCommandInterceptor
    {
        internal bool Expired, Retired, RefuseInsert;
        internal TaskCompletionSource<int> AccountWait { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (RefuseInsert && command.CommandText.Contains("INSERT INTO public.trip_metadata_receipts"))
            {
                RefuseInsert = false;
                throw new IOException("Receipt store unavailable.");
            }
            if (command.CommandText.Contains("855") || command.CommandText.Contains("838"))
                AccountWait.TrySetResult(((NpgsqlConnection)command.Connection!).ProcessID);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Expired && command.CommandText.Contains("FROM public.trip_metadata_proof_authority WHERE singleton"))
            {
                command.CommandText = command.CommandText.Replace("clock_timestamp() AS", "(clock_timestamp() + interval '20 minutes') AS");
                if (Retired) command.CommandText = command.CommandText.Replace("retired_through AS", "(clock_timestamp() + interval '18 minutes') AS");
            }
            return ValueTask.FromResult(result);
        }
    }
}
