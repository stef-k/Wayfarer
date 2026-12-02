using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;

namespace Wayfarer.Services;

/// <summary>Normalized capture or verified sensor time, original coordinates and portable effect identity.</summary>
public sealed record AutomaticVisitObservation(Point Coordinates, DateTime ObservedUtc, Guid? CaptureKey = null,
    bool Filtered = false);

/// <summary>Selection and membership locked through the candidate/visit transaction.</summary>
internal sealed class AutomaticVisitPeriod(ApplicationDbContext db, string subject)
{
    internal sealed record Match(Guid PlaceId, Guid TripId, Guid InstanceId, Guid Revision, DateTime StartedAt, double Distance);

    /// <summary>Filters the owned Trip lifetime before spatial ranking and locks membership before entity loading.</summary>
    internal Task<Match?> NearestAsync(Point location, double radius, CancellationToken token) =>
        db.Database.SqlQuery<Match>($$"""
            SELECT p."Id" AS "PlaceId", t."Id" AS "TripId", t."TripInstanceId" AS "InstanceId",
                s.revision AS "Revision", s.started_at AS "StartedAt",
                ST_Distance(p."Location", ST_SetSRID(ST_MakePoint({{location.X}}, {{location.Y}}), 4326)::geography) AS "Distance"
            FROM public.active_trip_selections s
            JOIN "Trips" t ON (t."UserId", t."Id", t."TripInstanceId") = (s.subject_id, s.trip_id, s.instance_id)
            JOIN "Regions" r ON r."TripId" = t."Id" AND r."UserId" = s.subject_id
            JOIN "Places" p ON p."RegionId" = r."Id" AND p."UserId" = s.subject_id
            WHERE s.subject_id = {{subject}} AND ST_DWithin(p."Location",
                ST_SetSRID(ST_MakePoint({{location.X}}, {{location.Y}}), 4326)::geography, {{radius}})
            ORDER BY "Distance", p."Id" LIMIT 1 FOR SHARE OF t, r, p
            """).SingleOrDefaultAsync(token);

    /// <summary>Compares PostgreSQL-precision instants after lock waits, including waits inside the effect write.</summary>
    internal Task<bool> EligibleAsync(AutomaticVisitObservation ping, DateTime start, int minutes, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT {minutes} > 0 AND {ping.ObservedUtc} > {start}
                AND {ping.ObservedUtc} BETWEEN instant - make_interval(mins => {minutes}) AND instant AS "Value"
            FROM (SELECT clock_timestamp() AS instant) sample
            """).SingleAsync(token);

    /// <summary>Only captures that already earned a filtered hit have a marker.</summary>
    internal Task<bool> SuppressedAsync(Guid key, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM public.automatic_visit_keys WHERE subject_id = {subject} AND capture_key = {key}) AS "Value"
            """).SingleAsync(token);

    /// <summary>Records only owner and key in the same transaction as the filtered effect.</summary>
    internal Task RememberAsync(Guid key, CancellationToken token) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO public.automatic_visit_keys(subject_id, capture_key) VALUES ({subject}, {key})
        """, token);
}
