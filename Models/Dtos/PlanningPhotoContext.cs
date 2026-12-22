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
        var slots = await SlotsAsync(db, trip.UserId, [trip.Id], [], ct);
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

    /// <summary>Restrict calendar presence to represented IDs. An empty ID filter serves a full graph.</summary>
    internal static async Task<Dictionary<(string, Guid), Slot>> SlotsAsync(ApplicationDbContext db,
        string owner, Guid[] trips, Guid[] ids, CancellationToken ct)
    {
        var all = ids.Length == 0;
        return await db.Database.SqlQuery<Slot>($"""
            SELECT t.kind AS "Kind", t.id AS "Id", t.instance AS "Instance",
                coalesce(jsonb_array_length(u.photos) > 0, false) AS "Attached"
            FROM public.planning_photo_targets t
            LEFT JOIN public.planning_photo_uses u
              ON (u.kind,u.target_id,u.instance_id) = (t.kind,t.id,t.instance)
            WHERE t.trip_id = ANY({trips}) AND t.owner = {owner} AND ({all} OR t.id = ANY({ids}))
            UNION ALL
            SELECT 'trip', r."Id", r."TripInstanceId", EXISTS (
                SELECT FROM public.trip_photo_galleries
                WHERE trip_id = r."Id" AND instance_id = r."TripInstanceId" AND subject_id = {owner}
                    AND jsonb_array_length(photos) > 0)
            FROM public."Trips" r WHERE r."Id" = ANY({trips}) AND r."UserId" = {owner} AND ({all} OR r."Id" = ANY({ids}))
            """).ToDictionaryAsync(row => (row.Kind, row.Id), ct);
    }

    /// <summary>One eligible slot, without attachment contents or provider identity.</summary>
    internal sealed record Slot(string Kind, Guid Id, Guid Instance, bool Attached);
}

/// <summary>Both presence flags belong to this exact saved incarnation.</summary>
public sealed record PlanningPhotoHint(Guid Instance, bool Gallery, bool Cover);
