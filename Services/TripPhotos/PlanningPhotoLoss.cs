using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Reviewed references only. No provider access is needed to assess destructive changes.</summary>
internal sealed record PlanningPhotoLoss(string Kind, Guid Id, Guid Instance, Guid Revision, int Count, string Name)
{
    /// <summary>Choice keys cannot collide with portable content choices.</summary>
    internal string Key => $"photo-loss/{Kind}/{Id:D}";

    /// <summary>The Trip root survives; changing a competing cover source is optional.</summary>
    internal bool IsCompetingCover => Kind == "trip-cover";

    /// <summary>Serializes all destructive comparisons with gallery creation, including absent uses.</summary>
    internal static async Task FenceAsync(ApplicationDbContext db, string owner, CancellationToken ct)
    {
        if (db.Database.IsNpgsql() && !await new TripPhotoStore(db).FenceAsync(owner, ct))
            throw new TripMetadataMutationRejected(401, "mutation-authority-unavailable", "Authentication is no longer valid.");
    }

    /// <summary>Direct lifecycle writes revalidate the account and credential themselves after their entity locks.</summary>
    internal static Task LockForLifecycleAsync(ApplicationDbContext db, string owner, CancellationToken ct) =>
        db.Database.IsNpgsql() ? new TripPhotoStore(db).LockOwnerUsesAsync(owner, ct) : Task.CompletedTask;

    /// <summary>An explicitly authorized account erasure includes all of its photo references.</summary>
    internal static async Task EraseAccountMediaAsync(ApplicationDbContext db, string owner, CancellationToken ct)
    {
        await new TripPhotoStore(db).FenceAsync(owner, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.planning_photo_uses p USING public.planning_photo_targets t, public."Trips" r
                WHERE p.kind = t.kind AND p.target_id = t.id AND r."Id" = t.trip_id AND r."UserId" = {owner}
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.trip_photo_galleries g USING public."Trips" r
                WHERE r."Id" = g.trip_id AND r."UserId" = {owner}
            """, ct);
    }

    /// <summary>Reads actual destructive lifetimes, including empty and absent photo uses.</summary>
    internal static async Task<PlanningPhotoLoss[]> ReadAsync(ApplicationDbContext db, Guid trip, CancellationToken ct,
        string[]? keys = null, bool rootGallery = false, bool rootCover = true)
    {
        if (!db.Database.IsNpgsql()) return [];
        return await db.Database.SqlQuery<PlanningPhotoLoss>($"""
            SELECT t.kind AS "Kind", t.id AS "Id", t.instance AS "Instance",
                COALESCE(p.revision, {Guid.Empty}) AS "Revision", COALESCE(jsonb_array_length(p.photos), 0) AS "Count",
                t.name AS "Name"
            FROM public.planning_photo_targets t
            LEFT JOIN public.planning_photo_uses p ON t.kind = p.kind AND t.id = p.target_id AND t.instance = p.instance_id
            WHERE t.trip_id = {trip} AND (t.kind <> 'trip-cover' OR {rootCover})
                AND ({keys == null} OR t.kind || '/' || t.id::text = ANY({keys ?? []}))
            UNION ALL
            SELECT 'trip', t."Id", t."TripInstanceId", COALESCE(g.revision, {Guid.Empty}),
                COALESCE(jsonb_array_length(g.photos), 0), t."Name"
            FROM public."Trips" t LEFT JOIN public.trip_photo_galleries g
                ON g.trip_id = t."Id" AND g.instance_id = t."TripInstanceId" AND g.subject_id = t."UserId"
            WHERE t."Id" = {trip} AND {rootGallery}
            ORDER BY "Kind", "Id"
            """).ToArrayAsync(ct);
    }

    /// <summary>Removes the exact validated use before reconstruction or ordinary URL replacement.</summary>
    internal Task RetireAsync(ApplicationDbContext db, CancellationToken ct) =>
        Kind == "trip" ? db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.trip_photo_galleries WHERE trip_id = {Id} AND instance_id = {Instance} AND revision = {Revision}
            """, ct) : db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.planning_photo_uses WHERE kind = {Kind} AND target_id = {Id} AND instance_id = {Instance}
                AND revision = {Revision}
            """, ct);

    /// <summary>Photo loss is separately confirmed and must be available without Immich.</summary>
    internal static async Task RetireApprovedAsync(ApplicationDbContext db, IEnumerable<PlanningPhotoLoss> rows,
        bool approved, CancellationToken ct)
    {
        foreach (var row in rows.Where(row => row.Count > 0))
        {
            if (!approved) throw ReviewRequired();
            await row.RetireAsync(db, ct);
        }
    }

    /// <summary>Describes only saved references and their destructive effect.</summary>
    internal static string[] Describe(IEnumerable<PlanningPhotoLoss> rows) => rows.Where(row => row.Count > 0)
        .Select(row => row.Kind.EndsWith("-cover", StringComparison.Ordinal) ? $"{row.Name}: Immich cover" :
            $"{row.Name}: {row.Count} saved photos").ToArray();

    /// <summary>Uses the shared exact comparison format for Web previews.</summary>
    internal static string Fingerprint(IEnumerable<PlanningPhotoLoss> rows) => PlaceStructuralRequest.Hash(rows);

    /// <summary>Stable no-change refusal for callers without matching Web approval.</summary>
    internal static TripMetadataMutationRejected ReviewRequired() =>
        new(409, "photo_loss_web_review_required", "Review this action in Wayfarer Web");
}
