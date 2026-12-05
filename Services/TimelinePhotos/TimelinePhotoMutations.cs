using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Protected one-choice save and its fixed historical evidence, independent of later placement.</summary>
internal sealed record TimelinePhotoEdit(Guid Operation, string Review, bool ConfirmIndexed, bool ShowPublic);
internal sealed record TimelinePhotoAttempt(string Owner, Guid Operation, string Correlation,
    DateTimeOffset Expires, DateTimeOffset RetainUntil, TimelinePhotoAttemptTarget? Target = null);
/// <summary>Owner-only context for reading current placement without retaining the save body.</summary>
internal sealed record TimelinePhotoAttemptTarget(int Location, string Kind, TimelinePhotoAssetKey Asset);
internal sealed record TimelinePhotoOutcome(Guid Operation, string State, string Reason,
    int? Location, string? Asset, string? Kind, Guid? SavedUse);

/// <summary>Commits exactly one reviewed action. Recovery can seal expiry but never applies a photo choice.</summary>
internal sealed class TimelinePhotoMutations(ApplicationDbContext db, TimelinePhotoStore store, TripPhotoStore photos,
    TimelinePhotoAuthorityReader authority, PhotoOutboundPolicy outbound, PhotoAdmission admission, TimelinePhotoTokens tokens)
{
    /// <summary>Issues a bounded exact-byte attempt proof, requiring both consent steps for sharing.</summary>
    internal async Task<string?> PrepareAsync(string owner, byte[] raw, CancellationToken ct)
    {
        var edit = Edit(raw);
        if (edit == null || Review(owner, edit) is not { } review || review.Expires <= DateTimeOffset.UtcNow) return null;
        var now = await photos.ClockAsync(ct);
        var expires = review.Expires < now.AddMinutes(15) ? review.Expires : now.AddMinutes(15);
        if (expires <= now) return null;
        var target = new TimelinePhotoAttemptTarget(review.Stop.Id, review.Kind, AssetKey(review));
        return tokens.Write("attempt", new TimelinePhotoAttempt(owner, edit.Operation, Digest(raw), expires, now.AddDays(7), target));
    }

    /// <summary>Does no provider work on replay. A lost response remains recoverable after later moves and deletion.</summary>
    internal async Task<TimelinePhotoOutcome?> ExecuteAsync(string owner, byte[] raw, string? proof, CancellationToken ct)
    {
        var attempt = Attempt(owner, proof);
        var edit = Edit(raw);
        if (attempt == null || edit == null || attempt.Correlation != Digest(raw) || attempt.Operation != edit.Operation ||
            Review(owner, edit) is not { } review) return null;
        if (await ReceiptAsync(attempt, ct) is { } prior) return prior;
        var providerAccepted = await CheckProviderAsync(review, ct);
        return await CommitAsync(attempt, review, providerAccepted, ct);
    }

    /// <summary>Settles an exact attempt under the writer fence without depending on its Location or provider.</summary>
    internal async Task<TimelinePhotoOutcome?> LookupAsync(string owner, string? proof, CancellationToken ct)
    {
        if (Attempt(owner, proof) is not { } attempt) return null;
        await using var tx = await photos.BeginAsync(ct);
        return (await InspectAsync(attempt, tx, ct)).Outcome;
    }

    /// <summary>Returns historical evidence first, or the database instant at which a writer may still proceed.</summary>
    private async Task<(TimelinePhotoOutcome? Outcome, DateTimeOffset? ExecutableAt)> InspectAsync(
        TimelinePhotoAttempt attempt, IDbContextTransaction tx, CancellationToken ct)
    {
        if (!await photos.FenceAsync(attempt.Owner, ct)) return default;
        if (await ReceiptAsync(attempt, ct) is { } prior) return (prior, null);
        var now = await photos.ClockAsync(ct);
        if (now >= attempt.RetainUntil) return (MissingOutcome(attempt, "unknown", "receipt-retired"), null);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM public.timeline_photo_receipts
            WHERE owner = {attempt.Owner} AND operation = {attempt.Operation}) AS "Value"
            """).SingleAsync(ct)) return default;
        if (now < attempt.Expires) return (null, now);
        var expired = MissingOutcome(attempt, "refused", "attempt-expired");
        await RecordAsync(attempt, expired, ct);
        await tx.CommitAsync(ct);
        return (expired, null);
    }

    /// <summary>Legacy proofs have no target context. Never manufacture it from current placement.</summary>
    private TimelinePhotoOutcome MissingOutcome(TimelinePhotoAttempt attempt, string state, string reason) =>
        new(attempt.Operation, state, reason, attempt.Target?.Location,
            attempt.Target is { } target ? tokens.Write("asset", target.Asset) : null, attempt.Target?.Kind, null);

    /// <summary>Issues only an owner-scoped asset identity, not a saved revision or a placement.</summary>
    private static TimelinePhotoAssetKey AssetKey(TimelinePhotoReview review) =>
        new(review.Owner, review.Use.Connection, review.Use.Asset);

    /// <summary>Missing or retired evidence is never reconstructed from the current placement.</summary>
    private async Task<TimelinePhotoOutcome?> ReceiptAsync(TimelinePhotoAttempt attempt, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<PhotoReceiptRow>($"""
            SELECT correlation AS "Correlation", outcome::text AS "Outcome"
            FROM public.timeline_photo_receipts WHERE owner = {attempt.Owner} AND operation = {attempt.Operation}
                AND retain_until > clock_timestamp()
            """).SingleOrDefaultAsync(ct);
        return row?.Correlation == attempt.Correlation ? TripPhotoStore.FromJson<TimelinePhotoOutcome>(row.Outcome) : null;
    }

    /// <summary>Slow metadata/preview validation takes place before taking the writer fence.</summary>
    private async Task<bool> CheckProviderAsync(TimelinePhotoReview review, CancellationToken ct)
    {
        if (review.Kind is not ("add" or "move" or "replace" or "share")) return true;
        var initial = await authority.ReadAsync(review.Owner, ct);
        if (review.Media is not { Digest: not null } handle || !initial.Admits(handle)) return false;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            return (await admission.CheckAsync(initial.Access, handle.Asset, handle.Digest, initial.Profile.Rules,
                false, budget.Token, handle.Facts)).Preview != null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Commits only if all reviewed inputs still agree under the owner and Location fences.</summary>
    private async Task<TimelinePhotoOutcome?> CommitAsync(TimelinePhotoAttempt attempt, TimelinePhotoReview review,
        bool providerAccepted, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        var (outcome, executableAt) = await InspectAsync(attempt, tx, ct);
        if (executableAt is not { } now) return outcome;
        var current = await authority.ReadAsync(review.Owner, ct);
        using var lease = await outbound.EnterAsync(ct);
        var (reason, savedUse) = now >= review.Expires ? ("attempt-expired", (Guid?)null)
            : !providerAccepted ? ("photo-unavailable", null) : await ApplyAsync(review, current, lease.Policy.Revision, ct);
        var result = new TimelinePhotoOutcome(attempt.Operation, reason == "saved" ? "applied" : "refused",
            reason, review.Stop.Id, tokens.Write("asset", AssetKey(review)), review.Kind, savedUse);
        await RecordAsync(attempt, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>Acquires both records in ordered ID order before touching the one asset placement.</summary>
    private async Task<(string Reason, Guid? Revision)> ApplyAsync(TimelinePhotoReview review,
        TimelinePhotoAuthority current, long policy, CancellationToken ct)
    {
        var neighbours = review.Source == null ? new[] { review.Stop } : new[] { review.Stop, review.Source };
        foreach (var expected in neighbours.OrderBy(stop => stop.Id))
            if (await store.StopAsync(review.Owner, expected.Id, true, ct) != expected) return ("location-changed", null);
        var use = review.Use;
        if (await store.PlacementAsync(review.Owner, use.Connection, use.Asset, ct) != use ||
            await store.DismissalAsync(review.Stop.Id, use.Connection, use.Asset, ct) != review.Dismissal)
            return ("placement-changed", null);
        if (review.Media is { } media && (!current.Admits(media) || policy != media.Policy ||
            !TimelinePhotoReviewer.Matches(current, review.Stop, media))) return ("photo-changed", null);
        return ("saved", await SaveChoiceAsync(review, ct));
    }

    /// <summary>Unshare, remove, replacement and move retire the previous public URL and its verification.</summary>
    private async Task<Guid?> SaveChoiceAsync(TimelinePhotoReview review, CancellationToken ct)
    {
        var use = review.Use with { Revision = Guid.NewGuid(), PublicId = null, Verification = null };
        if (review.Kind is "dismiss" or "undo-dismiss")
        {
            await store.DismissAsync(review.Stop.Id, use.Connection, use.Asset, review.Kind == "dismiss", ct);
            return null;
        }
        if (review.Kind == "remove")
            await store.DismissAsync(review.Stop.Id, use.Connection, use.Asset, true, ct);
        var next = review.Kind switch
        {
            "remove" or "undo-add" => use with { Location = null, Digest = null, Label = null },
            "share" => use with { PublicId = Guid.NewGuid(), Verification = TripPhotoStore.Json(review.Facts) },
            "add" or "move" or "replace" => use with
            {
                Location = review.Stop.Id, Digest = review.Media?.Digest, Label = review.Label ?? "Photo"
            },
            _ => use
        };
        if (review.Kind is "add" or "move" && review.Dismissal != null)
            await store.DismissAsync(review.Stop.Id, use.Connection, use.Asset, false, ct);
        await store.SaveAsync(review.Owner, next, ct);
        return next.Revision;
    }

    /// <summary>Persists terminal evidence and prunes expired evidence only on writes.</summary>
    private async Task RecordAsync(TimelinePhotoAttempt attempt, TimelinePhotoOutcome result, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.timeline_photo_receipts WHERE owner = {attempt.Owner} AND retain_until <= clock_timestamp()
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.timeline_photo_receipts VALUES ({attempt.Owner}, {attempt.Operation}, {attempt.RetainUntil},
                {attempt.Correlation}, {TripPhotoStore.Json(result)}::jsonb)
            """, ct);
    }

    private TimelinePhotoAttempt? Attempt(string owner, string? proof) =>
        tokens.Read<TimelinePhotoAttempt>("attempt", proof) is { } attempt && attempt.Owner == owner ? attempt : null;

    private TimelinePhotoReview? Review(string owner, TimelinePhotoEdit edit) =>
        tokens.Read<TimelinePhotoReview>("review", edit.Review) is { } review && review.Owner == owner &&
        (review.Kind == "share" ? edit.ConfirmIndexed && edit.ShowPublic : !edit.ConfirmIndexed && !edit.ShowPublic) ? review : null;

    private static TimelinePhotoEdit? Edit(byte[] raw)
    {
        try { return JsonSerializer.Deserialize<TimelinePhotoEdit>(raw, JsonSerializerOptions.Web) is { Operation: var id } edit &&
            id != Guid.Empty ? edit : null; }
        catch (JsonException) { return null; }
    }

    private static string Digest(byte[] raw) => Convert.ToHexString(SHA256.HashData(raw));
}
