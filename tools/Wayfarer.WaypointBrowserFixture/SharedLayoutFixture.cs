using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Util;

/// <summary>Seeds one run-owned User and public Trip for the existing shared-layout assertions.</summary>
public static class SharedLayoutFixture
{
    /// <summary>Dispatches managed provision and two separate exact-identity cleanup probes.</summary>
    public static async Task<bool> TryRunAsync(string command, string path, ApplicationDbContext db)
    {
        if (command == "provision-layout")
        {
            await ProvisionAsync(db, path);
            return true;
        }
        if (command is not ("cleanup-layout" or "verify-cleanup-layout")) return false;
        var manifest = JsonSerializer.Deserialize<LayoutManifest>(await File.ReadAllTextAsync(path), FixtureJson.Options)!;
        var run = Environment.GetEnvironmentVariable("WAYFARER_E2E_RUN_ID");
        if (!Guid.TryParseExact(run, "D", out _) || manifest.UserId != $"browser-layout-{run}"
            || manifest.Username != manifest.UserId || manifest.TripId == Guid.Empty)
            throw new InvalidOperationException("Shared-layout manifest does not match the managed run.");

        if (command == "cleanup-layout")
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            var owned = await db.Trips.AnyAsync(trip => trip.Id == manifest.TripId && trip.UserId == manifest.UserId);
            if (!owned && await db.Trips.AnyAsync(trip => trip.Id == manifest.TripId || trip.UserId == manifest.UserId))
                throw new InvalidOperationException("Shared-layout Trip ownership mismatch.");

            // Account deletion also cascades version and composition Trips. Quartz has no such FK.
            if (owned)
            {
                var trips = await db.Trips.Where(trip => trip.UserId == manifest.UserId).Select(trip => trip.Id).ToArrayAsync();
                foreach (var id in trips)
                {
                    await RemovePendingWarmupAsync(db, id);
                    await VerifyWarmupGoneAsync(db, id);
                }
            }
            else await VerifyWarmupGoneAsync(db, manifest.TripId);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM public.trip_metadata_receipts WHERE subject_id = {manifest.UserId}");
            await db.Groups.Where(group => group.OwnerUserId == manifest.UserId).ExecuteDeleteAsync();
            await db.Trips.Where(trip => trip.Id == manifest.TripId && trip.UserId == manifest.UserId).ExecuteDeleteAsync();
            await db.Users.Where(user => user.Id == manifest.UserId).ExecuteDeleteAsync();
            await transaction.CommitAsync();
        }
        else await VerifyWarmupGoneAsync(db, manifest.TripId);
        var receipts = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM public.trip_metadata_receipts WHERE subject_id = {manifest.UserId}) AS "Value"
            """).SingleAsync();
        if (receipts || await db.Users.AnyAsync(user => user.Id == manifest.UserId)
            || await db.Groups.AnyAsync(group => group.OwnerUserId == manifest.UserId)
            || await db.Segments.AnyAsync(segment => segment.TripId == manifest.TripId)
            || await db.PlaceVisitEvents.AnyAsync(visit => visit.UserId == manifest.UserId)
            || await db.Trips.AnyAsync(trip => trip.Id == manifest.TripId)
            || await db.ApiTokens.AnyAsync(token => token.UserId == manifest.UserId)
            || await db.UserRoles.AnyAsync(link => link.UserId == manifest.UserId)
            || await db.Regions.AnyAsync(region => region.Id == manifest.RegionId)
            || await db.Places.AnyAsync(place => place.Id == manifest.PlaceId || place.UserId == manifest.UserId))
            throw new InvalidOperationException("Shared-layout cleanup left captured fixture rows.");
        Console.WriteLine("Shared-layout fixture cleanup independently verified: User, Trip, token, role, Region, Place, Trip receipts and CacheWarmup rows=0.");
        return true;
    }

    /// <summary>After host shutdown, remove only the scheduler's linked, waiting one-shot pair.</summary>
    private static async Task RemovePendingWarmupAsync(ApplicationDbContext db, Guid tripId)
    {
        var job = $"CacheWarmupJob-{tripId}";
        var trigger = $"CacheWarmup-{tripId}";
        // Quartz DeleteJob would also remove unexpected triggers. The FK cascades just this simple detail.
        var removed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.qrtz_triggers t
            USING public.qrtz_job_details j, public.qrtz_simple_triggers s
            WHERE t.sched_name = 'QuartzScheduler' AND t.trigger_group = 'CacheWarmup' AND t.trigger_name = {trigger}
              AND t.job_group = 'CacheWarmup' AND t.job_name = {job}
              AND t.trigger_state = 'WAITING' AND t.trigger_type = 'SIMPLE'
              AND (s.sched_name, s.trigger_group, s.trigger_name) = (t.sched_name, t.trigger_group, t.trigger_name)
              AND s.repeat_count = 0 AND s.times_triggered = 0
              AND (j.sched_name, j.job_group, j.job_name) = (t.sched_name, t.job_group, t.job_name)
              AND j.job_class_name = 'Wayfarer.Jobs.CacheWarmupJob, Wayfarer' AND NOT j.is_durable
              AND convert_from(j.job_data, 'UTF8')::jsonb = jsonb_build_object('tripId', {tripId.ToString()})
            """);
        if (removed == 1)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM public.qrtz_job_details
                WHERE sched_name = 'QuartzScheduler' AND job_group = 'CacheWarmup' AND job_name = {job}
                """);
    }

    /// <summary>Any residue aborts cleanup before commit. Acquired entries can lack a job key.</summary>
    private static async Task VerifyWarmupGoneAsync(ApplicationDbContext db, Guid tripId)
    {
        var job = $"CacheWarmupJob-{tripId}";
        var trigger = $"CacheWarmup-{tripId}";
        var residue = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM public.qrtz_job_details WHERE sched_name = 'QuartzScheduler'
                    AND job_group = 'CacheWarmup' AND job_name = {job}
                UNION ALL
                SELECT FROM public.qrtz_simple_triggers WHERE sched_name = 'QuartzScheduler'
                    AND trigger_group = 'CacheWarmup' AND trigger_name = {trigger}
                UNION ALL
                SELECT FROM public.qrtz_triggers WHERE sched_name = 'QuartzScheduler'
                    AND ((trigger_group = 'CacheWarmup' AND trigger_name = {trigger})
                      OR (job_group = 'CacheWarmup' AND job_name = {job}))
                UNION ALL
                SELECT FROM public.qrtz_fired_triggers WHERE sched_name = 'QuartzScheduler'
                    AND ((trigger_group = 'CacheWarmup' AND trigger_name = {trigger})
                      OR (job_group = 'CacheWarmup' AND job_name = {job}))
            ) AS "Value"
            """).SingleAsync();
        if (residue)
            throw new InvalidOperationException($"Active or unresolved CacheWarmup work for Trip {tripId}. Check host shutdown and ownership.");
    }

    /// <summary>Records cleanup identities before insertion, including an initial connection token for replacement.</summary>
    private static async Task ProvisionAsync(ApplicationDbContext db, string path)
    {
        var run = Environment.GetEnvironmentVariable("WAYFARER_E2E_RUN_ID")!;
        var password = Environment.GetEnvironmentVariable("WAYFARER_E2E_PASSWORD")!;
        var user = new ApplicationUser
        {
            Id = $"browser-layout-{run}", UserName = $"browser-layout-{run}",
            NormalizedUserName = $"BROWSER-LAYOUT-{run}".ToUpperInvariant(),
            DisplayName = "Shared layout browser User", IsActive = true, EmailConfirmed = true,
            SecurityStamp = Guid.NewGuid().ToString("N"), ConcurrencyStamp = Guid.NewGuid().ToString("N")
        };
        user.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(user, password);
        var trip = new Trip
        {
            Id = Guid.NewGuid(), UserId = user.Id, User = user, Name = "Shared layout browser Trip",
            IsPublic = true, UpdatedAt = DateTime.UtcNow, CenterLat = 37.98, CenterLon = 23.73, Zoom = 12
        };
        var region = new Region { Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, Name = "Browser region", DisplayOrder = 1 };
        var place = new Place
        {
            Id = Guid.NewGuid(), Region = region, UserId = user.Id, Name = "Browser place", DisplayOrder = 1,
            Location = new Point(23.73, 37.98) { SRID = 4326 }
        };
        region.Places.Add(place);
        trip.Regions.Add(region);
        var role = await db.Roles.SingleAsync(role => role.NormalizedName == "USER");
        db.Users.Add(user);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = role.Id });
        db.Trips.Add(trip);
        // The Visit journal browser journey traverses real owned Visit History and Edit routes.
        var monday = new DateTime(2026, 11, 30, 10, 5, 23, DateTimeKind.Utc);
        foreach (var (start, end) in new[] {
            (monday, monday.AddMinutes(15)), (monday.Date.AddHours(-1), monday.AddMinutes(21)),
            (monday.AddDays(4), monday.AddDays(4).AddMinutes(15)) })
        {
            db.PlaceVisitEvents.Add(new PlaceVisitEvent
            {
                Id = Guid.NewGuid(), UserId = user.Id, Place = place, PlaceId = place.Id,
                TripIdSnapshot = trip.Id, TripNameSnapshot = trip.Name, RegionNameSnapshot = region.Name,
                PlaceNameSnapshot = place.Name, PlaceLocationSnapshot = new Point(23.73, 37.98) { SRID = 4326 },
                ArrivedAtUtc = start, LastSeenAtUtc = end, EndedAtUtc = end
            });
        }

        // Seed only a hash; the browser's existing replacement branch never touches a human token.
        db.ApiTokens.Add(new ApiToken
        {
            Name = ApiTokenService.ConnectionTokenName, User = user, UserId = user.Id, CreatedAt = DateTime.UtcNow,
            TokenHash = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32))).ToLowerInvariant()
        });
        var manifest = new LayoutManifest(user.Id, user.UserName!, trip.Id, region.Id, place.Id);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(manifest, FixtureJson.Options));
        await db.SaveChangesAsync();
    }

    /// <summary>Contains identifiers only; the ephemeral password is delivered through child environment.</summary>
    private sealed record LayoutManifest(string UserId, string Username, Guid TripId, Guid RegionId, Guid PlaceId);
}
