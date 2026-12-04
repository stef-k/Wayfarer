using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Services;

/// <summary>Creates an owned Trip shell and its canonical Unassigned Region in one save.</summary>
internal static class TripShellCreation
{
    /// <summary>Rejects live photo links as ordinary covers and attaches only server-owned children.</summary>
    internal static async Task SaveAsync(ApplicationDbContext db, Trip trip, string owner, CancellationToken token)
    {
        if (ImageProxyHelper.IsLiveTripPhoto(trip.CoverImageUrl))
            throw new TripMetadataMutationRejected(400, "trip-cover-url-invalid", "A live photo link cannot be used as an ordinary cover.");
        trip.Id = trip.Id == Guid.Empty ? Guid.NewGuid() : trip.Id;
        trip.UserId = owner;
        trip.UpdatedAt = DateTime.UtcNow;
        trip.Regions = [new Region
        {
            Id = Guid.NewGuid(), TripId = trip.Id, UserId = owner, Name = "Unassigned Places", DisplayOrder = 0
        }];
        trip.Segments = [];
        trip.Tags = [];
        db.Trips.Add(trip);
        await db.SaveChangesAsync(token);
    }

    /// <summary>Reads the shell projection from persisted values under the caller's transaction.</summary>
    internal static async Task<TripLifecycleResult> ProjectAsync(ApplicationDbContext db, Guid id, string continuation,
        CancellationToken token)
    {
        var saved = await db.Trips.AsNoTracking().SingleAsync(trip => trip.Id == id, token);
        var region = await db.Regions.AsNoTracking().Where(row => row.TripId == id)
            .Select(row => new { row.Id, row.DisplayOrder }).SingleAsync(token);
        string[] fields = ["name", "notes", "isPublic", "center", "zoom", "coverImage"];
        return new(true, new
        {
            format = 1, outcome = "created", tripId = saved.Id, fallbackRegionId = region.Id,
            fallbackRegionOrder = region.DisplayOrder, saved.IsPublic, saved.ShareProgressEnabled,
            fieldDigests = fields.ToDictionary(field => field, field => TripMetadataResultDigests.For(field, saved)),
            updatedAtUtc = saved.UpdatedAt, continuation
        });
    }
}
