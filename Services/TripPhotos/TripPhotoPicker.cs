using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Only server-protected picker handles can name assets or albums. Digests originate from bytes served to the picker.</summary>
public sealed partial class TripPhotoPicker
{
    private readonly PhotoReadAuthority authority;
    private readonly PhotoProfileService profiles;
    private readonly ImmichMediaProvider provider;
    private readonly PhotoAdmission admission;
    private readonly IDataProtector tokens;
    private readonly IDataProtector nearbyTokens;
    private readonly IDbContextFactory<ApplicationDbContext> factory;

    internal TripPhotoPicker(PhotoReadAuthority authority, PhotoProfileService profiles, ImmichMediaProvider provider,
        PhotoAdmission admission, IDataProtectionProvider protection, IDbContextFactory<ApplicationDbContext> factory)
    {
        this.authority = authority;
        this.profiles = profiles;
        this.provider = provider;
        this.admission = admission;
        tokens = protection.CreateProtector("Wayfarer.TripPhotos.Picker.1");
        nearbyTokens = protection.CreateProtector("Wayfarer.TripPhotos.Nearby.1");
        this.factory = factory;
    }

    /// <summary>Returns the next owned catalog page without exposing provider IDs, server URLs, or storage paths.</summary>
    internal async Task<PickerPage?> BrowseAsync(Guid trip, string owner, int page, bool albums, string? album,
        CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        if (page is < 1 or > 10000) return null;
        var read = await authority.ReadAsync(trip, null, owner, ct, scope);
        var access = read == null ? null : profiles.Access(owner, read.Profile, read.Policy);
        if (read == null || access == null) return null;
        var albumBinding = album == null ? null : Resolve(album, read, "album");
        if (album != null && albumBinding == null) return null;
        try
        {
            var result = albums ? await AlbumsAsync(read, access, page, ct) :
                await AssetsAsync(read, access, albumBinding?.Id, page, ct);
            return await authority.IsCurrentAsync(read, ct) ? result : null;
        }
        catch (PhotoProviderUnavailable) { return null; }
    }

    /// <summary>Serves normalized preview bytes and a token tied to that exact source digest in the same response.</summary>
    internal async Task<PickerPreview?> PreviewAsync(Guid trip, string owner, string handle, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var read = await authority.ReadAsync(trip, null, owner, ct, scope);
        var reference = read == null ? null : Resolve(handle, read, "asset");
        if (read == null || reference == null) return null;
        var result = await admission.CheckAsync(profiles.Access(owner, read.Profile, read.Policy), reference.Id,
            null, read.Profile.Rules, false, ct);
        if (result.Preview == null || !await authority.IsCurrentAsync(read, ct)) return null;
        return new(result.Preview.Bytes, Protect(reference with { Kind = "selection", Digest = result.Preview.Digest }), read.Instance);
    }

    /// <summary>Privately evaluates proposed rules without saving a policy or changing choices.</summary>
    internal async Task<PhotoRulePreview?> RulePreviewAsync(Guid trip, string owner, PhotoFolderRules rules, CancellationToken ct)
    {
        if (!rules.IsValid()) return null;
        var read = await authority.ReadAsync(trip, null, owner, ct);
        var access = read == null ? null : profiles.Access(owner, read.Profile, read.Policy);
        if (read == null || access == null) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var sample = read.Gallery.Photos.Length == 0;
            var ids = sample ? (await provider.PhotosAsync(access, null, 1, deadline.Token)).Items.Select(item => item.Id).ToArray() :
                read.Gallery.Photos.Select(item => item.ConnectionId == read.Profile.ConnectionId ? item.AssetId : Guid.Empty).ToArray();
            var preview = await RuleMatchesAsync(access, ids, rules, sample, deadline.Token);
            return await authority.IsCurrentAsync(read, ct) ? preview : null;
        }
        catch (PhotoProviderUnavailable) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Inspects current metadata for existing attachments or the first owned catalog page.</summary>
    private async Task<PhotoRulePreview> RuleMatchesAsync(ImmichAccess access, Guid[] ids, PhotoFolderRules rules,
        bool sample, CancellationToken ct)
    {
        var checkedAssets = new ImmichAsset?[ids.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Length), new ParallelOptions
        {
            MaxDegreeOfParallelism = 4, CancellationToken = ct
        }, async (index, token) =>
        {
            if (ids[index] == Guid.Empty) return;
            try { checkedAssets[index] = await provider.AssetAsync(access, ids[index], token); }
            catch (PhotoProviderUnavailable) { }
        });
        var matches = Enumerable.Range(0, ids.Length).Where(index => rules.Allows(checkedAssets[index]?.Path)).ToArray();
        return new(sample, checkedAssets.Count(asset => asset != null), sample ? [] : matches.Select(index => index + 1).ToArray(),
            sample ? matches.Select(index => checkedAssets[index]?.Name ?? "Photo").ToArray() : []);
    }

    /// <summary>Validates owner, Trip lifetime, active connection and capability kind, with no browser ID fallback.</summary>
    internal PickerBinding? Resolve(string handle, PhotoRead read, string kind)
    {
        if (handle is not { Length: > 0 and <= 4096 }) return null;
        try
        {
            var binding = TripPhotoStore.FromJson<PickerBinding>(tokens.Unprotect(handle));
            return binding.Owner == read.Trip.Owner && binding.Trip == read.TripId &&
                binding.Instance == read.Instance && binding.Scope == read.Scope && binding.Connection == read.Profile.ConnectionId &&
                binding.Kind == kind ? binding : null;
        }
        catch (Exception exception) when (exception is CryptographicException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Returns an opaque browser binding with stable, non-provider identity for UI deduplication.</summary>
    private PickerItem Item(PhotoRead read, Guid id, string name, string kind) => new(
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{read.Profile.ConnectionId:D}/{id:D}"))),
        name, Protect(new(read.Trip.Owner, read.TripId, read.Instance, read.Profile.ConnectionId, id, kind, null, read.Scope)));

    /// <summary>Wraps the server-only provider reference.</summary>
    private string Protect(PickerBinding binding) => tokens.Protect(TripPhotoStore.Json(binding));

    /// <summary>Maps one owned album page to protected handles.</summary>
    private async Task<PickerPage> AlbumsAsync(PhotoRead read, ImmichAccess access, int page, CancellationToken ct)
    {
        var response = await provider.AlbumsAsync(access, page, ct);
        return new(response.Items.Select(item => Item(read, item.Id, item.Name, "album")).ToArray(), response.More);
    }

    /// <summary>Maps one owned asset page to protected handles.</summary>
    private async Task<PickerPage> AssetsAsync(PhotoRead read, ImmichAccess access, Guid? album, int page, CancellationToken ct)
    {
        var response = await provider.PhotosAsync(access, album, page, ct);
        return new(response.Items.Select(item => Item(read, item.Id, item.Name, "asset")).ToArray(), response.More);
    }
}

/// <summary>An authenticated reference bound to one owner, Trip instance, profile connection and optional preview digest.</summary>
internal sealed record PickerBinding(string Owner, Guid Trip, Guid Instance, Guid Connection, Guid Id, string Kind, string? Digest, PlanningPhotoScope? Scope = null);

/// <summary>Safe owner picker metadata, not a provider ID or remote URL.</summary>
internal sealed record PickerItem(string Key, string Name, string Handle);

/// <summary>Bounded page in the private picker.</summary>
internal sealed record PickerPage(PickerItem[] Items, bool More);

/// <summary>The approved view and its selection and exact lifetime.</summary>
internal sealed record PickerPreview(byte[] Bytes, string Selection, Guid Instance);


/// <summary>Private rule evaluation, using either attachment positions or names from the first catalog page.</summary>
internal sealed record PhotoRulePreview(bool CatalogSample, int CheckedCount, int[] Positions, string[] SampleNames);
