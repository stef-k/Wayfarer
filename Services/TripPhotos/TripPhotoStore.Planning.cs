using Microsoft.EntityFrameworkCore;

namespace Wayfarer.Services.TripPhotos;

internal sealed partial class TripPhotoStore
{
    /// <summary>Resolves the real saved owner and parent; unassigned Regions have no gallery or cover.</summary>
    internal async Task<PlanningPhotoTarget?> TargetAsync(PlanningPhotoScope scope, bool locked, CancellationToken ct)
    {
        if (!scope.IsValid) return null;
        if (locked) await LockTargetAsync(scope, ct);
        return await db.Database.SqlQuery<PlanningPhotoTarget>($"""
            SELECT instance AS "Instance", trip_id AS "TripId", owner AS "Owner",
                latitude AS "Latitude", longitude AS "Longitude", pin_version AS "PinVersion", cover_url AS "CoverUrl",
                cover_version AS "CoverVersion"
            FROM public.planning_photo_targets WHERE kind = {scope.Kind} AND id = {scope.Id}
            """).SingleOrDefaultAsync(ct);
    }

    /// <summary>Fences the saved row even when no photo-use row exists.</summary>
    private Task<List<Guid>> LockTargetAsync(PlanningPhotoScope scope, CancellationToken ct)
    {
        var query = scope.Kind switch
        {
            "place" => db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM public."Places" WHERE "Id" = {scope.Id} FOR UPDATE"""),
            "area" => db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM public."Areas" WHERE "Id" = {scope.Id} FOR UPDATE"""),
            "region" or "region-cover" => db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM public."Regions" WHERE "Id" = {scope.Id} FOR UPDATE"""),
            _ => db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM public."Trips" WHERE "Id" = {scope.Id} FOR UPDATE""")
        };
        return query.ToListAsync(ct);
    }

    /// <summary>Only the current incarnation can project a use of the target identity.</summary>
    internal async Task<PhotoGallery> PlanningGalleryAsync(PlanningPhotoScope scope, Guid instance, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<GalleryRow>($"""
            SELECT revision AS "Revision", photos::text AS "Photos"
            FROM public.planning_photo_uses WHERE kind = {scope.Kind} AND target_id = {scope.Id} AND instance_id = {instance}
            """).SingleOrDefaultAsync(ct);
        return row == null ? PhotoGallery.Empty : new(row.Revision, FromJson<PhotoAttachment[]>(row.Photos));
    }

    /// <summary>Persists one independent ordered gallery or cover use.</summary>
    internal Task SavePlanningGalleryAsync(PlanningPhotoScope scope, Guid instance, PhotoGallery gallery, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.planning_photo_uses VALUES
                ({scope.Kind}, {scope.Id}, {instance}, {gallery.Revision}, {Json(gallery.Photos)}::jsonb)
            ON CONFLICT (kind, target_id) DO UPDATE SET instance_id = EXCLUDED.instance_id,
                revision = EXCLUDED.revision, photos = EXCLUDED.photos
            """, ct);

    /// <summary>Part of the same protected source change as the separate Immich use.</summary>
    internal Task SaveAuthoredCoverAsync(PlanningPhotoScope scope, string? url, CancellationToken ct) =>
        scope.Kind == "trip-cover"
            ? db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Trips" SET "CoverImageUrl" = {url}, "UpdatedAt" = now() WHERE "Id" = {scope.Id}
                """, ct)
            : db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Regions" SET "CoverImageUrl" = {url} WHERE "Id" = {scope.Id}
                """, ct);
}
