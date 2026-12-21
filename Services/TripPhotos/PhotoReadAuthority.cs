using Microsoft.AspNetCore.Mvc;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Initial candidate snapshot to recheck after provider I/O.</summary>
internal sealed record PhotoRead(Guid TripId, PhotoTrip Trip, PhotoProfile Profile, PhotoGallery Gallery,
    PhotoOutboundPolicy.Snapshot Policy, PlanningPhotoScope? Scope, PlanningPhotoTarget? Target)
{
    /// <summary>The comparison lifetime is the saved entity for planning media, otherwise the Trip.</summary>
    internal Guid Instance => Target?.Instance ?? Trip.InstanceId;

    /// <summary>Owner and visitor paths route back to this exact gallery or cover.</summary>
    internal string Route => $"/trip-photos/{TripId:D}/{Scope?.Route}";
}

/// <summary>Checks current local authority before any provider I/O, then again before disclosure or commit.</summary>
internal sealed class PhotoReadAuthority(TripPhotoStore store, PhotoOutboundPolicy outbound)
{
    /// <summary>A visitor request is never upgraded to an owner projection based on its cookie.</summary>
    internal async Task<PhotoRead?> ReadAsync(Guid tripId, Guid? instance, string? owner, CancellationToken ct,
        PlanningPhotoScope? scope = null, bool locked = false)
    {
        // Structural replacement takes child locks before the Trip. Unlocked reads check the owner first.
        var target = locked && scope != null ? await store.TargetAsync(scope, true, ct) : null;
        var trip = await store.TripAsync(tripId, locked, ct);
        if (trip == null || (owner == null ? !trip.IsPublic : trip.Owner != owner)) return null;
        if (!locked && scope != null) target = await store.TargetAsync(scope, false, ct);
        if (scope != null && (target == null || target.TripId != tripId || target.Owner != trip.Owner)) return null;
        if (instance.HasValue && instance != (target?.Instance ?? trip.InstanceId)) return null;
        var gallery = scope != null && target != null
            ? await store.PlanningGalleryAsync(scope, target.Instance, ct) : await store.GalleryAsync(tripId, trip, ct);
        return new(tripId, trip, await store.ProfileAsync(trip.Owner, ct), gallery, await outbound.ReadAsync(ct), scope, target);
    }

    /// <summary>Take an exact local snapshot and refuse corrupt collections instead of certifying absence.</summary>
    internal async Task<PhotoRead?> MobileSnapshotAsync(string owner, MobilePhotoTarget target, CancellationToken ct)
    {
        await using var tx = await store.SnapshotAsync(ct);
        var read = await ReadAsync(target.TripId, null, owner, ct, target.Scope);
        if (read == null) return null;
        var photos = read.Gallery.Photos;
        if (photos.Length > (target.Scope?.IsCover == true ? 1 : 30) ||
            photos.Select(photo => photo.Id).Distinct().Count() != photos.Length ||
            photos.Any(photo => photo.Id == Guid.Empty || photo.ConnectionId == Guid.Empty || string.IsNullOrEmpty(photo.Digest)))
            throw new InvalidDataException();
        await tx.CommitAsync(ct);
        return read;
    }

    /// <summary>Lock child before parent and compare the exact use under owner and policy fences.</summary>
    internal async Task<JsonResult?> MobileCurrentAsync(MobilePhotoProof proof, Func<Task<bool>> current, CancellationToken ct)
    {
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(proof.Subject, ct)) return Error(401, "unauthorized");
        var target = proof.Target;
        var read = await ReadAsync(target.TripId, null, proof.Subject, ct, target.Scope, locked: true);
        using var lease = await outbound.EnterAsync(ct);
        if (!await current()) return Error(401, "unauthorized");
        if (read == null) return Error(404, "target_unavailable");
        var use = read.Gallery.Photos.SingleOrDefault(item => item.Id == proof.Use);
        if (use == null || !target.Matches(read) || lease.Policy.Generation != proof.Policy ||
            proof != MobilePhotoProof.From(read, target, use, proof.Expires)) return Error(409, "refresh_required");
        await tx.CommitAsync(ct);
        return null;
    }

    /// <summary>Owner reads and buffered cover slots require the original gallery revision.</summary>
    internal async Task<bool> IsCurrentAsync(PhotoRead initial, CancellationToken ct) =>
        await CurrentGalleryAsync(initial, ct) != null;

    /// <summary>Visitor delivery requires the same shared attachment, not the same sibling photos.</summary>
    internal async Task<bool> IsVisitorAttachmentCurrentAsync(PhotoRead initial, PhotoAttachment attachment, CancellationToken ct) =>
        await CurrentGalleryAsync(initial, ct, new HashSet<PhotoAttachment> { attachment }) is { Photos.Length: 1 };

    /// <summary>Under the final fence, either require the original revision or retain only exact confirmed shared uses in current order.</summary>
    internal async Task<PhotoGallery?> CurrentGalleryAsync(PhotoRead initial, CancellationToken ct,
        IReadOnlySet<PhotoAttachment>? confirmed = null)
    {
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(initial.Trip.Owner, ct) ||
            await ReadUnderFenceAsync(initial, includePin: true, ct) is not { } current || current.Trip != initial.Trip ||
            (await store.ProfileAsync(current.Trip.Owner, ct)).Revision != initial.Profile.Revision) return null;
        using var lease = await outbound.EnterAsync(ct);
        if (lease.Policy.Revision != initial.Policy.Revision) return null;
        var gallery = current.Gallery;
        if (confirmed == null && gallery.Revision != initial.Gallery.Revision) return null;
        if (confirmed != null)
            gallery = gallery with { Photos = gallery.Photos.Where(photo => photo.Shared && confirmed.Contains(photo)).ToArray() };
        await tx.CommitAsync(ct);
        return gallery;
    }

    /// <summary>Protected writes require the exact gallery revision they reviewed.</summary>
    internal async Task<PhotoTrip?> SameTargetUnderFenceAsync(PhotoRead initial, bool includePin, CancellationToken ct) =>
        await ReadUnderFenceAsync(initial, includePin, ct) is { } current && current.Gallery.Revision == initial.Gallery.Revision
            ? current.Trip : null;

    /// <summary>Locks the saved target before the Trip, matching structural replacement's child-before-parent order.</summary>
    private async Task<(PhotoTrip Trip, PhotoGallery Gallery)?> ReadUnderFenceAsync(PhotoRead initial, bool includePin, CancellationToken ct)
    {
        if (initial.Scope is { } scope)
        {
            var target = await store.TargetAsync(scope, true, ct);
            if (target == null || target.Instance != initial.Instance || target.TripId != initial.TripId ||
                target.Owner != initial.Trip.Owner || target.CoverVersion != initial.Target?.CoverVersion ||
                includePin && target.PinVersion != initial.Target?.PinVersion) return null;
        }
        var trip = await store.TripAsync(initial.TripId, true, ct);
        if (trip == null || trip.InstanceId != initial.Trip.InstanceId || trip.Owner != initial.Trip.Owner) return null;
        var gallery = initial.Scope is { } use
            ? await store.PlanningGalleryAsync(use, initial.Instance, ct) : await store.GalleryAsync(initial.TripId, trip, ct);
        return (trip, gallery);
    }
}
