using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wayfarer.Models;
using Wayfarer.Services.VisitPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Models;

/// <summary>Verifies upgrade and deliberate downgrade data boundaries on the fixture-owned database.</summary>
[Collection(PostgresMigrationTestCollection.Name)]
public sealed class VisitJournalPhotoMigrationPostgresTests(PostgresMigrationTestFixture fixture)
{
    /// <summary>Old Visits can gain private journal uses; rollback discards those choices, not Notes or prior media.</summary>
    [PostgresFact]
    public async Task ReapplyingJournalMigrationDoesNotResurrectOldGrants()
    {
        const string previous = "20261204120000_TimelinePhotos";
        var user = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Existing", IsPublic = true, ShareProgressEnabled = true };
        try
        {
            await migrator.MigrateAsync(previous);
            var visit = new PlaceVisitEvent { Id = Guid.NewGuid(), UserId = user.Id, TripIdSnapshot = trip.Id,
                TripNameSnapshot = trip.Name, NotesHtml = "<p>Existing Notes</p>", ArrivedAtUtc = DateTime.UtcNow.AddDays(-2),
                LastSeenAtUtc = DateTime.UtcNow.AddDays(-2), EndedAtUtc = DateTime.UtcNow.AddDays(-2) };
            // The historical schema predates the current model's generated ReplacementId.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Trips" ("Id", "UserId", "Name", "IsPublic", "ShareProgressEnabled")
                VALUES ({trip.Id}, {trip.UserId}, {trip.Name}, {trip.IsPublic}, {trip.ShareProgressEnabled})
                """);
            db.Add(visit);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.timeline_photo_settings VALUES ({user.Id}, {Guid.NewGuid()}, true, 100, 15)
                """);

            await migrator.MigrateAsync();
            var store = new VisitPhotoStore(db);
            var before = Assert.IsType<JournalTrip>(await store.TripAsync(trip.Id, false, CancellationToken.None));
            Assert.True(before.Progress);
            Assert.False(before.Journal);
            Assert.Equal(before.Instance, (await store.VisitAsync(user.Id, visit.Id, false, CancellationToken.None))?.TripInstance);
            var choice = JournalUse.Empty(Guid.NewGuid(), Guid.NewGuid()) with
            { Visit = visit.Id, Digest = "test-digest", Label = "private photo" };
            await store.SaveAsync(user.Id, choice, CancellationToken.None);
            await store.SetSwitchesAsync(before, false, true, CancellationToken.None);

            await migrator.MigrateAsync(previous);
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT to_regclass('public.visit_photo_placements') IS NULL AS "Value"
                """).SingleAsync());
            Assert.Equal(visit.NotesHtml, await db.PlaceVisitEvents.Where(row => row.Id == visit.Id)
                .Select(row => row.NotesHtml).SingleAsync());
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT enabled AS "Value" FROM public.timeline_photo_settings WHERE owner = {user.Id}
                """).SingleAsync());

            await migrator.MigrateAsync();
            Assert.Empty(await store.AtAsync(user.Id, visit.Id, CancellationToken.None));
            Assert.False((await store.TripAsync(trip.Id, false, CancellationToken.None))?.Journal);
        }
        finally
        {
            await migrator.MigrateAsync();
            await db.Trips.Where(row => row.Id == trip.Id).ExecuteDeleteAsync();
            await db.Users.Where(row => row.Id == user.Id).ExecuteDeleteAsync();
        }
    }
}
