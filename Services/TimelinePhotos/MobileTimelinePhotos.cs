using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Both generations come from the selected owner detail, even for an empty stop.</summary>
internal sealed record MobileLocationTarget(string Kind, int Id, Guid Instance, Guid Version)
{
    internal bool Matches(TimelinePhotoStop stop) => Instance == stop.Lifetime && Version == stop.Version;
}

/// <summary>Online owner placements use the Timeline writer fence and the shared mobile provider admission.</summary>
internal sealed class MobileTimelinePhotos(ApplicationDbContext db, TimelinePhotoStore store, TripPhotoStore photos,
    TimelinePhotoAuthorityReader authority, PhotoOutboundPolicy outbound, PhotoAdmission admission,
    IDataProtectionProvider protection, TimeProvider clock)
{
    private sealed record Cursor(string Subject, MobileLocationTarget Target, Guid Last, DateTimeOffset Expires);
    private sealed record Proof(string Subject, MobileLocationTarget Target, Guid Revision, Guid Asset,
        string Digest, Guid Connection, Guid Profile, Guid Policy, DateTimeOffset Expires);

    private readonly MobilePhotoTokens<Cursor> pages = new(protection, "Wayfarer.Mobile.OwnerPhotos.Location.Page.v1");
    private readonly MobilePhotoTokens<Proof> previews = new(protection, "Wayfarer.Mobile.OwnerPhotos.Location.Preview.v1");

    /// <summary>Each page observes the selected parent, local connection and saved uses in one snapshot.</summary>
    internal async Task<IActionResult> ListAsync(string subject, MobileLocationTarget target, string? cursor, CancellationToken ct)
    {
        if (!await HasUserRoleAsync(db, subject, ct)) return Error(403, "forbidden");
        var page = cursor == null ? null : pages.Open(cursor);
        if (cursor != null && (page == null || page.Subject != subject || page.Target.Id != target.Id))
            return Error(404, "target_unavailable");

        await using var tx = await photos.SnapshotAsync(ct);
        var stop = await store.StopAsync(subject, target.Id, false, ct);
        if (stop == null) return Error(404, "target_unavailable");
        if (!target.Matches(stop) || page != null && page.Target != target) return Error(409, "refresh_required");
        var initial = await authority.ReadAsync(subject, ct);
        var uses = await store.PageAsync(subject, target.Id, page?.Last ?? Guid.Empty, ct);
        await tx.CommitAsync(ct);
        if (!await HasUserRoleAsync(db, subject, ct)) return Error(403, "forbidden");
        var now = clock.GetUtcNow();
        if (page != null && now >= page.Expires) return Error(409, "refresh_required");
        var expires = now.AddMinutes(5);
        var items = uses.Take(30).Select(use =>
        {
            var available = initial.Access != null && initial.Profile.ConnectionId == use.ConnectionId;
            var reference = available ? previews.Write(new(subject, target, use.Id, use.AssetId, use.Digest,
                use.ConnectionId, initial.Profile.Revision, initial.Policy.Generation, expires)) : null;
            return new { useId = use.Id, state = available ? "candidate" : "unavailable", reference };
        }).ToArray();
        var next = uses.Count > 30 ? pages.Write(new(subject, target, uses[29].Id, expires)) : null;
        return Page(subject, target, items, next);
    }

    /// <summary>Resolve the exact saved asset without granting any rights from a manual or suggested catalog entry.</summary>
    internal async Task<IActionResult> PreviewAsync(string subject, string reference, string size, bool check, CancellationToken ct)
    {
        var proof = previews.Open(reference);
        if (proof == null || proof.Subject != subject) return Error(404, "target_unavailable");
        if (check) return Error(400, "invalid_request");
        if (!await HasUserRoleAsync(db, subject, ct)) return Error(403, "forbidden");
        ImmichAccess access;
        await using (var tx = await photos.SnapshotAsync(ct))
        {
            var stop = await store.StopAsync(subject, proof.Target.Id, false, ct);
            if (stop == null) return Error(404, "target_unavailable");
            var initial = await authority.ReadAsync(subject, ct);
            if (initial.Access == null || !await MatchesAsync(proof, stop, initial, ct))
                return Error(409, "refresh_required");
            access = initial.Access;
            await tx.CommitAsync(ct);
        }
        var use = new PhotoAttachment(proof.Revision, proof.Connection, proof.Asset, proof.Digest, false);
        var assessment = await admission.MobileAsync(access, use, size, false, ct);
        return new MobilePreview(assessment, proof.Expires, size, current => FinalAsync(proof, current, ct), clock, ct);
    }

    /// <summary>Check the placement by its storage key and compare every revision on both sides of provider work.</summary>
    private async Task<bool> MatchesAsync(Proof proof, TimelinePhotoStop stop, TimelinePhotoAuthority state, CancellationToken ct)
    {
        var use = await store.PlacementAsync(proof.Subject, proof.Connection, proof.Asset, ct);
        return proof.Target.Matches(stop) && use.Location == proof.Target.Id && use.Revision == proof.Revision &&
            use.Digest == proof.Digest && state.Profile.ConnectionId == proof.Connection &&
            state.Profile.Revision == proof.Profile && state.Policy.Generation == proof.Policy && clock.GetUtcNow() < proof.Expires;
    }

    /// <summary>Pin owner, stop and policy through the final observations, including for a validated mismatch.</summary>
    private async Task<JsonResult?> FinalAsync(Proof proof, Func<Task<bool>> current, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(proof.Subject, ct)) return Error(401, "unauthorized");
        var stop = await store.StopAsync(proof.Subject, proof.Target.Id, true, ct);
        var state = await authority.ReadAsync(proof.Subject, ct);
        var matches = stop != null && state.Access != null && await MatchesAsync(proof, stop, state, ct);
        using var lease = await outbound.EnterAsync(ct);
        if (!await current()) return Error(401, "unauthorized");
        if (!await HasUserRoleAsync(db, proof.Subject, ct)) return Error(403, "forbidden");
        if (stop == null) return Error(404, "target_unavailable");
        if (!matches || lease.Policy.Generation != proof.Policy) return Error(409, "refresh_required");
        await tx.CommitAsync(ct);
        return null;
    }
}
