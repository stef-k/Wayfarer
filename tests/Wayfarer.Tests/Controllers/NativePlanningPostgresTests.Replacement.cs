using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class NativePlanningPostgresTests
{
    /// <summary>A supplied marker cannot cross either insertion or a detached full update, even on ID reuse.</summary>
    [PostgresFact]
    public async Task ReplacementIdentityBelongsToTheDatabase()
    {
        var user = await fixture.CreateUserAsync();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "First" };
        fixture.RegisterTrip(trip.Id);
        var supplied = Guid.NewGuid();
        await using var db = fixture.CreateContext();
        db.Entry(trip).Property(t => t.ReplacementId).CurrentValue = supplied;
        db.Add(trip);
        await db.SaveChangesAsync();
        var original = trip.ReplacementId;
        Assert.NotEqual(Guid.Empty, original);
        Assert.NotEqual(supplied, original);
        Assert.DoesNotContain(original.ToString(), JsonSerializer.Serialize(trip));
        Assert.DoesNotContain(original.ToString(), Newtonsoft.Json.JsonConvert.SerializeObject(trip));

        db.ChangeTracker.Clear();
        trip.Name = "Edited";
        trip.Notes = "Gate";
        db.Entry(trip).Property(t => t.ReplacementId).CurrentValue = supplied;
        db.Update(trip);
        await db.SaveChangesAsync();
        var saved = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id);
        Assert.Equal("Edited", saved.Name);
        Assert.Equal(original, saved.ReplacementId);

        await db.Trips.Where(t => t.Id == trip.Id).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        var reused = new Trip { Id = trip.Id, UserId = user.Id, Name = "Second" };
        db.Add(reused);
        await db.SaveChangesAsync();
        Assert.NotEqual(saved.TripInstanceId, reused.TripInstanceId);
        Assert.NotEqual(original, reused.ReplacementId);
        Assert.NotEqual(Guid.Empty, reused.ReplacementId);
    }

    /// <summary>Plain bearer import has no replay identity. Both approved uploads replace the same graph.</summary>
    [PostgresFact]
    public async Task IndependentIdenticalBearerImportsRotateEvenWithoutDeletion()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var incoming = await NativeTripGraph.Query(db).SingleAsync(t => t.Id == trip.Id);
        var xml = TripWayfarerKmlExporter.BuildKml(incoming, true);
        Assert.DoesNotContain(trip.ReplacementId.ToString(), xml);
        var bytes = Encoding.UTF8.GetBytes(xml);
        db.ApiTokens.Add(new ApiToken { UserId = trip.UserId, User = null!, Name = "Bearer import",
            TokenHash = ApiTokenService.HashToken(trip.UserId) });
        await db.SaveChangesAsync();
        await using var app = await StartLifecycleImportHostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        var markers = new HashSet<Guid> { trip.ReplacementId };
        for (var i = 0; i < 2; i++)
        {
            using var preview = await client.PostAsync("/api/trips/native/review", Multipart(bytes, null, null));
            preview.EnsureSuccessStatusCode();
            var review = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("review");
            using var upload = Multipart(bytes, null, null);
            upload.Add(new StringContent("Upsert"), "mode");
            upload.Add(new StringContent(review.GetProperty("token").GetString()!), "reviewToken");
            using var imported = await client.PostAsync("/api/trips/native/import", upload);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());
            await using var verify = fixture.CreateContext();
            var current = await verify.Trips.SingleAsync(t => t.Id == trip.Id);
            Assert.Equal(trip.TripInstanceId, current.TripInstanceId);
            Assert.True(markers.Add(current.ReplacementId));
            Assert.DoesNotContain(current.ReplacementId.ToString(), await imported.Content.ReadAsStringAsync());
        }
    }

    /// <summary>Cancellation at the final credential barrier rolls back even the already rebuilt children.</summary>
    [PostgresFact]
    public async Task CancelledReplacementLeavesOriginalRoot()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var service = new TripImportService(db, NullLogger<TripImportService>.Instance);
        var xml = TripWayfarerKmlExporter.BuildKml(await NativeTripGraph.Query(db).SingleAsync(t => t.Id == trip.Id), true);
        var preview = await service.ReviewNativeAsync(File(xml), trip.UserId);
        Assert.Equal(trip.ReplacementId, (await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id)).ReplacementId);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ImportNativeForBearerAsync(
            File(xml), trip.UserId, TripImportMode.Upsert, new(preview.Token, []), async token =>
            {
                var staged = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id, token);
                Assert.NotEqual(trip.ReplacementId, staged.ReplacementId);
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
                return true;
            }, cancel.Token));
        await using var verify = fixture.CreateContext();
        Assert.Equal(trip.ReplacementId, (await verify.Trips.SingleAsync(t => t.Id == trip.Id)).ReplacementId);
    }
}
