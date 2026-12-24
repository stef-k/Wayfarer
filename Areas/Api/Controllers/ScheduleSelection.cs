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
        if (Type == "trip") return Select(new(TripId, TripInstanceId, trip.Name, Type, Id, trip.Name, trip.Planning), dto.PhotoHint);
        if (Type == "segment")
        {
            var segment = trip.Segments.SingleOrDefault(s => s.Id == Id);
            return segment == null ? null : Select(ScheduleCard.Journey(trip.Name, TripInstanceId, segment), null);
        }
        foreach (var region in trip.Regions)
        {
            var shadow = ItineraryPresentation.IsShadowRegion(region);
            if (shadow && region.Places.Count == 0) continue;
            if (Type == "region" && region.Id == Id)
                return Select(new(TripId, TripInstanceId, trip.Name, Type, Id, region.Name, region.Planning,
                    region.DisplayOrder, shadow), dto.Regions?.Single(r => r.Id == Id).PhotoHint);
            if (Type == "place" && region.Places.SingleOrDefault(p => p.Id == Id) is { } p)
                return Select(new(TripId, TripInstanceId, trip.Name, Type, Id, p.Name, p.Planning, p.DisplayOrder,
                    false, false, region.Id, region.Name, region.DisplayOrder, p.IconName, p.MarkerColor),
                    dto.Regions?.Single(r => r.Id == region.Id).Places?.Single(item => item.Id == Id).PhotoHint);
            if (Type == "area" && region.Areas.SingleOrDefault(a => a.Id == Id) is { } a)
                return Select(new(TripId, TripInstanceId, trip.Name, Type, Id, a.Name, a.Planning, a.DisplayOrder,
                    false, false, region.Id, region.Name, region.DisplayOrder),
                    dto.Regions?.Single(r => r.Id == region.Id).Areas?.Single(item => item.Id == Id).PhotoHint);
        }
        return null;
    }

    /// <summary>Compare only the selected entry, preserving its actual current position.</summary>
    private ScheduleCard.Preview? Select(ScheduleCard card, PlanningPhotoHint? photoHint)
    {
        if ((card.Planning == null) != (EntryId == null)) return null;
        var entries = card.Entries().Where(row => row.Item.Entry.Id == EntryId).ToArray();
        if (EntryId.HasValue && entries.Length != 1) return null;
        return card.Project(entries) with { PhotoHint = photoHint };
    }
}
