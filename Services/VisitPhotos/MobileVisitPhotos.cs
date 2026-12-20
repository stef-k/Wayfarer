using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

using Wayfarer.Services.TimelinePhotos;
namespace Wayfarer.Services.VisitPhotos;

/// <summary>Bind mobile reads to the Visit writer's parent identity and saved placements.</summary>
internal sealed class MobileVisitPhotos(ApplicationDbContext db, VisitPhotoStore store, TripPhotoStore photos,
    VisitPhotoAuthority authority, PhotoOutboundPolicy outbound, PhotoAdmission admission,
    IDataProtectionProvider protection, TimeProvider clock)
    : MobilePlacementPhotos<Guid>(db, photos, outbound, admission, protection, clock,
        pagePurpose: "Wayfarer.Mobile.OwnerPhotos.Visit.Page.v1",
        previewPurpose: "Wayfarer.Mobile.OwnerPhotos.Visit.Preview.v1")
{
    /// <inheritdoc/>
    protected override async Task<MobilePlacementTarget<Guid>?> ParentAsync(string owner, Guid id, bool locked, CancellationToken ct)
    {
        var parent = await store.VisitAsync(owner, id, locked, ct);
        return parent == null ? null : new("visit", id, parent.Lifetime, parent.Version);
    }

    /// <inheritdoc/>
    protected override Task<List<PhotoAttachment>> PageAsync(string owner, Guid id, Guid after, CancellationToken ct) =>
        store.PageAsync(owner, id, after, ct);

    /// <inheritdoc/>
    protected override Task<TimelinePhotoAuthority> AuthorityAsync(string owner, CancellationToken ct) =>
        authority.ReadAsync(owner, ct);

    /// <inheritdoc/>
    protected override async Task<bool> AttachedAsync(Proof proof, CancellationToken ct)
    {
        var use = await store.UseAsync(proof.Subject, proof.Connection, proof.Asset, ct);
        return use.Visit == proof.Target.Id && use.Revision == proof.Revision && use.Digest == proof.Digest;
    }
}
