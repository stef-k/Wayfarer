namespace Wayfarer.Services.TripPhotos;

/// <summary>One initial candidate snapshot. It must still be current after provider I/O.</summary>
internal sealed record PhotoRead(Guid TripId, PhotoTrip Trip, PhotoProfile Profile, PhotoGallery Gallery,
    PhotoOutboundPolicy.Snapshot Policy);

/// <summary>Checks current local authority before any provider I/O, then again before disclosure or commit.</summary>
internal sealed class PhotoReadAuthority(TripPhotoStore store, PhotoOutboundPolicy outbound)
{
    /// <summary>A visitor request is never upgraded to an owner projection based on its cookie.</summary>
    internal async Task<PhotoRead?> ReadAsync(Guid tripId, Guid? instance, string? owner, CancellationToken ct)
    {
        var trip = await store.TripAsync(tripId, false, ct);
        if (trip == null || instance.HasValue && instance != trip.InstanceId ||
            (owner == null ? !trip.IsPublic : trip.Owner != owner)) return null;
        return new(tripId, trip, await store.ProfileAsync(trip.Owner, ct),
            await store.GalleryAsync(tripId, trip, ct), await outbound.ReadAsync(ct));
    }

    /// <summary>Pins local authority across the final decision. A superseded response is never reused.</summary>
    internal async Task<bool> IsCurrentAsync(PhotoRead initial, CancellationToken ct)
    {
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(initial.Trip.Owner, ct) ||
            !await MatchesUnderFenceAsync(initial, ct)) return false;
        using var lease = await outbound.EnterAsync(ct);
        if (lease.Policy.Revision != initial.Policy.Revision) return false;
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Reloads current state after acquiring the account and Trip locks.</summary>
    internal async Task<bool> MatchesUnderFenceAsync(PhotoRead initial, CancellationToken ct) =>
        await store.TripAsync(initial.TripId, true, ct) == initial.Trip &&
        (await store.ProfileAsync(initial.Trip.Owner, ct)).Revision == initial.Profile.Revision &&
        (await store.GalleryAsync(initial.TripId, initial.Trip, ct)).Revision == initial.Gallery.Revision;
}
