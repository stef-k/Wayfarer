using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Validates an entire reviewed write before applying any of its choices.</summary>
internal sealed class VisitPhotoCommit(VisitPhotoStore store, VisitPhotoPrivacy privacy)
{
    internal async Task<string> ApplyAsync(TimelinePhotoAuthority current, long policy, JournalSwitchEdit? switches,
        JournalReview[] reviews, CancellationToken ct)
    {
        var trip = switches == null ? null : await store.TripAsync(switches.Trip, true, ct);
        if (switches != null && (trip is not { Public: true } || trip.Owner != current.Owner ||
            trip.Revision != switches.Revision || trip.Activated && reviews.Length > 0)) return "trip-sharing-changed";
        // A Place delete locks the Place before clearing its Visits. Use the same order here.
        if (trip != null)
            foreach (var review in reviews)
                if (review.Use.KeepPrivate || !await store.IsLinkedAsync(trip, review.Target, true, ct))
                    return "bulk-selection-changed";
        var visits = reviews.SelectMany(review => new[] { review.Target, review.Source }).OfType<JournalVisit>();
        foreach (var visit in visits.Distinct().OrderBy(item => item.Id))
            if (await store.VisitAsync(current.Owner, visit.Id, true, ct) != visit) return "visit-changed";
        foreach (var review in reviews)
        {
            var refused = await ValidateAsync(current, policy, review, ct);
            if (refused != null) return refused;
        }
        foreach (var review in reviews) await SaveChoiceAsync(review, ct);
        if (switches != null && trip != null) await store.SetSwitchesAsync(trip, switches.Progress, switches.Journal, ct);
        return "saved";
    }

    private async Task<string?> ValidateAsync(TimelinePhotoAuthority current, long policy, JournalReview review, CancellationToken ct)
    {
        var use = review.Use;
        if (review.Media is { Origin: { } origin, OriginVersion: { } revision } &&
            (await store.VisitAsync(review.Owner, origin, true, ct))?.Version != revision) return "search-visit-changed";
        if (await store.UseAsync(review.Owner, use.Connection, use.Asset, ct) != use ||
            await store.DismissalAsync(review.Target.Id, use.Connection, use.Asset, ct) != review.Dismissal)
            return "placement-changed";
        if (review.Media is { } media && (!current.Admits(media.Media) || policy != media.Media.Policy ||
            !VisitPhotoReviewer.Matches(review.Target, media, current.Settings))) return "photo-changed";
        // Outstanding approvals issued before a replacement must also respect the saved digest.
        if (review.Kind == "share" && (use.Digest == null || review.Media?.Media.Digest != use.Digest)) return "photo-changed";
        if (review.Kind is not ("delay-on" or "area-on")) return null;
        if (use.Facts is not { } facts || review.Restrictions is not { } seen ||
            await privacy.ReadAsync(review.Owner, review.Target, facts, ct) is not { } rules) return "restriction-changed";
        return review.Kind == "delay-on"
            ? rules.Delayed && rules.DelayRevision == seen.DelayRevision ? null : "delay-changed"
            : rules.Areas.Restricted && rules.Areas == seen.Areas ? null : "hidden-area-changed";
    }

    private async Task SaveChoiceAsync(JournalReview review, CancellationToken ct)
    {
        var use = review.Use with { Revision = Guid.NewGuid() };
        var id = review.Target.Id;
        if (review.Kind is "dismiss" or "undo-dismiss")
        {
            await store.DismissAsync(id, use.Connection, use.Asset, review.Kind == "dismiss", ct);
            return;
        }
        if (review.Kind == "remove" || review.Kind is "move" or "add" && review.Dismissal != null)
            await store.DismissAsync(id, use.Connection, use.Asset, review.Kind == "remove", ct);
        var next = review.Kind switch
        {
            "remove" or "undo-add" => use.Retire() with { Visit = null, Digest = null, Label = null, KeepPrivate = false },
            "unshare" or "keep-private" => use.Retire() with { KeepPrivate = true },
            "share" => Include(use, review),
            "add" or "move" or "replace" => use.Retire() with
            { Visit = id, Digest = review.Media?.Media.Digest, Label = review.Media?.Media.Label ?? "Photo", KeepPrivate = false },
            "delay-on" => use with { DelayApproval = review.Restrictions?.DelayRevision },
            "delay-off" => use with { DelayApproval = null },
            "area-on" => use with { AreaApproval = use.AreaRules },
            "area-off" => use with { AreaApproval = null },
            _ => throw new InvalidOperationException("Unknown reviewed journal choice.")
        };
        await store.SaveAsync(review.Owner, next, ct);
    }

    /// <summary>Applies exactly the facts and derivative checked during confirmation.</summary>
    private static JournalUse Include(JournalUse use, JournalReview review)
    {
        var media = review.Media?.Media;
        if (media is not { Digest: not null, Facts: not null }) throw new InvalidOperationException("Missing reviewed evidence.");
        return use.Include(media.Facts);
    }
}
