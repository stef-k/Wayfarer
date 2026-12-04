using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Owner-only routing grants for attached media and separate receipt placement reads.</summary>
internal sealed record TimelinePhotoAssetKey(string Owner, Guid Connection, Guid Asset);
internal sealed record TimelinePhotoExisting(TimelinePhotoAssetKey Key, int Location, Guid Lifetime, Guid Version, Guid Use);
internal sealed record TimelinePhotoReviewRequest(int Location, Guid? Version, string? Handle, string Kind);

/// <summary>Immutable state used for the owner's final choice, including the old use when moving.</summary>
internal sealed record TimelinePhotoReview(string Owner, string Kind, TimelinePhotoStop Stop, TimelinePhotoStop? Source,
    TimelinePhotoPlacement Use, Guid? Dismissal, TimelinePhotoHandle? Media, string? Label, TimelinePhotoFacts? Facts,
    DateTimeOffset Expires);

/// <summary>Builds a reviewed save from saved state and the exact preview or sharing facts shown to the owner.</summary>
internal sealed class TimelinePhotoReviewer(TimelinePhotoStore store, TimelinePhotoAuthorityReader authority,
    TimelinePhotoTokens tokens, PhotoAdmission admission)
{
    /// <summary>Explicit placement confirmation distinguishes an addition, move and private replacement.</summary>
    internal async Task<object?> ReviewAsync(string owner, TimelinePhotoReviewRequest request, CancellationToken ct)
    {
        var stop = await store.StopAsync(owner, request.Location, false, ct);
        if (stop == null || request.Version != stop.Version) return null;
        var review = request.Kind is "choose" or "dismiss" or "undo-dismiss"
            ? await CandidateAsync(owner, stop, request, ct) : await ExistingAsync(owner, stop, request, ct);
        return review == null ? null : new
        {
            review.Kind, Target = review.Stop, review.Source, review.Label, review.Facts,
            review = tokens.Write("review", review)
        };
    }

    /// <summary>A match may be dismissed without fetching its preview, but placement requires an approved derivative.</summary>
    private async Task<TimelinePhotoReview?> CandidateAsync(string owner, TimelinePhotoStop stop,
        TimelinePhotoReviewRequest request, CancellationToken ct)
    {
        var media = tokens.Read<TimelinePhotoHandle>(request.Kind == "choose" ? "selection" : "handle", request.Handle);
        var initial = await authority.ReadAsync(owner, ct);
        if (media == null || !initial.Admits(media) || !Matches(initial, stop, media) ||
            request.Kind != "choose" && media.Settings == null) return null;
        var use = await store.PlacementAsync(owner, media.Connection, media.Asset, ct);
        var dismissal = await store.DismissalAsync(stop.Id, media.Connection, media.Asset, ct);
        // Only a newly previewed catalog choice can replace the existing representation in place.
        if (use.Location == stop.Id)
            return request.Kind == "choose" && media is { Catalog: true, Digest: not null } && media.Digest != use.Digest
                ? new(owner, "replace", stop, null, use, dismissal, media, media.Label, null, DateTimeOffset.UtcNow.AddMinutes(15))
                : null;
        if (request.Kind == "undo-dismiss" ? dismissal == null : dismissal != null && media.Settings != null) return null;
        var source = use.Location is int id ? await store.StopAsync(owner, id, false, ct) : null;
        if (use.Location.HasValue && source == null) return null;
        var kind = request.Kind == "choose" ? source == null ? "add" : "move" : request.Kind;
        return new(owner, kind, stop, source, use, dismissal, media, media.Label, null, DateTimeOffset.UtcNow.AddMinutes(15));
    }

    /// <summary>Owner can remove or unshare without a network request. Sharing reads current exact indexed facts.</summary>
    private async Task<TimelinePhotoReview?> ExistingAsync(string owner, TimelinePhotoStop stop,
        TimelinePhotoReviewRequest request, CancellationToken ct)
    {
        var handle = tokens.Read<TimelinePhotoExisting>("existing", request.Handle);
        if (handle == null || handle.Key.Owner != owner || handle.Location != stop.Id || handle.Lifetime != stop.Lifetime ||
            handle.Version != stop.Version || request.Kind is not ("remove" or "undo-add" or "unshare" or "share")) return null;
        var use = await store.PlacementAsync(owner, handle.Key.Connection, handle.Key.Asset, ct);
        if (use.Location != stop.Id || use.Revision != handle.Use) return null;
        var dismissal = await store.DismissalAsync(stop.Id, use.Connection, use.Asset, ct);
        TimelinePhotoHandle? media = null;
        if (request.Kind == "share")
        {
            if (use.PublicId != null) return null;
            var initial = await authority.ReadAsync(owner, ct);
            if (initial.Profile.ConnectionId != use.Connection) return null;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(20));
            var checkedPhoto = await admission.CheckAsync(initial.Access, use.Asset, use.Digest, initial.Profile.Rules, false, budget.Token);
            if (checkedPhoto.Preview == null || checkedPhoto.Facts == null || !await authority.IsCurrentAsync(initial, ct)) return null;
            media = initial.Handle(use.Asset) with { Digest = use.Digest, Facts = checkedPhoto.Facts };
        }
        return new(owner, request.Kind, stop, null, use, dismissal, media, use.Label, media?.Facts,
            DateTimeOffset.UtcNow.AddMinutes(15));
    }

    /// <summary>Only suggested placements need to still qualify. Manual placements can have no indexed facts.</summary>
    internal static bool Matches(TimelinePhotoAuthority authority, TimelinePhotoStop stop, TimelinePhotoHandle media) =>
        media.Settings == null || media.Facts != null && authority.Distance(stop, media.Facts) != null;
}
