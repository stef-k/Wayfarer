using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Areas.User.Controllers;

/// <summary>Cookie-only owner gallery, picker and conditional mutations.</summary>
[Area("User"), ApiController, Route("trip-photos/{trip:guid}")]
[Authorize(AuthenticationSchemes = "Identity.Application"), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TripPhotoOwnerController(TripPhotoProjection photos, TripPhotoPicker picker,
    TripPhotoMutations mutations) : ControllerBase
{
    private const int MaximumBody = 128 * 1024;

    /// <summary>The authenticated Wayfarer owner, never supplied by a form parameter.</summary>
    private string Owner => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

    /// <summary>Fresh owner state independent of receipt lookup.</summary>
    [HttpGet("owner")]
    public async Task<IActionResult> Gallery(Guid trip, CancellationToken ct) =>
        await photos.OwnerAsync(trip, Owner, ct) is { } gallery ? Ok(gallery) : NotFound();

    /// <summary>Owner ability to see approved content does not depend on its publication rule.</summary>
    [HttpGet("owner-image/{attachment:guid}")]
    public async Task<IActionResult> Image(Guid trip, Guid attachment, CancellationToken ct) =>
        await photos.ImageAsync(trip, attachment, Owner, ct) is { } bytes ? File(bytes, "image/jpeg") : NotFound();

    /// <summary>Catalog browse returns private opaque handles.</summary>
    [HttpGet("picker")]
    public async Task<IActionResult> Picker(Guid trip, int page, bool albums, string? album, CancellationToken ct) =>
        await picker.BrowseAsync(trip, Owner, page, albums, album, ct) is { } result ? Ok(result) : NotFound();

    /// <summary>The selected preview token travels with its exact normalized image bytes.</summary>
    [HttpGet("picker-image")]
    public async Task<IActionResult> Preview(Guid trip, string handle, CancellationToken ct)
    {
        if (await picker.PreviewAsync(trip, Owner, handle, ct) is not { } result) return NotFound();
        Response.Headers["X-Wayfarer-Photo-Selection"] = result.Selection;
        return File(result.Bytes, "image/jpeg");
    }

    /// <summary>Preview of unsaved publication rules, not a change to the profile or gallery.</summary>
    [HttpPost("rule-preview"), RequestSizeLimit(MaximumBody)]
    public async Task<IActionResult> RulePreview(Guid trip, PhotoFolderRules rules, CancellationToken ct) =>
        await picker.RulePreviewAsync(trip, Owner, rules, ct) is { } matches ? Ok(matches) : BadRequest();

    /// <summary>Issues a short-lived permit for the same bytes that will be kept for save recovery.</summary>
    [HttpPost("prepare"), RequestSizeLimit(MaximumBody)]
    public async Task<IActionResult> Prepare(Guid trip, CancellationToken ct) =>
        await mutations.PrepareAsync(Owner, trip, await ReadBodyAsync(ct), ct) is { } proof ? Ok(new { proof }) : BadRequest();

    /// <summary>A duplicate submit gets its own earlier outcome, never the current gallery.</summary>
    [HttpPost("save"), RequestSizeLimit(MaximumBody)]
    public async Task<IActionResult> Save(Guid trip, CancellationToken ct) =>
        await mutations.ExecuteAsync(Owner, trip, Proof, await ReadBodyAsync(ct), ct) is { } outcome ? Ok(outcome) : BadRequest();

    /// <summary>Lookup cannot execute a pending operation. Unobserved returns 204.</summary>
    [HttpGet("receipt")]
    public async Task<IActionResult> Receipt(Guid trip, CancellationToken ct) =>
        await mutations.LookupAsync(Owner, trip, Proof, ct) is { } outcome ? Ok(outcome) : NoContent();

    /// <summary>The opaque proof is in a request header, not a link or query string.</summary>
    private string Proof => Request.Headers[TripPhotoMutations.ProofHeader].ToString();

    /// <summary>Request-size metadata limits both known and streaming bodies before hashing exact bytes.</summary>
    private async Task<byte[]> ReadBodyAsync(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}
