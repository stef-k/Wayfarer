using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Dedicated live response for the full public Web Timeline. No metadata or withheld counts are returned.</summary>
internal sealed class TimelinePhotoVisitor(ApplicationDbContext db, TimelinePhotoStore store, TripPhotoStore photos,
    TimelinePhotoAuthorityReader authority, PhotoOutboundPolicy outbound, PhotoAdmission admission, TimeProvider clock)
{
    internal static string Url(int location, Guid id) => $"/timeline-photos/visitor/{location}/image/{id:D}";

    /// <summary>Checks each independently shared use against the same decision used for exact delivery.</summary>
    internal async Task<string[]> ListAsync(int location, CancellationToken ct)
    {
        var owner = await store.PublicOwnerAsync(location, ct);
        if (owner == null || !await EligibleAsync(owner, location, null, ct)) return [];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var initial = await authority.ReadAsync(owner, budget.Token);
            var uses = await store.AtAsync(owner, location, true, budget.Token);
            async Task<bool> Provider(TimelinePhotoPlacement use, CancellationToken token) =>
                use.Facts is { } facts && (await ProviderAsync(initial, use, facts, token)).Preview != null;
            async Task<bool> Check(TimelinePhotoPlacement use, CancellationToken token) =>
                use.Facts is { } facts && await EligibleAsync(owner, location, facts, token) && await Provider(use, token);
            var admitted = await PhotoListingChecks.ConfirmAsync(uses, 1, Check, admission, initial.Access,
                initial.Profile.Rules, use => new(use.Asset, use.Digest, use.Facts), budget.Token);
            return admitted.Length == 0 ? [] : await FinalizeListingAsync(initial, location, admitted, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return []; }
    }

    /// <summary>Revalidates the whole admitted set after the last provider wait, including its original profile.</summary>
    private async Task<string[]> FinalizeListingAsync(TimelinePhotoAuthority initial, int location,
        TimelinePhotoPlacement[] admitted, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await PinAuthorityAsync(initial, location, ct)) return [];
        using var lease = await outbound.EnterAsync(ct);
        if (lease.Policy.Revision != initial.Policy.Revision) return [];
        var current = (await store.AtAsync(initial.Owner, location, true, ct)).ToHashSet();
        var result = new List<string>();
        foreach (var use in admitted)
            if (current.Contains(use) && use.PublicId is { } id && use.Facts is { } facts &&
                await EligibleAsync(initial.Owner, location, facts, ct)) result.Add(Url(location, id));
        return result.ToArray();
    }

    /// <summary>Warm, conditional and owner-cookie requests all take the visitor path.</summary>
    internal async Task<byte[]?> ImageAsync(int location, Guid id, CancellationToken ct)
    {
        var owner = await store.PublicOwnerAsync(location, ct);
        if (owner == null) return null;
        var use = (await store.AtAsync(owner, location, true, ct)).SingleOrDefault(item => item.PublicId == id);
        return use == null ? null : (await StatusAsync(owner, location, use, ct)).Preview?.Bytes;
    }

    /// <summary>Owner visibility status and image delivery have a fixed budget and never upgrade the visitor permissions.</summary>
    internal async Task<PhotoAssessment> StatusAsync(string owner, int location, TimelinePhotoPlacement use, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try { return await CheckAsync(owner, location, use, budget.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(PhotoAdmission.Unavailable); }
    }

    /// <summary>Filters local eligibility before provider I/O; after waits pins the Location and owner authority again.</summary>
    private async Task<PhotoAssessment> CheckAsync(string owner, int location, TimelinePhotoPlacement use, CancellationToken ct)
    {
        if (use.PublicId == null) return new("owner-only");
        if (use.Facts is not { } facts || !await EligibleAsync(owner, location, facts, ct)) return new("timeline-withheld");
        var initial = await authority.ReadAsync(owner, ct);
        var checkedPhoto = await ProviderAsync(initial, use, facts, ct);
        if (checkedPhoto.Preview == null) return checkedPhoto;
        return await CurrentAsync(initial, location, use, facts, ct) ? checkedPhoto : new("timeline-withheld");
    }

    /// <summary>Reuses Slice 1 admission and checks both live metadata observations against the approved facts.</summary>
    private Task<PhotoAssessment> ProviderAsync(TimelinePhotoAuthority initial, TimelinePhotoPlacement use,
        TimelinePhotoFacts facts, CancellationToken ct) =>
        admission.CheckAsync(initial.Profile.ConnectionId == use.Connection ? initial.Access : null,
            use.Asset, use.Digest, initial.Profile.Rules, true, ct, facts);

    /// <summary>The post-I/O use, provider and Timeline checks also govern exact URL delivery.</summary>
    private async Task<bool> CurrentAsync(TimelinePhotoAuthority initial, int location, TimelinePhotoPlacement use,
        TimelinePhotoFacts facts, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await PinAuthorityAsync(initial, location, ct) ||
            await store.PlacementAsync(initial.Owner, use.Connection, use.Asset, ct) != use) return false;
        using var lease = await outbound.EnterAsync(ct);
        return lease.Policy.Revision == initial.Policy.Revision && await EligibleAsync(initial.Owner, location, facts, ct);
    }

    /// <summary>Acquires the existing owner fence before the Location and checks the original grant revision.</summary>
    private async Task<bool> PinAuthorityAsync(TimelinePhotoAuthority initial, int location, CancellationToken ct) =>
        await photos.FenceAsync(initial.Owner, ct) && await store.StopAsync(initial.Owner, location, true, ct) != null &&
            (await photos.ProfileAsync(initial.Owner, ct)).Revision == initial.Profile.Revision;

    /// <summary>Both points must pass the existing public projection with the same current UTC cutoff.</summary>
    private async Task<bool> EligibleAsync(string owner, int location, TimelinePhotoFacts? facts, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == owner && row.IsActive, ct);
        if (user == null) return false;
        var projection = new PublicTimelineLocationProjection(user, clock.GetUtcNow().UtcDateTime);
        if (!projection.IsAvailable || !await projection.Query(db).AsNoTracking().AnyAsync(row => row.Id == location, ct)) return false;
        return facts == null || await projection.AllowsPointAsync(db, facts.Instant, facts.Latitude, facts.Longitude, ct);
    }
}
