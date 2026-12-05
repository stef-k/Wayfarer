using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Services.VisitPhotos;

namespace Wayfarer.Areas.User.Controllers;

/// <summary>The private Web Visit journal and reviewed two-switch publication surface.</summary>
[Area("User"), Authorize(AuthenticationSchemes = "Identity.Application", Roles = "User")]
[Route("visit-photos/owner"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class VisitPhotoOwnerController(IServiceProvider services) : ControllerBase
{
    private VisitPhotoOwner Owner => services.GetRequiredService<VisitPhotoOwner>();
    private VisitPhotoAttempts Attempts => services.GetRequiredService<VisitPhotoAttempts>();
    private string Subject => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    private string? Reference => Request.Headers["X-Wayfarer-Photo-Reference"].FirstOrDefault();

    /// <summary>Photographs attached to this Visit, independent of unsaved Visit fields.</summary>
    [HttpGet("visit/{id:guid}")]
    public async Task<IActionResult> Visit(Guid id, CancellationToken ct) =>
        await Owner.AtAsync(Subject, id, ct) is { } detail ? Ok(detail) : NotFound();

    /// <summary>Independent publication settings and, on request, first-activation review candidates.</summary>
    [HttpGet("trip/{id:guid}")]
    public async Task<IActionResult> Trip(Guid id, bool bulk, CancellationToken ct) =>
        await Owner.SwitchesAsync(Subject, id, bulk, ct) is { } detail ? Ok(detail) : NotFound();

    /// <summary>Saves Visit matching controls without touching Timeline or journal placement.</summary>
    [HttpPost("settings"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings([FromBody] TimelinePhotoSettingsRequest? body, CancellationToken ct) =>
        body != null && await Owner.SaveSettingsAsync(Subject, new(body.Revision, body.Enabled, body.Metres, body.Minutes), ct)
            ? NoContent() : Conflict();

    /// <summary>One explicit search step. Opening the private Visit editor never starts a search.</summary>
    [HttpGet("suggested/{id:guid}")]
    public async Task<IActionResult> Suggested(Guid id, CancellationToken ct) =>
        Ok(await services.GetRequiredService<VisitPhotoDiscovery>().ReadAsync(Subject, id, Reference, ct));

    /// <summary>Owner catalog, including Albums and private manual selection without GPS.</summary>
    [HttpGet("catalog")]
    public async Task<IActionResult> Catalog(string mode, int page, CancellationToken ct)
    {
        if (page is < 1 or > 10000 || mode is not ("all" or "album" or "albums")) return BadRequest();
        try { return await Owner.CatalogAsync(Subject, mode, page, Reference, ct) is { } data ? Ok(data) : StatusCode(503); }
        catch (PhotoProviderUnavailable) { return StatusCode(503); }
    }

    /// <summary>Preview the exact sanitized image to be reviewed without changing the saved placement.</summary>
    [HttpGet("preview")]
    public async Task<IActionResult> Preview(CancellationToken ct)
    {
        if (await Owner.PreviewAsync(Subject, Reference, ct) is not { } photo) return NotFound();
        Response.Headers["X-Wayfarer-Photo-Selection"] = photo.Selection;
        return File(photo.Bytes, "image/jpeg");
    }

    /// <summary>Returns effective visibility and both independently applied restrictions privately.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct) =>
        await Owner.StatusAsync(Subject, Reference, ct) is { } status ? Ok(status) : NotFound();

    /// <summary>Reads current placement after a historical receipt, regardless of the previous Visit.</summary>
    [HttpGet("placement")]
    public async Task<IActionResult> Placement(CancellationToken ct) =>
        await Owner.PlacementAsync(Subject, Reference, ct) is { } current ? Ok(current) : StatusCode(503);

    /// <summary>Prepares the exact visible review, including the source Visit for Move.</summary>
    [HttpPost("review"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Review([FromBody] VisitPhotoReviewInput? body, CancellationToken ct)
    {
        if (body == null) return BadRequest();
        try
        {
            return await services.GetRequiredService<VisitPhotoReviewer>()
                .ReadAsync(Subject, body.Visit, body.Version, body.Kind, body.Handle, ct) is { } review
                ? Ok(review) : Conflict();
        }
        catch (JournalPreviewChanged) { return Conflict(new { Reason = "preview-changed" }); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(503); }
    }

    /// <summary>Returns exact-byte correlation before dispatch, so the browser can persist recovery evidence.</summary>
    [HttpPost("prepare"), ValidateAntiForgeryToken, RequestSizeLimit(262144)]
    public async Task<IActionResult> Prepare(CancellationToken ct) =>
        await Attempts.PrepareAsync(Subject, await BodyAsync(ct), ct) is { } proof ? Ok(new { proof }) : BadRequest();

    /// <summary>Dispatches one reviewed action or complete switch change and saves its matching receipt.</summary>
    [HttpPost("save"), ValidateAntiForgeryToken, RequestSizeLimit(262144)]
    public async Task<IActionResult> Save(CancellationToken ct) =>
        await Attempts.ExecuteAsync(Subject, await BodyAsync(ct), Reference, ct) is { } result ? Ok(result) : Conflict();

    /// <summary>Returns historical evidence or seals an expired attempt without applying a photo edit.</summary>
    [HttpGet("receipt")]
    public async Task<IActionResult> Receipt(CancellationToken ct) =>
        await Attempts.LookupAsync(Subject, Reference, ct) is { } result ? Ok(result) : NoContent();

    private async Task<byte[]> BodyAsync(CancellationToken ct)
    {
        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        return body.ToArray();
    }
}

/// <summary>Owner's requested action against a specific saved Visit version.</summary>
public sealed record VisitPhotoReviewInput(Guid Visit, Guid Version, string Kind, string? Handle);
