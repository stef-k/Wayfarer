using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.TripPhotos;

/// <summary>One live provider decision, reused across listing, delivery and write validation.</summary>
internal sealed record PhotoAssessment(string State, ImmichPreview? Preview = null, TimelinePhotoFacts? Facts = null, string? Label = null);

/// <summary>Checks the provider's current owner, lifecycle, preview and publication-rule evidence.</summary>
internal sealed class PhotoAdmission(ImmichMediaProvider provider)
{
    internal const string Available = "available";
    internal const string Ineligible = "folder-ineligible";
    internal const string Unavailable = "media-unavailable";
    internal const string Changed = "preview-changed";

    /// <summary>Verifies and normalizes one fixed representation. An expected digest is never updated here.</summary>
    internal async Task<PhotoAssessment> CheckAsync(ImmichAccess? access, Guid assetId, string? expected,
        PhotoFolderRules rules, bool publicOnly, CancellationToken ct, TimelinePhotoFacts? requiredFacts = null)
    {
        if (access == null) return new(Unavailable);
        try
        {
            var asset = await provider.AssetAsync(access, assetId, ct);
            if (requiredFacts != null && asset.Facts != requiredFacts) return new(Changed);
            if (publicOnly && !rules.Allows(asset.Path)) return new(Ineligible);
            var (digest, raw) = await provider.RepresentationAsync(access, assetId, ct);
            if (expected != null && digest != expected) return new(Changed);
            var preview = await provider.NormalizeAsync(digest, raw, ct);
            // Metadata can change while the provider sends preview bytes or the helper normalizes them.
            var latest = await provider.AssetAsync(access, assetId, ct);
            if (requiredFacts != null && latest.Facts != requiredFacts) return new(Changed);
            var state = rules.Allows(latest.Path) ? Available : Ineligible;
            return new(state, publicOnly && state != Available ? null : preview, latest.Facts, latest.Name);
        }
        catch (PhotoProviderUnavailable) { return new(Unavailable); }
    }

    /// <summary>Separate completion evidence from rendering so confirmation never invokes either operation.</summary>
    internal Func<ReadOnlyMemory<byte>, int, CancellationToken, Task<Util.ImageTransformResult>> ValidateChange { get; init; }
        = Util.ImageProxyHelper.Supervisor.ValidateCompleteAsync;

    /// <summary>Only positive completion evidence and a second ownership check can retire a saved detail.</summary>
    internal async Task<PhotoAssessment> MobileAsync(ImmichAccess access, PhotoAttachment use,
        string variant, bool confirm, CancellationToken ct)
    {
        try
        {
            await provider.AssetAsync(access, use.AssetId, ct, mobile: true);
            var (digest, raw) = await provider.RepresentationAsync(access, use.AssetId, ct, mobile: true);
            var changed = digest != use.Digest;
            ImmichPreview? preview = null;
            if (changed)
            {
                var validation = await ValidateChange(raw,
                    ImmichMediaProvider.MaximumPreviewBytes, ct);
                if (validation.Status != Util.ImageTransformStatus.Success) return new(Unavailable);
            }
            else if (!confirm)
                preview = await provider.NormalizeAsync(digest, raw, ct, variant);
            await provider.AssetAsync(access, use.AssetId, ct, mobile: true);
            return new(changed ? Changed : Available, preview);
        }
        catch (PhotoProviderUnavailable) { return new(Unavailable); }
    }

    /// <summary>Revalidates the bytes that were already normalized for the same approved digest.</summary>
    internal async Task<bool> SamePreviewAsync(ImmichAccess access, ListingEvidence seen, CancellationToken ct)
    {
        try { return (await provider.RepresentationAsync(access, seen.Asset, ct)).Digest == seen.Digest; }
        catch (PhotoProviderUnavailable) { return false; }
    }

    /// <summary>Re-reads owned, live metadata alongside the final per-image digest check.</summary>
    internal async Task<bool> PublicMetadataAsync(ImmichAccess access, PhotoFolderRules rules,
        ListingEvidence seen, CancellationToken ct)
    {
        try
        {
            var asset = await provider.AssetAsync(access, seen.Asset, ct);
            return rules.Allows(asset.Path) && (seen.Facts == null || seen.Facts == asset.Facts);
        }
        catch (PhotoProviderUnavailable) { return false; }
    }

    /// <summary>Uses the same visitor visibility decision for owner status, listing admission and image delivery.</summary>
    internal static string VisitorState(bool tripPublic, bool shared, PhotoAssessment checkedPhoto) => !tripPublic
        ? "trip-private" : !shared ? "owner-only" : checkedPhoto.State == Available ? "visible" : checkedPhoto.State;
}
