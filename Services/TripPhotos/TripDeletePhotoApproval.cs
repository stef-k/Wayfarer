using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Purpose-bound approval returned with the ordinary Web Trip deletion preview.</summary>
internal sealed class TripDeletePhotoApproval(IDataProtectionProvider keys)
{
    private readonly IDataProtector protector = keys.CreateProtector("Wayfarer.TripPhotos.DeleteTrip.1");

    /// <summary>Issues a bounded permit even when the owner reviewed an empty gallery.</summary>
    internal string Issue(string owner, Guid trip, Guid instance, PlanningPhotoLoss[] photos) =>
        protector.Protect(TripPhotoStore.Json(new Approval(owner, trip, instance, PlanningPhotoLoss.Fingerprint(photos),
            DateTimeOffset.UtcNow.AddMinutes(10))));

    /// <summary>Requires a matching latest review when references would be lost or an earlier preview was supplied.</summary>
    internal void Require(string owner, Guid trip, Guid instance, PlanningPhotoLoss[] photos, string? token)
    {
        if (token == null)
        {
            if (photos.Any(row => row.Count > 0)) throw PlanningPhotoLoss.ReviewRequired();
            return;
        }
        try
        {
            var value = TripPhotoStore.FromJson<Approval>(protector.Unprotect(token));
            if (value.Owner == owner && value.Trip == trip && value.Instance == instance &&
                value.Fingerprint == PlanningPhotoLoss.Fingerprint(photos) && value.Expires > DateTimeOffset.UtcNow) return;
        }
        catch (Exception error) when (error is CryptographicException or JsonException) { }
        throw new TripMetadataMutationRejected(409, "photo_loss_review_stale", "Review the current Trip and its photos before deleting.");
    }

    /// <summary>Private proof of the complete reviewed deletion footprint.</summary>
    private sealed record Approval(string Owner, Guid Trip, Guid Instance, string Fingerprint, DateTimeOffset Expires);
}
