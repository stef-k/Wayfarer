using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NetTopologySuite.Geometries;
using System.Runtime.ExceptionServices;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Models;

/// <summary>Executes segment-measurement migration history on a disposable PostgreSQL database.</summary>
[Collection(PostgresMigrationTestCollection.Name)]
public sealed class SegmentMeasurementMigrationPostgresTests(PostgresMigrationTestFixture fixture)
{
    private const string PreviousMigration = "20260802085255_AddSegmentWaypoints";

    /// <summary>Executes exact-base Up, backfill, constraint, Down, and re-Up without recalculating legacy values.</summary>
    [PostgresFact]
    public async Task Migration_ExactBaseBackfillsConstrainsDowngradesAndReapplies()
    {
        fixture.RequireAvailable();
        var user = await fixture.CreateUserAsync();
        var tripId = Guid.NewGuid();
        var manualId = Guid.NewGuid();
        var automaticId = Guid.NewGuid();
        var nullSpeedId = Guid.NewGuid();
        var inactiveSpeedId = Guid.NewGuid();
        var missingProfileId = Guid.NewGuid();
        var unknownModeId = Guid.NewGuid();
        var whitespaceModeId = Guid.NewGuid();
        var incompleteRouteId = Guid.NewGuid();
        var unknownMode = $"unknown-{Guid.NewGuid():N}";
        var nullSpeedProfileId = Guid.NewGuid();
        var inactiveSpeedProfileId = Guid.NewGuid();
        await using var context = fixture.CreateContext();
        var migrator = context.GetService<IMigrator>();
        Exception? primary = null;
        try
        {
            await migrator.MigrateAsync(PreviousMigration);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO public."Trips" ("Id", "UserId", "Name", "IsPublic", "ShareProgressEnabled", "UpdatedAt") VALUES ({tripId}, {user.Id}, {"Measurement migration fixture"}, FALSE, FALSE, CURRENT_TIMESTAMP)""");
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO public."Segments" ("Id", "UserId", "TripId", "Mode", "EstimatedDuration", "EstimatedDistanceKm", "DisplayOrder", "Notes") VALUES ({manualId}, {user.Id}, {tripId}, {"walk"}, {TimeSpan.FromSeconds(91)}, {12.345d}, {1}, {"manual"})""");
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO public."Segments" ("Id", "UserId", "TripId", "Mode", "EstimatedDuration", "EstimatedDistanceKm", "DisplayOrder", "Notes") VALUES ({automaticId}, {user.Id}, {tripId}, {"walk"}, {null as TimeSpan?}, {7.654d}, {2}, {"automatic"})""");
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO public."TransportProfiles" ("Id", "Key", "Label", "Category", "PlanningSpeedKmh", "SortOrder", "IsActive", "IsSeeded") VALUES ({nullSpeedProfileId}, {"fixture-null-speed"}, {"Null speed"}, {"Test"}, {null as double?}, {901}, TRUE, FALSE), ({inactiveSpeedProfileId}, {"fixture-inactive-speed"}, {"Inactive speed"}, {"Test"}, {12d}, {902}, FALSE, FALSE)""");
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
            INSERT INTO public."Segments" ("Id", "UserId", "TripId", "Mode", "EstimatedDuration", "EstimatedDistanceKm", "RouteGeometry", "DisplayOrder", "Notes") VALUES
            ({nullSpeedId}, {user.Id}, {tripId}, {"fixture-null-speed"}, {null as TimeSpan?}, {3.21d}, ST_GeomFromText('LINESTRING(0 0,1 1)',4326), {3}, {"null speed"}),
            ({inactiveSpeedId}, {user.Id}, {tripId}, {"fixture-inactive-speed"}, {null as TimeSpan?}, {4.32d}, ST_GeomFromText('LINESTRING(1 1,2 2)',4326), {4}, {"inactive"}),
            ({missingProfileId}, {user.Id}, {tripId}, {string.Empty}, {null as TimeSpan?}, {5.43d}, {null as LineString}, {5}, {"missing"}),
            ({unknownModeId}, {user.Id}, {tripId}, {unknownMode}, {null as TimeSpan?}, {6.54d}, ST_GeomFromText('LINESTRING(2 2,3 3)',4326), {6}, {"unknown"}),
            ({whitespaceModeId}, {user.Id}, {tripId}, {"   "}, {null as TimeSpan?}, {7.65d}, {null as LineString}, {7}, {"whitespace"}),
            ({incompleteRouteId}, {user.Id}, {tripId}, {"walk"}, {null as TimeSpan?}, {null as double?}, {null as LineString}, {8}, {"incomplete"})
            """);

            await migrator.MigrateAsync();

            var values = await context.Segments.AsNoTracking().Where(item => item.TripId == tripId)
                .OrderBy(item => item.DisplayOrder).ToArrayAsync();
            Assert.Equal(EstimatedDurationSource.Manual, values[0].EstimatedDurationSource);
            Assert.Equal(TimeSpan.FromSeconds(91), values[0].EstimatedDuration);
            Assert.Equal(12.345d, values[0].EstimatedDistanceKm);
            Assert.Equal(EstimatedDurationSource.Automatic, values[1].EstimatedDurationSource);
            Assert.Null(values[1].EstimatedDuration);
            Assert.Equal(7.654d, values[1].EstimatedDistanceKm);
            Assert.All(values.Skip(2), item => Assert.Equal(EstimatedDurationSource.Automatic, item.EstimatedDurationSource));
            Assert.Equal([3.21d, 4.32d, 5.43d, 6.54d, 7.65d, null], values.Skip(2).Select(item => item.EstimatedDistanceKm));
            Assert.Equal(["null speed", "inactive", "missing", "unknown", "whitespace", "incomplete"], values.Skip(2).Select(item => item.Notes));
            Assert.Equal([3, 4, 5, 6, 7, 8], values.Skip(2).Select(item => item.DisplayOrder));
            Assert.NotNull(values.Single(item => item.Id == nullSpeedId).RouteGeometry);
            Assert.Equal(nullSpeedProfileId, values.Single(item => item.Id == nullSpeedId).TransportProfileId);
            Assert.Equal(inactiveSpeedProfileId, values.Single(item => item.Id == inactiveSpeedId).TransportProfileId);
            Assert.Null(values.Single(item => item.Id == missingProfileId).TransportProfileId);
            await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"""UPDATE public."Segments" SET "EstimatedDurationSource" = 2 WHERE "Id" = {automaticId}"""));

            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""UPDATE public."Segments" SET "EstimatedDuration" = {TimeSpan.FromMinutes(1)}, "EstimatedDurationSource" = 0 WHERE "Id" = {automaticId}""");
            await migrator.MigrateAsync(PreviousMigration);
            Assert.False(await ColumnExistsAsync(context, "Segments", "EstimatedDurationSource"));
            await migrator.MigrateAsync();
            Assert.True(await ColumnExistsAsync(context, "Segments", "EstimatedDurationSource"));
            Assert.Equal(EstimatedDurationSource.Manual,
                (await context.Segments.AsNoTracking().SingleAsync(item => item.Id == manualId)).EstimatedDurationSource);
            Assert.Equal(EstimatedDurationSource.Manual,
                (await context.Segments.AsNoTracking().SingleAsync(item => item.Id == automaticId)).EstimatedDurationSource);
        }
        catch (Exception failure) { primary = failure; }
        finally
        {
            try { await migrator.MigrateAsync(); }
            catch when (primary is not null)
            {
                primary.Data["PostgresMigrationRestore"] = "Latest migration restoration also failed.";
            }
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
    }


    /// <summary>Upgrading a provider route keeps its precise active estimate without inventing a trusted basis.</summary>
    [PostgresFact]
    public async Task ProviderBasisMigration_PreservesLegacyManualAndAutomaticValues()
    {
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Legacy provider estimates" };
        var automatic = Guid.NewGuid();
        var manual = Guid.NewGuid();
        var estimate = TimeSpan.FromTicks(121254330);
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        Exception? primary = null;
        try
        {
            await migrator.MigrateAsync("20261128120000_TripStructureExecutorClaims");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Segments" ("Id", "UserId", "TripId", "Mode", "DisplayOrder", "EstimatedDuration",
                    "EstimatedDurationSource", "RouteGeometry", "RouteProvider", "RouteStorageMode") VALUES
                    ({automatic}, {user.Id}, {trip.Id}, 'walk', 1, {estimate}, 0, ST_GeomFromText('LINESTRING(0 0,1 1)',4326), 'geoapify', 'persistent'),
                    ({manual}, {user.Id}, {trip.Id}, 'walk', 2, {estimate}, 1, ST_GeomFromText('LINESTRING(0 0,1 1)',4326), 'geoapify', 'persistent')
                """);

            await migrator.MigrateAsync();
            var segments = await db.Segments.AsNoTracking().Where(row => row.TripId == trip.Id)
                .OrderBy(row => row.DisplayOrder).ToArrayAsync();
            Assert.Equal([EstimatedDurationSource.Automatic, EstimatedDurationSource.Manual], segments.Select(row => row.EstimatedDurationSource));
            Assert.All(segments, row =>
            {
                Assert.Equal(estimate, row.EstimatedDuration);
                Assert.Null(row.ProviderAutomaticTicks);
                Assert.Null(row.ProviderRouteDigest);
                Assert.Equal("providerUnavailable", SegmentDuration.Qualify(row).SavedInputs);
            });
            await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"""UPDATE public."Segments" SET "ProviderAutomaticTicks" = 10 WHERE "Id" = {manual}"""));
        }
        catch (Exception failure) { primary = failure; }
        finally
        {
            try { await migrator.MigrateAsync(); }
            catch when (primary != null) { primary.Data["PostgresMigrationRestore"] = "Latest migration restoration also failed."; }
        }
        if (primary != null) ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private static async Task<bool> ColumnExistsAsync(ApplicationDbContext context, string table, string column)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name=@table AND column_name=@column)";
        command.Parameters.Add(new NpgsqlParameter("table", table));
        command.Parameters.Add(new NpgsqlParameter("column", column));
        if (command.Connection!.State != System.Data.ConnectionState.Open) await command.Connection.OpenAsync();
        return (bool)(await command.ExecuteScalarAsync())!;
    }
}
