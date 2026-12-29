using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Wayfarer.Areas.Admin.Controllers;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Own a dedicated migrated database so the compatible legacy table dies with this case.</summary>
[Collection(OperationalLoggingCollection.Name)]
public sealed class OperationalLogPostgresTests(PostgresMigrationTestFixture fixture)
    : TestBase, IClassFixture<PostgresMigrationTestFixture>
{
    /// <summary>Only deliberate audit actions reach PostgreSQL even on a previously working SQL feed.</summary>
    [PostgresFact]
    public async Task DiagnosticsLeaveLegacyTableAndApplicationHistoryIntact()
    {
        await using var db = fixture.CreateContext();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE auditlogs (message text, message_template text, level integer,
                timestamp timestamp without time zone, exception text, log_event jsonb);
            INSERT INTO auditlogs VALUES ('legacy', 'template', 2, '2020-01-01', NULL, jsonb_build_object('old', true));
            """);
        var prior = Action("Prior history");
        db.AuditLogs.Add(prior);
        await db.SaveChangesAsync();

        // Read committed data through a separate connection before the old COPY writer could run.
        await using var check = fixture.CreateContext();
        var legacy = check.Database.SqlQueryRaw<string>("SELECT to_jsonb(a)::text FROM auditlogs a");
        var sentinel = Assert.Single(await legacy.ToListAsync());
        var root = CreateTestDirectory();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Configuration["ConnectionStrings:DefaultConnection"] = fixture.ConnectionString;
        var output = await OperationalLogStorageTests.CaptureAsync(builder, TestDirectory.Storage(root), () =>
        {
            Log.Warning("Synthetic diagnostic only");
            return Task.CompletedTask;
        });
        Assert.Contains("Synthetic diagnostic only", output);
        Assert.Contains("Final diagnostic marker", output);
        Assert.Equal(sentinel, Assert.Single(await legacy.ToListAsync()));
        Assert.Equivalent(prior, await check.AuditLogs.AsNoTracking().SingleAsync(), strict: true);

        var next = Action("Explicit change");
        db.AuditLogs.Add(next);
        await db.SaveChangesAsync();
        await using var fresh = fixture.CreateContext();
        var admin = new AuditLogsController(NullLogger<AuditLogsController>.Instance, fresh);
        var result = Assert.IsType<ViewResult>(await admin.Index(next.Action));
        Assert.Equivalent(next, Assert.Single(Assert.IsType<List<AuditLog>>(result.Model)), strict: true);
    }

    /// <summary>Use whole seconds so PostgreSQL timestamp precision preserves every expected field.</summary>
    private static AuditLog Action(string action) => new()
    {
        UserId = "synthetic-actor",
        Action = action,
        Details = "Synthetic details",
        Timestamp = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).UtcDateTime
    };
}
