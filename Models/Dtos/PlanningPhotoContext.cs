using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace Wayfarer.Models.Dtos;

/// <summary>Optional fields populated exclusively on full bearer Planning snapshots.</summary>
public abstract class PlanningPhotoContext
{
    /// <summary>Saved lifetime even for a currently empty slot.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonIgnore]
    public Guid? PhotoInstanceId { get; internal set; }

    /// <summary>Positive existence only, independent of delivery or provider health.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonIgnore]
    public PlanningPhotoHint? PhotoHint { get; internal set; }

    /// <summary>Read only local membership flags for this authorized Trip in its existing transaction.</summary>
    internal static async Task EnrichAsync(ApiTripDto dto, Trip trip, ApplicationDbContext db, CancellationToken ct)
    {
        var slots = await db.Database.SqlQuery<Slot>($"""
            SELECT t.kind AS "Kind", t.id AS "Id", t.instance AS "Instance",
                coalesce(jsonb_array_length(u.photos) > 0, false) AS "Attached"
            FROM public.planning_photo_targets t
            LEFT JOIN public.planning_photo_uses u
              ON (u.kind,u.target_id,u.instance_id) = (t.kind,t.id,t.instance)
            WHERE t.trip_id = {trip.Id} AND t.owner = {trip.UserId}
            UNION ALL
            SELECT 'trip', {trip.Id}, {trip.TripInstanceId}, EXISTS (
                SELECT FROM public.trip_photo_galleries
                WHERE trip_id = {trip.Id} AND instance_id = {trip.TripInstanceId} AND subject_id = {trip.UserId}
                    AND jsonb_array_length(photos) > 0)
            """).ToDictionaryAsync(row => (row.Kind, row.Id), ct);

        Apply(dto, "trip", trip.Id);
        foreach (var region in dto.Regions ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (region.Name != "Unassigned Places") Apply(region, "region", region.Id);
            foreach (var place in region.Places ?? []) Apply(place, "place", place.Id);
            foreach (var area in region.Areas ?? []) Apply(area, "area", area.Id);
        }

        // A missing expected target cannot certify an empty collection.
        void Apply(PlanningPhotoContext item, string kind, Guid id)
        {
            var gallery = slots[(kind, id)];
            var cover = kind is "trip" or "region" && slots[(kind + "-cover", id)].Attached;
            item.PhotoInstanceId = gallery.Instance;
            if (gallery.Attached || cover) item.PhotoHint = new(gallery.Instance, gallery.Attached, cover);
        }
    }

    /// <summary>One eligible slot, without attachment contents or provider identity.</summary>
    private sealed record Slot(string Kind, Guid Id, Guid Instance, bool Attached);
}

/// <summary>Both presence flags belong to this exact saved incarnation.</summary>
public sealed record PlanningPhotoHint(Guid Instance, bool Gallery, bool Cover);
