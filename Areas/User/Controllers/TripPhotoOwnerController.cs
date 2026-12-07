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
    [HttpGet("planning/{kind}/{target:guid}/owner")]
    [HttpGet("owner")]
    public async Task<IActionResult> Gallery(Guid trip, CancellationToken ct, [FromRoute] string? kind = null, [FromRoute] Guid? target = null) =>
        await photos.OwnerAsync(trip, Owner, ct, Scope(kind, target)) is { } gallery ? Ok(gallery) : NotFound();

    /// <summary>Owner ability to see approved content does not depend on its publication rule.</summary>
    [HttpGet("planning/{kind}/{target:guid}/owner-image/{attachment:guid}")]
    [HttpGet("owner-image/{attachment:guid}")]
    public async Task<IActionResult> Image(Guid trip, Guid attachment, CancellationToken ct, [FromRoute] string? kind = null, [FromRoute] Guid? target = null) =>
        await photos.ImageAsync(trip, attachment, Owner, ct, Scope(kind, target)) is { } bytes ? File(bytes, "image/jpeg") : NotFound();

    /// <summary>Catalog browse returns private opaque handles.</summary>
    [HttpGet("planning/{kind}/{target:guid}/picker")]
    [HttpGet("picker")]
    public async Task<IActionResult> Picker(Guid trip, int page, bool albums, string? album, CancellationToken ct, [FromRoute] string? kind = null, [FromRoute] Guid? target = null) =>
        await picker.BrowseAsync(trip, Owner, page, albums, album, ct, Scope(kind, target)) is { } result ? Ok(result) : NotFound();

    /// <summary>The selected preview token travels with its exact bytes and cannot populate a retired editor.</summary>
    [HttpGet("planning/{kind}/{target:guid}/picker-image")]
    [HttpGet("picker-image")]
    public async Task<IActionResult> Preview(Guid trip, string handle, CancellationToken ct, [FromRoute] string? kind = null,
        [FromRoute] Guid? target = null, [FromQuery] Guid? instance = null)
    {
        if (await picker.PreviewAsync(trip, Owner, handle, ct, Scope(kind, target)) is not { } result) return NotFound();
        if (instance.HasValue && result.Instance != instance) return Conflict();
        Response.Headers["X-Wayfarer-Photo-Selection"] = result.Selection;
        return File(result.Bytes, "image/jpeg");
    }

    /// <summary>One explicit library-wide scan step around the saved Place pin.</summary>
    [HttpGet("planning/place/{place:guid}/nearby")]
    public async Task<IActionResult> Nearby(Guid trip, Guid place, int radius, string? continuation, CancellationToken ct) =>
        Ok(await picker.NearbyAsync(trip, place, Owner, radius, continuation, ct));

    /// <summary>Preview of unsaved publication rules, not a change to the profile or gallery.</summary>
    [HttpPost("rule-preview"), RequestSizeLimit(MaximumBody)]
    public async Task<IActionResult> RulePreview(Guid trip, PhotoFolderRules rules, CancellationToken ct) =>
        await picker.RulePreviewAsync(trip, Owner, rules, ct) is { } matches ? Ok(matches) : BadRequest();

    /// <summary>Issues a short-lived permit for the same bytes that will be kept for save recovery.</summary>
    [HttpPost("planning/{kind}/{target:guid}/prepare")]
    [HttpPost("prepare"), RequestSizeLimit(MaximumBody)]
    public async Task<IActionResult> Prepare(Guid trip, CancellationToken ct, [FromRoute] string? kind = null, [FromRoute] Guid? target = null) =>
        await mutations.PrepareAsync(Owner, trip, await ReadBodyAsync(ct), ct, Scope(kind, target)) is { } proof ? Ok(new { proof }) : BadRequest();

    /// <summary>A duplicate submit gets its own earlier outcome, never the current gallery.</summary>
    [HttpPost("planning/{kind}/{target:guid}/save")]
    [HttpPost("save"), RequestSizeLimit(MaximumBody)]
    public async Task<IActionResult> Save(Guid trip, CancellationToken ct, [FromRoute] string? kind = null, [FromRoute] Guid? target = null) =>
        await mutations.ExecuteAsync(Owner, trip, Proof, await ReadBodyAsync(ct), ct, Scope(kind, target)) is { } outcome ? Ok(outcome) : BadRequest();

    /// <summary>Lookup cannot execute a pending operation. Unobserved returns 204.</summary>
    [HttpGet("planning/{kind}/{target:guid}/receipt")]
    [HttpGet("receipt")]
    public async Task<IActionResult> Receipt(Guid trip, CancellationToken ct, [FromRoute] string? kind = null, [FromRoute] Guid? target = null) =>
        await mutations.LookupAsync(Owner, trip, Proof, ct, Scope(kind, target)) is { } outcome ? Ok(outcome) : NoContent();

    /// <summary>Only the original unscoped route uses the Trip gallery.</summary>
    private static PlanningPhotoScope? Scope(string? kind, Guid? target) =>
        kind == null ? null : new(kind, target ?? Guid.Empty);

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
