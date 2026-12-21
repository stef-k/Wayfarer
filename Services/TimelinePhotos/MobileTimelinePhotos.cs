using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Bind mobile reads to the Timeline writer's parent identity and saved placements.</summary>
internal sealed class MobileTimelinePhotos(ApplicationDbContext db, TimelinePhotoStore store, TripPhotoStore photos,
    TimelinePhotoAuthorityReader authority, PhotoOutboundPolicy outbound, PhotoAdmission admission,
    IDataProtectionProvider protection, TimeProvider clock)
    : MobilePlacementPhotos<int>(db, photos, outbound, admission, protection, clock,
        pagePurpose: "Wayfarer.Mobile.OwnerPhotos.Location.Page.v1",
        previewPurpose: "Wayfarer.Mobile.OwnerPhotos.Location.Preview.v1")
{
    /// <inheritdoc/>
    protected override async Task<MobilePlacementTarget<int>?> ParentAsync(string owner, int id, bool locked, CancellationToken ct)
    {
        var parent = await store.StopAsync(owner, id, locked, ct);
        return parent == null ? null : new("location", id, parent.Lifetime, parent.Version);
    }

    /// <inheritdoc/>
    protected override Task<List<PhotoAttachment>> PageAsync(string owner, int id, Guid after, CancellationToken ct) =>
        store.PageAsync(owner, id, after, ct);

    /// <inheritdoc/>
    protected override Task<TimelinePhotoAuthority> AuthorityAsync(string owner, CancellationToken ct) =>
        authority.ReadAsync(owner, ct);

    /// <inheritdoc/>
    protected override async Task<bool> AttachedAsync(Proof proof, CancellationToken ct)
    {
        var use = await store.PlacementAsync(proof.Subject, proof.Connection, proof.Asset, ct);
        return use.Location == proof.Target.Id && use.Revision == proof.Revision && use.Digest == proof.Digest;
    }
}
