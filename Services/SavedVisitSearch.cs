using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services;

/// <summary>Owner history uses saved labels and arrival times even when the live graph has changed.</summary>
internal static class SavedVisitSearch
{
    /// <summary>Apply literal substring filters to the full labels before any transport projection.</summary>
    internal static IQueryable<PlaceVisitEvent> Search(ApplicationDbContext db, string owner,
        DateTime? fromUtc, DateTime? untilUtc, Guid? tripId, string? status, string? placeName, string? regionName)
    {
        var query = db.PlaceVisitEvents.AsNoTracking().Where(v => v.UserId == owner);
        if (fromUtc.HasValue) query = query.Where(v => v.ArrivedAtUtc >= fromUtc.Value);
        if (untilUtc.HasValue) query = query.Where(v => v.ArrivedAtUtc < untilUtc.Value);
        if (tripId.HasValue) query = query.Where(v => v.TripIdSnapshot == tripId.Value);
        if (string.Equals(status, "open", StringComparison.OrdinalIgnoreCase))
            query = query.Where(v => v.EndedAtUtc == null);
        if (string.Equals(status, "closed", StringComparison.OrdinalIgnoreCase))
            query = query.Where(v => v.EndedAtUtc != null);
        if (!string.IsNullOrEmpty(placeName))
        {
            var label = placeName.ToLower();
            query = query.Where(v => v.PlaceNameSnapshot != null && v.PlaceNameSnapshot.ToLower().Contains(label));
        }
        if (!string.IsNullOrEmpty(regionName))
        {
            var label = regionName.ToLower();
            query = query.Where(v => v.RegionNameSnapshot != null && v.RegionNameSnapshot.ToLower().Contains(label));
        }
        return query;
    }

    /// <summary>Break arrival ties before applying either reader's offset.</summary>
    internal static IOrderedQueryable<PlaceVisitEvent> NewestFirst(this IQueryable<PlaceVisitEvent> query) =>
        query.OrderByDescending(v => v.ArrivedAtUtc).ThenByDescending(v => v.Id);
}
