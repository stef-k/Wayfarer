using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>The exact state displayed for one owner decision, including the source when moving.</summary>
internal sealed record JournalReview(string Owner, string Kind, JournalVisit Target, JournalVisit? Source,
    JournalUse Use, Guid? Dismissal, JournalMedia? Media, JournalRestrictions? Restrictions, DateTimeOffset Expires)
{
    internal bool VerifyPhoto => Kind is "add" or "replace" or "move" or "share" or "delay-on" or "area-on";
}

/// <summary>The saved journal preview must be reselected from the owner catalog before sharing.</summary>
internal sealed class JournalPreviewChanged : Exception;

/// <summary>Builds owner consent from the current Visit, placement, derivative and indexed facts.</summary>
internal sealed class VisitPhotoReviewer(VisitPhotoStore store, VisitPhotoAuthority authority,
    VisitPhotoTokens tokens, PhotoAdmission admission, VisitPhotoPrivacy privacy)
{
    internal async Task<object?> ReadAsync(string owner, Guid id, Guid version, string kind, string? handle, CancellationToken ct)
    {
        var visit = await store.VisitAsync(owner, id, false, ct);
        if (visit == null || visit.Version != version) return null;
        var reviewed = kind is "choose" or "dismiss" or "undo-dismiss"
            ? await CandidateAsync(owner, visit, kind, handle, ct)
            : await ExistingAsync(owner, visit, kind, handle, ct);
        if (reviewed == null) return null;
        var media = reviewed.Media?.Media;
        return new
        {
            reviewed.Kind, reviewed.Target, reviewed.Source, Label = media?.Label ?? reviewed.Use.Label,
            Facts = media?.Facts ?? reviewed.Use.Facts, reviewed.Restrictions,
            Preview = reviewed.VerifyPhoto && media != null ? tokens.Write("media", new JournalMedia(media)) : null,
            Review = tokens.Write("review", reviewed)
        };
    }

    /// <summary>Every suggestion is tied to one saved choice, even when only one Visit matches.</summary>
    internal static bool Matches(JournalVisit target, JournalMedia choice, TimelinePhotoSettings settings) =>
        choice.Media.Settings == null || choice.Media.Facts is { } facts &&
        choice.Visit == target.Id && choice.Lifetime == target.Lifetime && choice.Version == target.Version &&
        VisitPhotoAuthority.Distance(target, facts, settings) != null;

    private async Task<JournalReview?> CandidateAsync(string owner, JournalVisit visit, string kind, string? handle, CancellationToken ct)
    {
        var choice = tokens.Read<JournalMedia>(kind == "choose" ? "selected" : "media", handle);
        var initial = await authority.ReadAsync(owner, ct);
        if (choice == null || !initial.Admits(choice.Media) || !Matches(visit, choice, initial.Settings) ||
            kind != "choose" && choice.Media.Settings == null) return null;
        if (choice.Origin is { } origin &&
            (await store.VisitAsync(owner, origin, false, ct))?.Version != choice.OriginVersion) return null;
        var key = choice.Media;
        var use = await store.UseAsync(owner, key.Connection, key.Asset, ct);
        // An existing Visit accepts a new representation only from a deliberately previewed catalog choice.
        if (use.Visit == visit.Id)
        {
            if (kind != "choose" || key.Settings != null || key.Digest == null || key.Digest == use.Digest) return null;
            return new(owner, "replace", visit, null, use,
                await store.DismissalAsync(visit.Id, key.Connection, key.Asset, ct), choice, null, DateTimeOffset.UtcNow.AddMinutes(15));
        }
        var dismissal = await store.DismissalAsync(visit.Id, key.Connection, key.Asset, ct);
        if (kind == "undo-dismiss" ? dismissal == null : dismissal != null && key.Settings != null) return null;
        var source = use.Visit is { } id ? await store.VisitAsync(owner, id, false, ct) : null;
        if (use.Visit.HasValue && source == null) return null;
        return new(owner, kind == "choose" ? source == null ? "add" : "move" : kind, visit, source, use,
            dismissal, choice, null, DateTimeOffset.UtcNow.AddMinutes(15));
    }

    private async Task<JournalReview?> ExistingAsync(string owner, JournalVisit visit, string kind, string? handle, CancellationToken ct)
    {
        if (kind is not ("share" or "unshare" or "keep-private" or "remove" or "undo-add" or
            "delay-on" or "delay-off" or "area-on" or "area-off")) return null;
        var existing = tokens.Read<JournalExisting>("existing", handle);
        if (existing == null || existing.Key.Owner != owner || existing.Visit != visit.Id ||
            existing.Lifetime != visit.Lifetime || existing.Version != visit.Version) return null;
        var use = await store.UseAsync(owner, existing.Key.Connection, existing.Key.Asset, ct);
        if (use.Visit != visit.Id || use.Revision != existing.Use) return null;
        var dismissed = await store.DismissalAsync(visit.Id, use.Connection, use.Asset, ct);
        var review = new JournalReview(owner, kind, visit, null, use, dismissed, null, null, DateTimeOffset.UtcNow.AddMinutes(15));
        return review.VerifyPhoto ? await WithEvidenceAsync(review, ct) : review;
    }

    /// <summary>Each new exception requires current facts and the specific active restriction.</summary>
    private async Task<JournalReview?> WithEvidenceAsync(JournalReview review, CancellationToken ct)
    {
        var (owner, kind, visit, _, use, _, _, _, _) = review;
        if ((kind == "share") == use.PublicId.HasValue) return null;
        var initial = await authority.ReadAsync(owner, ct);
        if (initial.Access == null || initial.Profile.ConnectionId != use.Connection) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        if (use.Digest == null) return null;
        var photo = await admission.CheckAsync(initial.Access, use.Asset, use.Digest,
            initial.Profile.Rules, true, budget.Token, use.Facts);
        if (!await authority.IsCurrentAsync(initial, ct)) return null;
        if (kind == "share" && photo.State == PhotoAdmission.Changed) throw new JournalPreviewChanged();
        if (photo.Preview == null || photo.Facts == null) return null;
        var rules = await privacy.ReadAsync(owner, visit, photo.Facts, ct);
        if (kind == "delay-on" && rules is not { Delayed: true } ||
            kind == "area-on" && rules?.Areas.Restricted != true) return null;
        var media = initial.Handle(use.Asset) with { Digest = photo.Preview.Digest, Facts = photo.Facts, Label = photo.Label };
        return review with { Media = new(media), Restrictions = rules };
    }
}
