using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Resumes the same admitted bearer request after revocation on either side of snapshot establishment.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AreaDeletionPreview_AD01_RechecksTheIncomingBearer(bool afterSnapshot)
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var (region, area, _) = await SeedAreaDeletionAsync(db, trip);
        await using var savedPhoto = await SeedAreaPhotoAsync(db, area);
        var second = Guid.NewGuid().ToString("N");
        var owner = await db.Users.SingleAsync(row => row.Id == trip.UserId);
        db.ApiTokens.Add(new ApiToken { UserId = owner.Id, User = owner, Name = "Credential B", TokenHash = ApiTokenService.HashToken(second) });
        await db.SaveChangesAsync();
        var gate = new AreaPreviewAuthorityGate(afterSnapshot);
        await using var app = await StartAsync(db, [gate]);
        using var a = Bearer(app, trip.UserId);
        using var b = Bearer(app, second);
        var path = AreaDeletionPath(trip, area) + "/deletion-preview";
        var originals = await ReadAreaDeletionOriginalsAsync(a, trip, region, area);
        await ReadAreaPreviewAsync(a, path, originals, "AD-01 authorized A");
        var before = await ReadAreaDeletionStateAsync(trip, region);
        gate.Armed = true;
        var pending = a.PostAsJsonAsync(path, originals);
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await using var revoke = fixture.CreateContext();
            var hash = ApiTokenService.HashToken(trip.UserId);
            Assert.Equal(1, await revoke.ApiTokens.Where(row => row.UserId == trip.UserId && row.TokenHash == hash).ExecuteDeleteAsync());
        }
        finally { gate.Resume.TrySetResult(); }

        using var denied = await pending;
        var timing = afterSnapshot ? "after-snapshot" : "before-snapshot";
        var problem = await RecordAreaWireAsync($"AD-01 original A {timing}", path, denied);
        var after = await ReadAreaDeletionStateAsync(trip, region);
        AreaEvidence("persistence", $"AD-01 {timing}", new { before, after, gate.AccountReadBeforePause, gate.CredentialSqlState });
        await ReadAreaPreviewAsync(b, path, originals, $"AD-01 authorized B {timing}");
        using var invalidAtEntry = await a.PostAsJsonAsync(path, originals);
        await RecordAreaWireAsync($"AD-01 rejected at entry {timing}", path, invalidAtEntry);
        Assert.Equal(HttpStatusCode.Unauthorized, invalidAtEntry.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal("application/problem+json; charset=utf-8", denied.Content.Headers.ContentType?.ToString());
        Assert.True(denied.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new
        {
            title = "Trip edit was not applied.", status = 401, detail = "Authentication is no longer valid.",
            code = "mutation-authority-unavailable"
        }), problem));
        Assert.Equal(afterSnapshot ? PostgresErrorCodes.SerializationFailure : null, gate.CredentialSqlState);
        Assert.Equal(afterSnapshot, gate.AccountReadBeforePause);
        Assert.Equal(before.GetRawText(), after.GetRawText());
        Assert.Equal(0, await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM public.trip_metadata_receipts WHERE subject_id = {trip.UserId}
            """).SingleAsync());
    }

    /// <summary>Commits revocation between request admission and either the first snapshot statement or the token row lock.</summary>
    private sealed class AreaPreviewAuthorityGate(bool afterSnapshot) : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? CredentialSqlState { get; private set; }
        internal bool AccountReadBeforePause { get; private set; }

        /// <summary>Skips entry auth outside the transaction and observes the boundary before issuing its SQL.</summary>
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.Transaction?.IsolationLevel == IsolationLevel.RepeatableRead
                && (!afterSnapshot || IsCredentialLock(command)))
            {
                await PauseAsync(cancellationToken);
            }
            return result;
        }

        /// <summary>Proves the account lock already ran inside the preview snapshot when the later gate pauses.</summary>
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (!Armed || command.Transaction?.IsolationLevel != IsolationLevel.RepeatableRead) return result;
            if (command.CommandText.Contains("public.\"AspNetUsers\"", StringComparison.Ordinal)
                && command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal))
                AccountReadBeforePause = true;
            // If readmission is missing, still revoke after the baseline takes its first Area snapshot.
            if (afterSnapshot && !AccountReadBeforePause && command.CommandText.Contains("\"Areas\"", StringComparison.Ordinal))
                await PauseAsync(cancellationToken);
            return result;
        }

        /// <summary>Keeps the original request in flight until the other connection commits revocation.</summary>
        private async Task PauseAsync(CancellationToken cancellationToken)
        {
            Armed = false;
            Reached.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
        }

        /// <summary>Records the actual SQLSTATE on the token lock, not a synthetic fault or policy reply.</summary>
        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (IsCredentialLock(command) && eventData.Exception.GetBaseException() is PostgresException error)
                CredentialSqlState = error.SqlState;
            return Task.CompletedTask;
        }

        /// <summary>Identifies only the same-credential revalidation statement.</summary>
        private static bool IsCredentialLock(DbCommand command) =>
            command.CommandText.Contains("public.\"ApiTokens\"", StringComparison.Ordinal)
            && command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal);
    }
}
