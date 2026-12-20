using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Both generations come from one authorized parent read, even for an empty collection.</summary>
internal sealed record MobilePlacementTarget<T>(string Kind, T Id, Guid Instance, Guid Version);

/// <summary>Online-only pages and double-checked previews for revisioned owner placements.</summary>
internal abstract class MobilePlacementPhotos<T>(ApplicationDbContext db, TripPhotoStore photos,
    PhotoOutboundPolicy outbound, PhotoAdmission admission, IDataProtectionProvider protection,
    TimeProvider clock, string pagePurpose, string previewPurpose)
{
    /// <summary>Use the domain writer's parent lock after taking the owner fence.</summary>
    protected abstract Task<MobilePlacementTarget<T>?> ParentAsync(string owner, T id, bool locked, CancellationToken ct);

    /// <summary>Read only the next 30 uses and one lookahead.</summary>
    protected abstract Task<List<PhotoAttachment>> PageAsync(string owner, T id, Guid after, CancellationToken ct);

    /// <summary>Resolve the domain's current local provider configuration.</summary>
    protected abstract Task<TimelinePhotoAuthority> AuthorityAsync(string owner, CancellationToken ct);

    /// <summary>Check the current destination and approval of the exact connected asset.</summary>
    protected abstract Task<bool> AttachedAsync(Proof proof, CancellationToken ct);

    private sealed record Cursor(string Subject, MobilePlacementTarget<T> Target, Guid Last, DateTimeOffset Expires);
    protected sealed record Proof(string Subject, MobilePlacementTarget<T> Target, Guid Revision, Guid Asset,
        string Digest, Guid Connection, Guid Profile, Guid Policy, DateTimeOffset Expires);

    // Each adapter supplies fixed literals so the purpose inventory covers both operations.
    private readonly MobilePhotoTokens<Cursor> pages = new(protection, pagePurpose);
    private readonly MobilePhotoTokens<Proof> previews = new(protection, previewPurpose);

    /// <summary>Each page observes the selected parent, local connection and saved uses in one snapshot.</summary>
    internal async Task<IActionResult> ListAsync(string subject, MobilePlacementTarget<T> target, string? cursor, CancellationToken ct)
    {
        if (!await HasUserRoleAsync(db, subject, ct)) return Error(403, "forbidden");
        var page = cursor == null ? null : pages.Open(cursor);
        if (cursor != null && (page == null || page.Subject != subject || !Equals(page.Target.Id, target.Id)))
            return Error(404, "target_unavailable");

        await using var tx = await photos.SnapshotAsync(ct);
        var parent = await ParentAsync(subject, target.Id, false, ct);
        if (parent == null) return Error(404, "target_unavailable");
        if (target != parent || page != null && (page.Target != target || clock.GetUtcNow() >= page.Expires))
            return Error(409, "refresh_required");
        var initial = await AuthorityAsync(subject, ct);
        var uses = await PageAsync(subject, target.Id, page?.Last ?? Guid.Empty, ct);
        await tx.CommitAsync(ct);
        var expires = clock.GetUtcNow().AddMinutes(5);
        var items = uses.Take(30).Select(use =>
        {
            var available = initial.Access != null && initial.Profile.ConnectionId == use.ConnectionId;
            var reference = available ? previews.Write(new(subject, target, use.Id, use.AssetId, use.Digest,
                use.ConnectionId, initial.Profile.Revision, initial.Policy.Generation, expires)) : null;
            return new { useId = use.Id, state = available ? "candidate" : "unavailable", reference };
        }).ToArray();
        var next = uses.Count > 30 ? pages.Write(new(subject, target, uses[29].Id, expires)) : null;
        return new MobileUserPage(Page(subject, target, items, next), page?.Expires, clock);
    }

    /// <summary>Resolve the exact saved asset without granting any rights from a manual or suggested catalog entry.</summary>
    internal async Task<IActionResult?> PreviewAsync(string subject, string reference, string size, bool check, CancellationToken ct)
    {
        var proof = previews.Open(reference);
        if (proof == null) return null; // Another domain may own this protected reference.
        if (proof.Subject != subject) return Error(404, "target_unavailable");
        if (check) return Error(400, "invalid_request");
        if (!await HasUserRoleAsync(db, subject, ct)) return Error(403, "forbidden");
        ImmichAccess access;
        await using (var tx = await photos.SnapshotAsync(ct))
        {
            var parent = await ParentAsync(subject, proof.Target.Id, false, ct);
            if (parent == null) return Error(404, "target_unavailable");
            var initial = await AuthorityAsync(subject, ct);
            if (initial.Access == null || !await MatchesAsync(proof, parent, initial, ct))
                return Error(409, "refresh_required");
            access = initial.Access;
            await tx.CommitAsync(ct);
        }
        var use = new PhotoAttachment(proof.Revision, proof.Connection, proof.Asset, proof.Digest, false);
        var assessment = await admission.MobileAsync(access, use, size, false, ct);
        return new MobilePreview(assessment, proof.Expires, size, current => FinalAsync(proof, current, ct), clock, ct);
    }

    /// <summary>Check the placement by its storage key and compare every revision on both sides of provider work.</summary>
    private async Task<bool> MatchesAsync(Proof proof, MobilePlacementTarget<T> parent, TimelinePhotoAuthority state, CancellationToken ct)
    {
        return proof.Target == parent && await AttachedAsync(proof, ct) &&
            state.Profile.ConnectionId == proof.Connection &&
            state.Profile.Revision == proof.Profile && state.Policy.Generation == proof.Policy && clock.GetUtcNow() < proof.Expires;
    }

    /// <summary>Pin owner, parent and policy through the final observations, including for a validated mismatch.</summary>
    private async Task<JsonResult?> FinalAsync(Proof proof, Func<Task<bool>> current, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(proof.Subject, ct)) return Error(401, "unauthorized");
        var parent = await ParentAsync(proof.Subject, proof.Target.Id, true, ct);
        var state = await AuthorityAsync(proof.Subject, ct);
        var matches = parent != null && state.Access != null && await MatchesAsync(proof, parent, state, ct);
        using var lease = await outbound.EnterAsync(ct);
        if (!await current()) return Error(401, "unauthorized");
        if (!await HasUserRoleAsync(db, proof.Subject, ct)) return Error(403, "forbidden");
        if (parent == null) return Error(404, "target_unavailable");
        if (!matches || lease.Policy.Generation != proof.Policy) return Error(409, "refresh_required");
        await tx.CommitAsync(ct);
        return null;
    }
}
