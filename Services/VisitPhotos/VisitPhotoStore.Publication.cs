using Microsoft.EntityFrameworkCore;
using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>The saved Web switches and exact Trip lifetime; not exposed through Trip interchange.</summary>
internal sealed record JournalTrip(Guid Id, Guid Instance, string Owner, Guid Revision, bool Public, bool Progress,
    bool Journal, bool Activated);

/// <summary>Raw private policy state. A revision survives changes away from and back to the same textual delay.</summary>
internal sealed record JournalDelay(Guid Revision, string? Threshold);

/// <summary>Separate checks identify what each independent exception would expose.</summary>
internal sealed record JournalAreas(bool VisitInside, bool PhotoInside)
{
    internal bool Restricted => VisitInside || PhotoInside;
}

internal sealed partial class VisitPhotoStore
{
    /// <summary>Pin current Trip publication as part of a read or a protected write.</summary>
    internal async Task<JournalTrip?> TripAsync(Guid id, bool locked, CancellationToken ct)
    {
        const string sql = """
            SELECT "Id", "TripInstanceId" AS "Instance", "UserId" AS "Owner", "JournalSwitchRevision" AS "Revision",
                "IsPublic" AS "Public", "ShareProgressEnabled" AS "Progress", "ShowJournalPhotos" AS "Journal",
                "JournalActivated" AS "Activated" FROM public."Trips" WHERE "Id" = {0}
            """;
        return (await db.Database.SqlQueryRaw<JournalTrip>(locked ? sql + " FOR UPDATE" : sql, id).ToListAsync(ct))
            .SingleOrDefault();
    }

    /// <summary>Both switches publish in one write. Activation is remembered across privacy changes.</summary>
    internal Task SetSwitchesAsync(JournalTrip trip, bool progress, bool journal, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Trips" SET "ShareProgressEnabled" = {progress}, "ShowJournalPhotos" = {journal},
                "JournalActivated" = "JournalActivated" OR {journal},
                "UpdatedAt" = greatest("UpdatedAt", clock_timestamp()) WHERE "Id" = {trip.Id}
            """, ct);

    /// <summary>Apply the same live Place → Region → original Trip check to listing and delivery.</summary>
    internal async Task<bool> IsLinkedAsync(JournalTrip trip, JournalVisit visit, bool locked, CancellationToken ct)
    {
        if (visit.Trip != trip.Id || visit.TripInstance != trip.Instance || visit.Place == null) return false;
        const string sql = """
            SELECT true AS "Value" FROM public."Places" p JOIN public."Regions" r ON r."Id" = p."RegionId"
            WHERE p."Id" = {0} AND r."TripId" = {1}
            """;
        return (await db.Database.SqlQueryRaw<bool>(locked ? sql + " FOR SHARE OF p, r" : sql,
            visit.Place.Value, trip.Id).ToListAsync(ct)).SingleOrDefault();
    }

    /// <summary>Delay is defined even with the owner's Timeline switched off.</summary>
    internal Task<JournalDelay?> DelayAsync(string owner, CancellationToken ct) =>
        db.Database.SqlQuery<JournalDelay>($"""
            SELECT "JournalDelayRevision" AS "Revision", "PublicTimelineTimeThreshold" AS "Threshold"
            FROM public."AspNetUsers" WHERE "Id" = {owner} AND "IsActive"
            """).SingleOrDefaultAsync(ct);

    /// <summary>Uses the public Timeline polygon-interior semantics, including points on a boundary.</summary>
    internal Task<JournalAreas> AreasAsync(string owner, JournalVisit visit, TimelinePhotoFacts facts, CancellationToken ct) =>
        db.Database.SqlQuery<JournalAreas>($"""
            SELECT coalesce(bool_or(ST_Contains(h."Area"::geometry,
                    ST_SetSRID(ST_MakePoint({visit.Longitude}, {visit.Latitude}), 4326))), false) AS "VisitInside",
                coalesce(bool_or(ST_Contains(h."Area"::geometry,
                    ST_SetSRID(ST_MakePoint({facts.Longitude}, {facts.Latitude}), 4326))), false) AS "PhotoInside"
            FROM public."HiddenAreas" h WHERE h."UserId" = {owner} AND h."Area" IS NOT NULL
            """).SingleAsync(ct);
}
