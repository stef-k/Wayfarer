using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Connection and policy cutovers for one account. Candidate failure never writes the current profile.</summary>
public sealed class PhotoProfileService
{
    private readonly TripPhotoStore store;
    private readonly PhotoOutboundPolicy outbound;
    private readonly ImmichMediaProvider provider;
    private readonly IDataProtectionProvider protection;

    /// <summary>Shares the owner fence and the application key ring with the gallery read authority.</summary>
    internal PhotoProfileService(TripPhotoStore store, PhotoOutboundPolicy outbound, ImmichMediaProvider provider,
        IDataProtectionProvider protection)
    {
        this.store = store;
        this.outbound = outbound;
        this.provider = provider;
        this.protection = protection;
    }
    /// <summary>Per-owner purpose prevents moving encrypted keys between profiles belonging to different users.</summary>
    private IDataProtector Keys(string owner) => protection.CreateProtector("Wayfarer.TripPhotos.Credential.1", owner);

    /// <summary>Opens the saved credential only when installation authority admits its endpoint.</summary>
    internal ImmichAccess? Access(string owner, PhotoProfile profile, PhotoOutboundPolicy.Snapshot policy)
    {
        if (profile.ProtectedKey == null || PhotoEndpoint.Parse(profile.Endpoint) is not { } endpoint ||
            !policy.AllowsOrigin(endpoint)) return null;
        try { return new(owner, profile.Revision, endpoint, profile.AccountId, Keys(owner).Unprotect(profile.ProtectedKey), policy); }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Validates candidate identity and scopes outside locks, then installs only against the authorized revision.</summary>
    internal async Task<bool> ConnectAsync(string owner, string? input, string? key, CancellationToken ct)
    {
        var endpoint = PhotoEndpoint.Parse(input);
        if (endpoint == null || key is not { Length: > 0 and <= 512 } ||
            key.Any(character => character is <= ' ' or > '~')) return false;
        var policy = await outbound.ReadAsync(ct);
        if (!policy.AllowsOrigin(endpoint)) return false;
        var prior = await store.ProfileAsync(owner, ct);
        Guid account;
        try { account = await provider.VerifyAsync(new(owner, prior.Revision, endpoint, Guid.Empty, key, policy), ct); }
        catch (PhotoProviderUnavailable) { return false; }
        var same = prior.Endpoint == endpoint.AbsoluteUri && prior.AccountId == account;
        var candidate = new PhotoProfile(Guid.NewGuid(), same ? prior.ConnectionId : Guid.NewGuid(), endpoint.AbsoluteUri,
            account, Keys(owner).Protect(key), same ? prior.RulesJson : TripPhotoStore.Json(PhotoFolderRules.Empty));
        return await ReplaceAsync(owner, prior.Revision, policy.Revision, candidate, ct);
    }

    /// <summary>Disconnect needs current owner authority but no provider read, even during an outage.</summary>
    internal async Task DisconnectAsync(string owner, CancellationToken ct)
    {
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(owner, ct)) return;
        await store.SaveProfileAsync(owner, PhotoProfile.Empty with
        {
            Revision = Guid.NewGuid(),
            RulesJson = TripPhotoStore.Json(PhotoFolderRules.Empty)
        }, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Changes rules atomically and never writes an attachment share choice.</summary>
    internal async Task<bool> RulesAsync(string owner, Guid expected, PhotoFolderRules rules, CancellationToken ct)
    {
        if (!rules.IsValid()) return false;
        var policy = await outbound.ReadAsync(ct);
        var prior = await store.ProfileAsync(owner, ct);
        if (prior.Revision != expected || prior.Endpoint == null || !policy.Options.Enabled) return false;
        return await ReplaceAsync(owner, expected, policy.Revision,
            prior with { Revision = Guid.NewGuid(), RulesJson = TripPhotoStore.Json(rules) }, ct);
    }

    /// <summary>The post-I/O fence rejects old in-flight checks even if the configuration later allows the endpoint again.</summary>
    private async Task<bool> ReplaceAsync(string owner, Guid expected, long policy, PhotoProfile replacement, CancellationToken ct)
    {
        await using var tx = await store.BeginAsync(ct);
        if (!await store.FenceAsync(owner, ct) || (await store.ProfileAsync(owner, ct)).Revision != expected) return false;
        using var lease = await outbound.EnterAsync(ct);
        if (lease.Policy.Revision != policy) return false;
        await store.SaveProfileAsync(owner, replacement, ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
