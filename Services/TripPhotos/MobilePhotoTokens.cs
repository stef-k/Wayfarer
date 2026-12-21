using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using static Wayfarer.Services.TripPhotos.MobilePhotoProtocol;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Canonical bounded encoding with an independent Data Protection purpose for each type of proof.</summary>
internal sealed class MobilePhotoTokens<T>(IDataProtectionProvider protection, string purpose) where T : class
{
    private readonly IDataProtector protector = protection.CreateProtector(purpose);

    /// <summary>Fail the page if any saved use cannot be represented within the protocol limit.</summary>
    internal string Write(T proof)
    {
        var value = WebEncoders.Base64UrlEncode(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(proof)));
        return value.Length <= 4096 ? value : throw new InvalidDataException();
    }

    /// <summary>Require canonical unpadded base64url and an authentic, independently purposed payload.</summary>
    internal T? Open(string reference)
    {
        try
        {
            var encoded = WebEncoders.Base64UrlDecode(reference);
            if (WebEncoders.Base64UrlEncode(encoded) != reference) return null;
            return JsonSerializer.Deserialize<T>(protector.Unprotect(encoded));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
    }
}

/// <summary>Buffered provider outcome awaits credential refresh and final local authority, even for a mismatch.</summary>
internal sealed class MobilePreview(PhotoAssessment assessment, DateTimeOffset expires, string size,
    Func<Func<Task<bool>>, Task<JsonResult?>> validate, TimeProvider clock, CancellationToken ct) : ActionResult
{
    /// <summary>Expiry includes all waits. No headers about a successful representation precede this decision.</summary>
    internal async Task<IActionResult> ReleaseAsync(HttpContext http, Func<Task<bool>> current)
    {
        var status = await validate(current);
        ct.ThrowIfCancellationRequested();
        if (status != null) return status;
        if (clock.GetUtcNow() >= expires) return Error(409, "refresh_required");
        if (assessment.State == PhotoAdmission.Changed) return Error(409, "preview_changed");
        if (assessment.State != PhotoAdmission.Available) return Error(503, "preview_unavailable");
        http.Response.Headers["X-Wayfarer-Photo-Size"] = size;
        return assessment.Preview is { } preview ? new FileContentResult(preview.Bytes, "image/jpeg") : new NoContentResult();
    }
}
