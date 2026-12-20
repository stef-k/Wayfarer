using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Services.TripPhotos;

/// <summary>One mobile slot belongs to an exact Trip and entity incarnation.</summary>
internal sealed record MobilePhotoTarget(string Kind, Guid Id, Guid Instance, Guid TripId, Guid TripInstance)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal PlanningPhotoScope? Scope => Kind == "trip" ? null : new(Kind, Id);

    /// <summary>Only compare generations after establishing current ownership and parentage.</summary>
    internal bool Matches(PhotoRead read) => read.Instance == Instance && read.Trip.InstanceId == TripInstance;
}

/// <summary>Protected server-only evidence. The asset is resolved from current storage, never from client input.</summary>
internal sealed record MobilePhotoProof(string Subject, MobilePhotoTarget Target, Guid Use, string Digest,
    Guid Connection, Guid Profile, Guid Policy, Guid Gallery, Guid? Pin, Guid? Cover, DateTimeOffset Expires)
{
    /// <summary>Bind the exact slot, ignoring Trip publication and unrelated galleries.</summary>
    internal static MobilePhotoProof From(PhotoRead read, MobilePhotoTarget target, PhotoAttachment use, DateTimeOffset expires) =>
        new(read.Trip.Owner, target, use.Id, use.Digest, use.ConnectionId, read.Profile.Revision,
            read.Policy.Generation, read.Gallery.Revision, read.Target?.PinVersion, read.Target?.CoverVersion, expires);
}

/// <summary>Owner-only discovery and online admission. Never call Immich from a discovery snapshot.</summary>
internal sealed class MobileTripPhotos(PhotoReadAuthority authority, PhotoProfileService profiles,
    TripPhotoProjection projection, PhotoOutboundPolicy outbound, IDataProtectionProvider protection, TimeProvider clock)
{
    private readonly IDataProtector protector = protection.CreateProtector("Wayfarer.Mobile.OwnerPhotos.Trip.Preview.v1");

    /// <summary>Installation enablement does not attest to any particular connection.</summary>
    internal async Task<IActionResult> CapabilityAsync(string subjectId, CancellationToken ct) =>
        new JsonResult(new { contract = Contract, subjectId, domains = new[] { "trip" },
            enabled = (await outbound.ReadAsync(ct)).Options.Enabled });

    /// <summary>Only a positive profile cutover retires an attachment. Unreadable credentials preserve it.</summary>
    internal async Task<IActionResult> ListAsync(string subjectId, MobilePhotoTarget target, CancellationToken ct)
    {
        var read = await authority.MobileSnapshotAsync(subjectId, target, ct);
        if (read == null) return Error(404, "target_unavailable");
        if (!target.Matches(read)) return Error(409, "refresh_required");
        var usable = profiles.Access(subjectId, read.Profile, read.Policy) != null;
        var expires = clock.GetUtcNow().AddMinutes(5);
        var items = read.Gallery.Photos.Select(use =>
        {
            var retired = read.Profile.Revision != Guid.Empty && read.Profile.ConnectionId != use.ConnectionId;
            var state = retired ? "retired" : usable ? "candidate" : "unavailable";
            string? reference = null;
            if (state == "candidate")
            {
                var proof = MobilePhotoProof.From(read, target, use, expires);
                reference = WebEncoders.Base64UrlEncode(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(proof)));
                if (reference.Length > 4096) throw new InvalidDataException();
            }
            return new { useId = use.Id, state, reference };
        }).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { contract = Contract, subjectId, target, items, next = (string?)null },
            JsonSerializerOptions.Web);
        if (bytes.Length > 160 * 1024) return Error(503, "unavailable");
        return new FileContentResult(bytes, "application/json");
    }

    /// <summary>One current proof permits all sizes of this use, never a picker, visitor or sibling use.</summary>
    internal async Task<IActionResult> PreviewAsync(string subject, string reference, string size, bool check, CancellationToken ct)
    {
        var proof = Open(reference);
        if (proof == null || proof.Subject != subject) return Error(404, "target_unavailable");
        var read = await authority.MobileSnapshotAsync(subject, proof.Target, ct);
        if (read == null) return Error(404, "target_unavailable");
        var use = read.Gallery.Photos.SingleOrDefault(item => item.Id == proof.Use);
        if (use == null || !proof.Target.Matches(read) || clock.GetUtcNow() >= proof.Expires ||
            proof != MobilePhotoProof.From(read, proof.Target, use, proof.Expires))
            return Error(409, "refresh_required");
        var assessment = await projection.MobileImageAsync(read, use, size, check, ct);
        return new MobilePreview(assessment, proof, size, authority, clock, ct);
    }

    /// <summary>Require canonical unpadded base64url and an authentic, independently purposed payload.</summary>
    private MobilePhotoProof? Open(string reference)
    {
        try
        {
            var encoded = WebEncoders.Base64UrlDecode(reference);
            if (WebEncoders.Base64UrlEncode(encoded) != reference) return null;
            return JsonSerializer.Deserialize<MobilePhotoProof>(protector.Unprotect(encoded));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }
}

/// <summary>Buffered provider outcome awaits credential refresh and final local authority, even for a mismatch.</summary>
internal sealed class MobilePreview(PhotoAssessment assessment, MobilePhotoProof proof, string size,
    PhotoReadAuthority authority, TimeProvider clock, CancellationToken ct) : ActionResult
{
    /// <summary>Expiry includes all waits. No headers about a successful representation precede this decision.</summary>
    internal async Task<IActionResult> ReleaseAsync(HttpContext http, Func<Task<bool>> current)
    {
        var status = await authority.MobileCurrentAsync(proof, current, ct);
        ct.ThrowIfCancellationRequested();
        if (status != null) return status;
        if (clock.GetUtcNow() >= proof.Expires) return Error(409, "refresh_required");
        if (assessment.State == PhotoAdmission.Changed) return Error(409, "preview_changed");
        if (assessment.State != PhotoAdmission.Available) return Error(503, "preview_unavailable");
        http.Response.Headers["X-Wayfarer-Photo-Size"] = size;
        return assessment.Preview is { } preview ? new FileContentResult(preview.Bytes, "image/jpeg") : new NoContentResult();
    }
}
