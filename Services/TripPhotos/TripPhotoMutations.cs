using Wayfarer.Util;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Owner gallery edits carry the exact lifetime, compared revision and one explicit operation.</summary>
public sealed record PhotoEdit(Guid Operation, Guid Instance, Guid Revision, string Kind,
    string[]? Selections, Guid[]? Order, Guid? Attachment, bool? Shared, string? CoverBase = null, string? Url = null, Guid? CoverVersion = null);

/// <summary>Protected attempt correlation independent of the current gallery.</summary>
internal sealed record PhotoAttempt(string Owner, Guid Trip, Guid Instance, Guid Operation, string Digest,
    DateTimeOffset ExecuteUntil, DateTimeOffset RetainUntil, PlanningPhotoScope? Scope = null);

/// <summary>Owner-only evidence about a zero-based index in the exact submitted selection array.</summary>
internal sealed record PhotoSelectionFailure(int Index, string Reason);

/// <summary>Terminal result. Its historical attachment IDs and revision never replace a fresh gallery read.</summary>
internal sealed record PhotoOutcome(Guid Operation, string State, string Reason, Guid? SavedRevision, Guid[] Changed,
    PhotoSelectionFailure[]? SelectionFailures = null);

/// <summary>Atomic Trip-photo edits and durable exact-attempt lookup. No provider wait holds a writer fence.</summary>
public sealed class TripPhotoMutations
{
    internal const int MaximumPhotos = 30;
    internal const string ProofHeader = TripMetadataIdentity.ProofHeader;
    private readonly TripPhotoStore store;
    private readonly PhotoReadAuthority authority;
    private readonly PhotoOutboundPolicy outbound;
    private readonly PhotoProfileService profiles;
    private readonly TripPhotoPicker picker;
    private readonly PhotoAdmission admission;
    private readonly IDataProtector attempts;

    internal TripPhotoMutations(TripPhotoStore store, PhotoReadAuthority authority, PhotoOutboundPolicy outbound,
        PhotoProfileService profiles, TripPhotoPicker picker, PhotoAdmission admission, IDataProtectionProvider protection)
    {
        this.store = store;
        this.authority = authority;
        this.outbound = outbound;
        this.profiles = profiles;
        this.picker = picker;
        this.admission = admission;
        attempts = protection.CreateProtector("Wayfarer.TripPhotos.Attempt.1");
    }

    /// <summary>Issues a bounded exact-body permit before the owner can submit a write.</summary>
    internal async Task<string?> PrepareAsync(string owner, Guid trip, byte[] raw, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var edit = ReadEdit(raw, scope);
        if (edit == null || await authority.ReadAsync(trip, edit.Instance, owner, ct, scope) == null) return null;
        var now = await store.ClockAsync(ct);
        var attempt = new PhotoAttempt(owner, trip, edit.Instance, edit.Operation, Digest(owner, trip, raw, scope),
            now.AddMinutes(15), now.AddDays(7), scope);
        return attempts.Protect(TripPhotoStore.Json(attempt));
    }

    /// <summary>Checks exact correlation, prevalidates selected sources, then commits the mutation and receipt together.</summary>
    internal async Task<PhotoOutcome?> ExecuteAsync(string owner, Guid trip, string? proof, byte[] raw, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var attempt = ReadAttempt(owner, trip, proof, scope);
        var edit = ReadEdit(raw, scope);
        if (attempt == null || edit == null || attempt.Operation != edit.Operation || attempt.Instance != edit.Instance ||
            attempt.Digest != Digest(owner, trip, raw, scope)) return null;

        var prior = await ReadOutcomeAsync(attempt, ct);
        if (prior != null) return prior;
        var read = await authority.ReadAsync(trip, edit.Instance, owner, ct, scope);
        var plan = read == null || read.Gallery.Revision != edit.Revision ||
            scope?.IsCover == true && (read.Target?.CoverUrl != edit.CoverBase || read.Target?.CoverVersion != edit.CoverVersion)
            ? PhotoEditPlan.Refused("gallery-changed")
            : await PlanAsync(read, edit, ct);
        return await CommitAsync(attempt, read, plan, ct);
    }

    /// <summary>Unobserved lookup cannot settle a still-executable write. Expiry is established under its writer fence.</summary>
    internal async Task<PhotoOutcome?> LookupAsync(string owner, Guid trip, string? proof, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var attempt = ReadAttempt(owner, trip, proof, scope);
        if (attempt == null) return null;
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(owner, ct)) return null;
        var outcome = await ReadOutcomeAsync(attempt, ct);
        if (outcome != null) return outcome;
        var now = await store.ClockAsync(ct);
        if (now < attempt.ExecuteUntil) return null;
        return await SealExpiredAsync(attempt, now, tx, ct);
    }

    /// <summary>Uses the shared exact-byte digest framing; JSON normalization cannot turn another request into this one.</summary>
    private static string Digest(string owner, Guid trip, byte[] raw, PlanningPhotoScope? scope) =>
        TripMetadataIdentity.Digest("trip-photos-1", scope?.Route ?? "gallery", owner, "web", trip, raw);

    /// <summary>Validates owner, route and authenticated attempt evidence before using a receipt.</summary>
    private PhotoAttempt? ReadAttempt(string owner, Guid trip, string? proof, PlanningPhotoScope? scope)
    {
        if (proof is not { Length: > 0 and <= 4096 }) return null;
        try
        {
            var attempt = TripPhotoStore.FromJson<PhotoAttempt>(attempts.Unprotect(proof));
            return attempt.Owner == owner && attempt.Trip == trip && attempt.Scope == scope ? attempt : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException) { return null; }
    }

    /// <summary>Reads terminal evidence without projecting or reapplying its historical saved state.</summary>
    private async Task<PhotoOutcome?> ReadOutcomeAsync(PhotoAttempt attempt, CancellationToken ct)
    {
        var row = await store.ReceiptAsync(attempt.Owner, attempt.Operation, ct);
        if (row == null) return null;
        return row.Correlation == attempt.Digest ? TripPhotoStore.FromJson<PhotoOutcome>(row.Outcome) :
            Refused(attempt, "attempt-mismatch");
    }

    /// <summary>Only typed, bounded single-operation edits are admitted.</summary>
    private static PhotoEdit? ReadEdit(byte[] raw, PlanningPhotoScope? scope)
    {
        PhotoEdit edit;
        try { edit = TripPhotoStore.FromJson<PhotoEdit>(System.Text.Encoding.UTF8.GetString(raw)); }
        catch (JsonException) { return null; }
        if (edit.Operation == Guid.Empty || edit.Instance == Guid.Empty) return null;
        if (scope?.IsCover == true) return ReadCoverEdit(edit);
        return edit.Kind switch
        {
            "add" when edit.Selections is { Length: > 0 and <= MaximumPhotos } &&
                edit.Selections.All(item => item is { Length: > 0 and <= 4096 }) => edit,
            "order" when edit.Order is { Length: > 0 and <= MaximumPhotos } => edit,
            "remove" when edit.Attachment is { } id && id != Guid.Empty => edit,
            "share" when edit.Attachment is { } id && id != Guid.Empty && edit.Shared.HasValue => edit,
            _ => null
        };
    }

    /// <summary>Provider-dependent actions check selected bytes before any write. Deletion, order and unshare do not.</summary>
    private async Task<PhotoEditPlan> PlanAsync(PhotoRead read, PhotoEdit edit, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(24));
        try
        {
            return edit.Kind switch
            {
                "add" or "cover-photo" => await AddAsync(read, edit.Selections ?? [], deadline.Token),
                "cover-url" or "clear-cover" => new([], read.Gallery.Photos.Select(photo => photo.Id).ToArray(),
                    ChangesCover: true, CoverUrl: edit.Url?.Trim()),
                "order" => PhotoEditPlan.Order(read.Gallery.Photos, edit.Order ?? []),
                _ => await ChangeAsync(read, edit, deadline.Token)
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return PhotoEditPlan.Refused("photo-unavailable");
        }
    }

    /// <summary>Excludes repeated selections and replaces a changed representation only by explicit selection and a fresh ID.</summary>
    private async Task<PhotoEditPlan> AddAsync(PhotoRead read, string[] selections, CancellationToken ct)
    {
        var bindings = selections.Select(selection => picker.Resolve(selection, read, "selection")).ToArray();
        var invalid = SelectionFailures(bindings, binding => binding?.Digest == null ? "selection-invalid" : null);
        if (invalid.Length > 0) return PhotoEditPlan.Refused("selection-invalid", invalid);
        var selected = bindings.OfType<PickerBinding>().DistinctBy(binding => (binding.Id, binding.Digest)).ToArray();
        // A conflicting pair does not establish which representation should replace the other.
        if (selected.Select(binding => binding.Id).Distinct().Count() != selected.Length)
            return PhotoEditPlan.Refused("selection-invalid");
        var failures = await CheckSelectionsAsync(read, selected, ct);
        if (failures.Count > 0)
        {
            // Validate each representation once, but return the failure at every original request index.
            var affected = SelectionFailures(bindings, binding => binding == null ? null : failures.GetValueOrDefault(binding));
            return PhotoEditPlan.Refused(affected.Any(item => item.Reason == "selection-changed")
                ? "selection-changed" : "photo-unavailable", affected);
        }
        if (read.Scope?.IsCover != true) return PhotoEditPlan.Add(read.Gallery.Photos, selected, read.Profile.ConnectionId);
        return PhotoEditPlan.Add([], selected, read.Profile.ConnectionId) with { ChangesCover = true };
    }

    /// <summary>Maps known failures to original input order, including repeated tokens for the same representation.</summary>
    private static PhotoSelectionFailure[] SelectionFailures(PickerBinding?[] submitted, Func<PickerBinding?, string?> reason) =>
        submitted.Select((binding, index) => reason(binding) is { } code ? new PhotoSelectionFailure(index, code) : null)
            .OfType<PhotoSelectionFailure>().ToArray();

    /// <summary>Checks each distinct representation without retaining the provider preview or metadata in the refusal.</summary>
    private async Task<Dictionary<PickerBinding, string>> CheckSelectionsAsync(PhotoRead read, PickerBinding[] selected, CancellationToken ct)
    {
        var access = profiles.Access(read.Trip.Owner, read.Profile, read.Policy);
        var failures = new string?[selected.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, selected.Length), new ParallelOptions
        {
            MaxDegreeOfParallelism = 4, CancellationToken = ct
        }, async (index, token) =>
        {
            var binding = selected[index];
            var result = await admission.CheckAsync(access, binding.Id, binding.Digest, read.Profile.Rules, false, token);
            failures[index] = result.State switch
            {
                PhotoAdmission.Changed => "selection-changed",
                PhotoAdmission.Unavailable => "photo-unavailable",
                _ => null
            };
        });
        var resultByBinding = new Dictionary<PickerBinding, string>();
        for (var index = 0; index < selected.Length; index++)
            if (failures[index] is { } reason) resultByBinding.Add(selected[index], reason);
        return resultByBinding;
    }

    /// <summary>Remove and unshare remain possible when no provider bytes can be retrieved.</summary>
    private async Task<PhotoEditPlan> ChangeAsync(PhotoRead read, PhotoEdit edit, CancellationToken ct)
    {
        var row = read.Gallery.Photos.SingleOrDefault(photo => photo.Id == edit.Attachment);
        if (row == null) return PhotoEditPlan.Refused("attachment-missing");
        if (edit.Kind == "remove") return new(read.Gallery.Photos.Where(photo => photo.Id != row.Id).ToArray(), [row.Id]);
        var share = edit.Shared == true;
        if (share)
        {
            var access = row.ConnectionId == read.Profile.ConnectionId
                ? profiles.Access(read.Trip.Owner, read.Profile, read.Policy) : null;
            var result = await admission.CheckAsync(access, row.AssetId, row.Digest, read.Profile.Rules, false, ct);
            if (result.Preview == null) return PhotoEditPlan.Refused(result.State);
        }
        return new(read.Gallery.Photos.Select(photo => photo.Id == row.Id ? photo with { Shared = share } : photo).ToArray(),
            row.Shared == share ? [] : [row.Id], ProviderDependent: share);
    }

    /// <summary>Serializes duplicate outcomes with writes. The current gallery is never reconstructed from a receipt.</summary>
    private async Task<PhotoOutcome?> CommitAsync(PhotoAttempt attempt, PhotoRead? read, PhotoEditPlan plan, CancellationToken ct)
    {
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(attempt.Owner, ct)) return null;
        var prior = await ReadOutcomeAsync(attempt, ct);
        if (prior != null) return prior;
        var now = await store.ClockAsync(ct);
        if (now >= attempt.ExecuteUntil) return await SealExpiredAsync(attempt, now, tx, ct);

        var current = read != null && await SameWriteStateAsync(read, plan.ProviderDependent, ct);
        using var lease = await outbound.EnterAsync(ct);
        var fresh = current && (!plan.ProviderDependent || lease.Policy.Revision == read?.Policy.Revision);
        var result = !fresh || read == null ? Refused(attempt, "gallery-changed") :
            await SaveAsync(attempt, read, plan, ct);
        await store.RecordAsync(attempt, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>After retention, never call an unobserved historical result a refusal. Before then, expiry is terminal.</summary>
    private async Task<PhotoOutcome> SealExpiredAsync(PhotoAttempt attempt, DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken ct)
    {
        if (now >= attempt.RetainUntil) return new(attempt.Operation, "unknown", "receipt-retired", null, []);
        var expired = Refused(attempt, "attempt-expired");
        await store.RecordAsync(attempt, expired, ct);
        await tx.CommitAsync(ct);
        return expired;
    }

    /// <summary>Only provider-dependent edits require the same provider revision; unrelated root presentation is immaterial.</summary>
    private async Task<bool> SameWriteStateAsync(PhotoRead read, bool providerDependent, CancellationToken ct)
    {
        var current = await authority.SameTargetUnderFenceAsync(read, includePin: false, ct);
        return current != null &&
            (!providerDependent || (await store.ProfileAsync(current.Owner, ct)).Revision == read.Profile.Revision);
    }

    /// <summary>Saves only a changed valid order. A refused attempt records no gallery mutation.</summary>
    private async Task<PhotoOutcome> SaveAsync(PhotoAttempt attempt, PhotoRead read, PhotoEditPlan plan, CancellationToken ct)
    {
        if (plan.Photos == null) return Refused(attempt, plan.Reason ?? "edit-refused", plan.SelectionFailures);
        var changed = plan.ChangesCover || plan.Changed.Length != 0;
        var revision = changed ? Guid.NewGuid() : read.Gallery.Revision;
        if (changed) await SaveUseAsync(read, new(revision, plan.Photos), plan, ct);
        return new(attempt.Operation, "applied", "saved", revision, plan.Changed);
    }

    /// <summary>Commits the use and authored source together, or neither.</summary>
    private async Task SaveUseAsync(PhotoRead read, PhotoGallery gallery, PhotoEditPlan plan, CancellationToken ct)
    {
        if (read.Scope is not { } scope)
        {
            await store.SaveGalleryAsync(read.TripId, read.Trip, gallery, ct);
            return;
        }
        await store.SavePlanningGalleryAsync(scope, read.Instance, gallery, ct);
        if (plan.ChangesCover) await store.SaveAuthoredCoverAsync(scope, plan.CoverUrl, ct);
    }

    /// <summary>Requires a single picked image or the same HTTP(S) URL shape used by ordinary cover edits.</summary>
    private static PhotoEdit? ReadCoverEdit(PhotoEdit edit) => edit.Kind switch
    {
        "cover-photo" when edit.Selections is [ { Length: > 0 and <= 4096 } ] => edit,
        "cover-url" when Uri.TryCreate(edit.Url?.Trim(), UriKind.Absolute, out var url) &&
            (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && !ImageProxyHelper.IsLiveTripPhoto(url) => edit,
        "clear-cover" when edit.Url == null => edit,
        "share" when edit.Attachment is { } id && id != Guid.Empty && edit.Shared.HasValue => edit,
        _ => null
    };

    /// <summary>Stable bounded refusal, not a provider error message or saved gallery snapshot.</summary>
    private static PhotoOutcome Refused(PhotoAttempt attempt, string reason, PhotoSelectionFailure[]? selectionFailures = null) =>
        new(attempt.Operation, "refused", reason, null, [], selectionFailures);
}
