using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Saved Visit facts used for matching and exact review. Notes are not matching inputs.</summary>
internal sealed record JournalVisit(Guid Id, Guid Lifetime, Guid Version, Guid Trip, Guid? TripInstance, Guid? Place,
    string Name, DateTime Arrived, DateTime LastSeen, DateTime? Ended, double? Latitude, double? Longitude)
{
    internal DateTime Until => Ended ?? LastSeen;
    internal bool Matchable => Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180 &&
        Arrived.Year > 1 && Until.Year < 9999 && Until >= Arrived;
}

/// <summary>One revisioned placement per connected image, with an absent state to prevent stale writes.</summary>
internal sealed record JournalUse(Guid Connection, Guid Asset, Guid Revision, Guid? Visit, string? Digest,
    string? Label, bool KeepPrivate, Guid? PublicId, string? Verified, Guid? DelayApproval, Guid? AreaApproval, Guid AreaRules)
{
    internal static JournalUse Empty(Guid connection, Guid asset) =>
        new(connection, asset, Guid.Empty, null, null, null, false, null, null, null, null, Guid.Empty);

    internal TimelinePhotoFacts? Facts => Verified == null ? null : TripPhotoStore.FromJson<TimelinePhotoFacts>(Verified);

    /// <summary>Private corrections and moves must never retain a retired public capability.</summary>
    internal JournalUse Retire() => this with { PublicId = null, Verified = null, DelayApproval = null, AreaApproval = null };

    /// <summary>A deliberate inclusion mints a fresh opaque URL with no privacy exceptions.</summary>
    internal JournalUse Include(TimelinePhotoFacts facts) => Retire() with
    {
        PublicId = Guid.NewGuid(), Verified = TripPhotoStore.Json(facts), KeepPrivate = false
    };
}

/// <summary>Reads and locks Visit authority independently of the provider.</summary>
internal sealed record JournalPair(Guid Asset, Guid Visit, bool Dismissed);

internal sealed partial class VisitPhotoStore(ApplicationDbContext db)
{
    private const string VisitFields = """
        v."Id", v."JournalLifetime" AS "Lifetime", v."JournalVersion" AS "Version", v."TripIdSnapshot" AS "Trip",
        v."JournalTripInstance" AS "TripInstance", v."PlaceId" AS "Place", v."PlaceNameSnapshot" AS "Name",
        v."ArrivedAtUtc" AS "Arrived", v."LastSeenAtUtc" AS "LastSeen", v."EndedAtUtc" AS "Ended",
        ST_Y(v."PlaceLocationSnapshot"::geometry) AS "Latitude", ST_X(v."PlaceLocationSnapshot"::geometry) AS "Longitude"
        """;
    private const string UseFields = """
        p.connection AS "Connection", p.asset AS "Asset", p.revision AS "Revision", p.visit AS "Visit",
        p.digest AS "Digest", p.label AS "Label", p.keep_private AS "KeepPrivate", p.public_id AS "PublicId",
        p.verified::text AS "Verified", p.delay_approval AS "DelayApproval", p.area_approval AS "AreaApproval",
        p.area_rules AS "AreaRules"
        """;

    /// <summary>Locks the saved Visit after the owner fence and before mutating a use.</summary>
    internal async Task<JournalVisit?> VisitAsync(string owner, Guid id, bool locked, CancellationToken ct)
    {
        const string sql = "SELECT " + VisitFields + """
             FROM public."PlaceVisitEvents" v WHERE v."Id" = {0} AND v."UserId" = {1}
            """;
        return (await db.Database.SqlQueryRaw<JournalVisit>(locked ? sql + " FOR SHARE" : sql, id, owner).ToListAsync(ct))
            .SingleOrDefault();
    }

    /// <summary>Read other owned Visits in one overlap query, never one provider scan per Visit.</summary>
    internal Task<List<JournalVisit>> OverlapAsync(string owner, DateTime from, DateTime to, CancellationToken ct) =>
        db.Database.SqlQueryRaw<JournalVisit>("SELECT " + VisitFields + """
             FROM public."PlaceVisitEvents" v WHERE v."UserId" = {0} AND v."PlaceLocationSnapshot" IS NOT NULL
              AND v."ArrivedAtUtc" <= {2} AND COALESCE(v."EndedAtUtc", v."LastSeenAtUtc") >= {1}
              ORDER BY v."ArrivedAtUtc", v."Id"
            """, owner, from, to).ToListAsync(ct);

    /// <summary>Reads the current placement even after detachment, without asking Immich.</summary>
    internal async Task<JournalUse> UseAsync(string owner, Guid connection, Guid asset, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<JournalUse>("SELECT " + UseFields + """
             FROM public.visit_photo_placements p WHERE p.owner = {0} AND p.connection = {1} AND p.asset = {2}
            """, owner, connection, asset).SingleOrDefaultAsync(ct) ?? JournalUse.Empty(connection, asset);

    /// <summary>Page only attached Visit uses in PostgreSQL UUID order, with one lookahead.</summary>
    internal Task<List<PhotoAttachment>> PageAsync(string owner, Guid visit, Guid after, CancellationToken ct) =>
        db.Database.SqlQuery<PhotoAttachment>($"""
            SELECT revision AS "Id", connection AS "ConnectionId", asset AS "AssetId", digest AS "Digest",
                   public_id IS NOT NULL AS "Shared"
            FROM public.visit_photo_placements
            WHERE owner = {owner} AND visit = {visit} AND revision > {after}
            ORDER BY revision LIMIT 31
            """).ToListAsync(ct);

    /// <summary>Reads a fixed set of opaque Visit-use candidates, not a public projection.</summary>
    internal Task<List<JournalUse>> AtAsync(string owner, Guid visit, CancellationToken ct) =>
        db.Database.SqlQueryRaw<JournalUse>("SELECT " + UseFields + """
             FROM public.visit_photo_placements p WHERE p.owner = {0} AND p.visit = {1} ORDER BY p.revision
            """, owner, visit).ToListAsync(ct);

    /// <summary>Finds reviewed bulk candidates or public capabilities in a stable nonchronological order.</summary>
    internal Task<List<JournalUse>> ForTripAsync(string owner, Guid trip, Guid instance, bool shared, Guid? photo,
        CancellationToken ct) =>
        db.Database.SqlQueryRaw<JournalUse>("SELECT " + UseFields + """
             FROM public.visit_photo_placements p JOIN public."PlaceVisitEvents" v ON v."Id" = p.visit
             WHERE p.owner = {0} AND v."UserId" = {0} AND v."TripIdSnapshot" = {1} AND v."JournalTripInstance" = {2}
               AND (CASE WHEN {3} THEN p.public_id IS NOT NULL ELSE p.public_id IS NULL AND NOT p.keep_private END)
               AND ({4}::uuid IS NULL OR p.public_id = {4}) ORDER BY p.public_id, p.revision
            """, owner, trip, instance, shared, (object?)photo ?? DBNull.Value).ToListAsync(ct);

    /// <summary>Writes an exact choice after validating all affected Visit rows.</summary>
    internal Task SaveAsync(string owner, JournalUse use, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.visit_photo_placements VALUES ({owner}, {use.Connection}, {use.Asset},
                {use.Revision}, {use.Visit}, {use.Digest}, {use.Label}, {use.KeepPrivate}, {use.PublicId},
                {use.Verified}::jsonb, {use.DelayApproval}, {use.AreaApproval}, {use.AreaRules})
            ON CONFLICT (owner, connection, asset) DO UPDATE SET revision = EXCLUDED.revision,
                visit = EXCLUDED.visit, digest = EXCLUDED.digest, label = EXCLUDED.label,
                keep_private = EXCLUDED.keep_private, public_id = EXCLUDED.public_id, verified = EXCLUDED.verified,
                delay_approval = EXCLUDED.delay_approval, area_approval = EXCLUDED.area_approval, area_rules = EXCLUDED.area_rules
            """, ct);

    /// <summary>Reads choices for the entire scan without a query per photo or Visit.</summary>
    internal Task<List<JournalPair>> ScanPairsAsync(string owner, Guid connection, Guid[] assets, Guid[] visits,
        CancellationToken ct) => db.Database.SqlQuery<JournalPair>($"""
        SELECT asset AS "Asset", visit AS "Visit", false AS "Dismissed" FROM public.visit_photo_placements
        WHERE owner = {owner} AND connection = {connection} AND asset = ANY({assets}) AND visit IS NOT NULL
        UNION ALL
        SELECT asset AS "Asset", visit AS "Visit", true AS "Dismissed" FROM public.visit_photo_dismissals
        WHERE connection = {connection} AND asset = ANY({assets}) AND visit = ANY({visits})
        """).ToListAsync(ct);

    /// <summary>Reads the exact state of one photo–Visit dismissal pair.</summary>
    internal Task<Guid?> DismissalAsync(Guid visit, Guid connection, Guid asset, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT revision AS "Value" FROM public.visit_photo_dismissals
            WHERE visit = {visit} AND connection = {connection} AND asset = {asset}
            """).SingleOrDefaultAsync(ct);

    /// <summary>Dismissals survive matching changes, but never a Visit lifetime.</summary>
    internal Task DismissAsync(Guid visit, Guid connection, Guid asset, bool dismiss, CancellationToken ct) => dismiss
        ? db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.visit_photo_dismissals VALUES ({visit}, {connection}, {asset}, gen_random_uuid())
            ON CONFLICT (visit, connection, asset) DO UPDATE SET revision = EXCLUDED.revision
            """, ct)
        : db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.visit_photo_dismissals WHERE visit = {visit} AND connection = {connection} AND asset = {asset}
            """, ct);

    /// <summary>Matching has its own saved opt-in, separate from Timeline settings.</summary>
    internal async Task<TimelinePhotoSettings> SettingsAsync(string owner, CancellationToken ct) =>
        await db.Database.SqlQuery<TimelinePhotoSettings>($"""
            SELECT revision AS "Revision", enabled AS "Enabled", metres AS "Metres", minutes AS "Minutes"
            FROM public.visit_photo_settings WHERE owner = {owner}
            """).SingleOrDefaultAsync(ct) ?? TimelinePhotoSettings.Default;

    /// <summary>Every saved setting change retires outstanding discovery and confirmation references.</summary>
    internal Task SaveSettingsAsync(string owner, TimelinePhotoSettings settings, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.visit_photo_settings VALUES ({owner}, {settings.Revision}, {settings.Enabled},
                {settings.Metres}, {settings.Minutes})
            ON CONFLICT (owner) DO UPDATE SET revision = EXCLUDED.revision, enabled = EXCLUDED.enabled,
                metres = EXCLUDED.metres, minutes = EXCLUDED.minutes
            """, ct);
}
