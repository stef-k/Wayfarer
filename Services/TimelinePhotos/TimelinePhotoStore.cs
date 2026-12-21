using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>A saved Location lifetime and its reviewed matching inputs, excluding presentation and Notes.</summary>
internal sealed record TimelinePhotoStop(int Id, Guid Lifetime, Guid Version, DateTime Instant, double? Latitude,
    double? Longitude, string Zone, DateOnly? RecordedDate);

/// <summary>One revisioned state per connected asset. Detached rows prevent stale absent-state writes.</summary>
internal sealed record TimelinePhotoPlacement(Guid Connection, Guid Asset, Guid Revision, int? Location,
    string? Digest, string? Label, Guid? PublicId, string? Verification)
{
    internal static TimelinePhotoPlacement Empty(Guid connection, Guid asset) =>
        new(connection, asset, Guid.Empty, null, null, null, null, null);

    /// <summary>Saved verification is not a substitute for checking current provider facts.</summary>
    internal TimelinePhotoFacts? Facts => Verification == null ? null : TripPhotoStore.FromJson<TimelinePhotoFacts>(Verification);
}

/// <summary>Persisted opt-in and match controls. Installation limits are applied before scanning or confirming.</summary>
internal sealed record TimelinePhotoSettings(Guid Revision, bool Enabled, int Metres, int Minutes)
{
    internal static readonly TimelinePhotoSettings Default = new(Guid.Empty, false, 100, 15);
}

/// <summary>PostgreSQL state shared by private reads, exact writes and visitor revalidation.</summary>
internal sealed class TimelinePhotoStore(ApplicationDbContext db)
{
    private const string StopFields = """
        l."Id", l."TimelinePhotoLifetime" AS "Lifetime", l."TimelinePhotoPositionVersion" AS "Version",
        CASE WHEN isfinite(l."LocalTimestamp") THEN l."LocalTimestamp" ELSE timestamptz '0001-01-02T00:00:00Z' END AS "Instant",
        ST_Y(l."Coordinates"::geometry) AS "Latitude", ST_X(l."Coordinates"::geometry) AS "Longitude",
        l."TimeZoneId" AS "Zone", l."CaptureLocalTimestamp"::date AS "RecordedDate"
        """;
    private const string PlacementFields = """
        connection AS "Connection", asset AS "Asset", revision AS "Revision", location AS "Location",
        digest AS "Digest", label AS "Label", public_id AS "PublicId", verified::text AS "Verification"
        """;

    /// <summary>Locks the actual record after the owner fence and before mutating any use row.</summary>
    internal async Task<TimelinePhotoStop?> StopAsync(string owner, int id, bool locked, CancellationToken ct)
    {
        const string prefix = "SELECT " + StopFields + """
             FROM public."Locations" l WHERE l."Id" = {0} AND l."UserId" = {1}
            """;
        var rows = await db.Database.SqlQueryRaw<TimelinePhotoStop>(locked ? prefix + " FOR SHARE" : prefix,
            id, owner).ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    /// <summary>Uses the qualified civil membership prior to filters, sampling or paging.</summary>
    internal Task<List<TimelinePhotoStop>> DayAsync(string owner, TimelineCalendarScope scope, CancellationToken ct)
    {
        var predicate = new HistoryPredicate(owner, scope.Query, ct);
        // #977: Only internal SQL composition. HistoryPredicate.Add binds all selection, zone and owner inputs.
        var sql = $"""
            SELECT {StopFields} FROM public."Locations" l WHERE {predicate.OwnerWhere} AND {predicate.Matches}
                AND ({HistoryPredicate.PositionValid}) ORDER BY l."LocalTimestamp", l."Id"
            """;
        return db.Database.SqlQueryRaw<TimelinePhotoStop>(sql, predicate.CopyParameters()).ToListAsync(ct);
    }

    /// <summary>Returns the current state even after detachment, without asking Immich.</summary>
    internal async Task<TimelinePhotoPlacement> PlacementAsync(string owner, Guid connection, Guid asset, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<TimelinePhotoPlacement>("SELECT " + PlacementFields + """
             FROM public.timeline_photo_placements WHERE owner = {0} AND connection = {1} AND asset = {2}
            """, owner, connection, asset).SingleOrDefaultAsync(ct) ?? TimelinePhotoPlacement.Empty(connection, asset);

    /// <summary>Reads unprojected owner state or already shared visitor candidates at the exact Location.</summary>
    internal Task<List<TimelinePhotoPlacement>> AtAsync(string owner, int location, bool shared, CancellationToken ct) =>
        db.Database.SqlQueryRaw<TimelinePhotoPlacement>("SELECT " + PlacementFields + """
             FROM public.timeline_photo_placements WHERE owner = {0} AND location = {1}
                AND (NOT {2} OR public_id IS NOT NULL) ORDER BY revision
            """, owner, location, shared).ToListAsync(ct);

    /// <summary>One PostgreSQL UUID keyset page plus a single lookahead. Never load the Web gallery.</summary>
    internal Task<List<PhotoAttachment>> PageAsync(string owner, int location, Guid after, CancellationToken ct) =>
        db.Database.SqlQuery<PhotoAttachment>($"""
            SELECT revision AS "Id", connection AS "ConnectionId", asset AS "AssetId", digest AS "Digest",
                   public_id IS NOT NULL AS "Shared"
            FROM public.timeline_photo_placements
            WHERE owner = {owner} AND location = {location} AND revision > {after}
            ORDER BY revision LIMIT 31
            """).ToListAsync(ct);

    /// <summary>Looks up an opaque visitor URL without a cookie-based upgrade.</summary>
    internal Task<string?> PublicOwnerAsync(int location, CancellationToken ct) =>
        (from row in db.Locations.AsNoTracking() join user in db.Users.AsNoTracking() on row.UserId equals user.Id
         where row.Id == location && user.IsActive select row.UserId).SingleOrDefaultAsync(ct);

    /// <summary>Only the current placement revision is written, under the same owner fence as profile changes.</summary>
    internal Task SaveAsync(string owner, TimelinePhotoPlacement use, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.timeline_photo_placements VALUES ({owner}, {use.Connection}, {use.Asset},
                {use.Revision}, {use.Location}, {use.Digest}, {use.Label}, {use.PublicId}, {use.Verification}::jsonb)
            ON CONFLICT (owner, connection, asset) DO UPDATE SET revision = EXCLUDED.revision,
                location = EXCLUDED.location, digest = EXCLUDED.digest, label = EXCLUDED.label,
                public_id = EXCLUDED.public_id, verified = EXCLUDED.verified
            """, ct);

    /// <summary>Only the exact record and connected asset pair may be absent, dismissed, or undismissed.</summary>
    internal async Task<Guid?> DismissalAsync(int location, Guid connection, Guid asset, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid?>($"""
            SELECT revision AS "Value" FROM public.timeline_photo_dismissals
            WHERE location = {location} AND connection = {connection} AND asset = {asset}
            """).SingleOrDefaultAsync(ct);

    /// <summary>A dismissal is independent of thresholds and survives reloading the Day.</summary>
    internal Task DismissAsync(int location, Guid connection, Guid asset, bool dismiss, CancellationToken ct) => dismiss
        ? db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.timeline_photo_dismissals VALUES ({location}, {connection}, {asset}, gen_random_uuid())
            ON CONFLICT (location, connection, asset) DO UPDATE SET revision = EXCLUDED.revision
            """, ct)
        : db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.timeline_photo_dismissals WHERE location = {location} AND connection = {connection} AND asset = {asset}
            """, ct);

    /// <summary>Missing settings are explicitly off, not an implicit initial scan.</summary>
    internal async Task<TimelinePhotoSettings> SettingsAsync(string owner, CancellationToken ct) =>
        await db.Database.SqlQuery<TimelinePhotoSettings>($"""
            SELECT revision AS "Revision", enabled AS "Enabled", metres AS "Metres", minutes AS "Minutes"
            FROM public.timeline_photo_settings WHERE owner = {owner}
            """).SingleOrDefaultAsync(ct) ?? TimelinePhotoSettings.Default;

    /// <summary>Every saved setting change invalidates prior matching grants and cursors.</summary>
    internal Task SaveSettingsAsync(string owner, TimelinePhotoSettings settings, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.timeline_photo_settings VALUES ({owner}, {settings.Revision}, {settings.Enabled},
                {settings.Metres}, {settings.Minutes})
            ON CONFLICT (owner) DO UPDATE SET revision = EXCLUDED.revision, enabled = EXCLUDED.enabled,
                metres = EXCLUDED.metres, minutes = EXCLUDED.minutes
            """, ct);
}
