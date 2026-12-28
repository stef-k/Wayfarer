using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Models;

/// <summary>Exercise the pre-guide schema on the disposable migration database.</summary>
[Collection(PostgresMigrationTestCollection.Name)]
public sealed class TripGuideMigrationPostgresTests(PostgresMigrationTestFixture fixture)
{
    /// <summary>Existing public and progress consent cannot authorize an itinerary on upgrade.</summary>
    [PostgresFact]
    public async Task ExistingPublicTripStartsHidden()
    {
        const string previous = "20261204130000_VisitJournalPhotos";
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Existing", IsPublic = true, ShareProgressEnabled = true };
        try
        {
            await migrator.MigrateAsync(previous);
            // The historical schema predates the current model's generated ReplacementId.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Trips" ("Id", "UserId", "Name", "IsPublic", "ShareProgressEnabled")
                VALUES ({trip.Id}, {trip.UserId}, {trip.Name}, {trip.IsPublic}, {trip.ShareProgressEnabled})
                """);
            await migrator.MigrateAsync();
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT guide IS NULL AND guide_revision IS NOT NULL AND "IsPublic" AND "ShareProgressEnabled" AS "Value"
                FROM public."Trips" WHERE "Id" = {trip.Id}
                """).SingleAsync());
        }
        finally
        {
            await migrator.MigrateAsync();
            await db.Trips.Where(row => row.Id == trip.Id).ExecuteDeleteAsync();
            await db.Users.Where(row => row.Id == user.Id).ExecuteDeleteAsync();
        }
    }
}
