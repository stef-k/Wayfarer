using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Planning;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Logical selection within an owned Trip lifetime. A null entry requires absent Planning.</summary>
internal sealed record ScheduleSelection(Guid TripId, Guid TripInstanceId, string Type, Guid Id, Guid? EntryId)
{
    /// <summary>Reject contradictory root identity before querying the graph.</summary>
    internal bool IsValid() => TripId != Guid.Empty && TripInstanceId != Guid.Empty && Id != Guid.Empty
        && EntryId != Guid.Empty && (Type is "region" or "place" or "area" or "segment" || Type == "trip" && Id == TripId);

    /// <summary>Resolve only within the authorized graph. Photo lifetimes never decide logical membership.</summary>
    internal object? Resolve(Trip trip, ApiTripDto dto)
    {
        if (Type == "trip") return Select(trip, trip.Name, new { }, dto.PhotoHint);
        if (Type == "segment")
        {
            var segment = trip.Segments.SingleOrDefault(s => s.Id == Id);
            return segment == null ? null : Select(segment, segment.Title, ScheduleTraversal.SegmentDetails(segment), null);
        }
        foreach (var region in trip.Regions)
        {
            var shadow = ItineraryPresentation.IsShadowRegion(region);
            if (shadow && region.Places.Count == 0) continue;
            if (Type == "region" && region.Id == Id)
                return Select(region, region.Name, new { region.DisplayOrder, shadow, viewerMissing = false },
                    dto.Regions?.Single(r => r.Id == Id).PhotoHint);
            if (Type == "place" && region.Places.SingleOrDefault(p => p.Id == Id) is { } p)
                return Select(p, p.Name, new { p.DisplayOrder, p.RegionId, regionName = region.Name,
                    regionOrder = region.DisplayOrder, p.IconName, p.MarkerColor },
                    dto.Regions?.Single(r => r.Id == region.Id).Places?.Single(item => item.Id == Id).PhotoHint);
            if (Type == "area" && region.Areas.SingleOrDefault(a => a.Id == Id) is { } a)
                return Select(a, a.Name, new { a.DisplayOrder, a.RegionId, regionName = region.Name,
                    regionOrder = region.DisplayOrder, viewerMissing = false },
                    dto.Regions?.Single(r => r.Id == region.Id).Areas?.Single(item => item.Id == Id).PhotoHint);
        }
        return null;
    }

    /// <summary>Return the current position and authored facts, leaving comparison to the selecting client.</summary>
    private object? Select(IPlanningTarget target, string? name, object details, PlanningPhotoHint? photoHint)
    {
        if ((target.Planning == null) != (EntryId == null)) return null;
        var entries = ScheduleOccurrence.ReadAll(target.Planning, Type)
            .Select((item, index) => new { item, index }).Where(row => row.item.Entry.Id == EntryId).ToArray();
        if (EntryId.HasValue && entries.Length != 1) return null;
        return new { TripId, Type, Id, name, details, entries, photoHint };
    }
}
