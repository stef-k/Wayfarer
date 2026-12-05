using Wayfarer.Util;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using NodaTime;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Areas.User.Controllers;

/// <summary>Private recorded Location photo reads and exact, antiforgery-protected choices.</summary>
[Area("User"), Authorize(AuthenticationSchemes = "Identity.Application", Roles = "User")]
[Route("timeline-photos/owner"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TimelinePhotoOwnerController(IServiceProvider services, ApplicationDbContext db) : ControllerBase
{
    private TimelinePhotoOwner Owner => services.GetRequiredService<TimelinePhotoOwner>();
    private TimelinePhotoMutations Mutations => services.GetRequiredService<TimelinePhotoMutations>();
    private string Subject => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    private string? Reference => Request.Headers["X-Wayfarer-Photo-Reference"].FirstOrDefault();

    /// <summary>Owner opt-in remains independent of the Trip media connection.</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> Settings(CancellationToken ct) => Ok(await Owner.SettingsAsync(Subject, ct));

    /// <summary>Changing matching preferences leaves saved photo uses unchanged.</summary>
    [HttpPost("settings"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings([FromBody] TimelinePhotoSettingsRequest? body, CancellationToken ct) =>
        body != null && await Owner.SaveSettingsAsync(Subject, new(body.Revision, body.Enabled, body.Metres, body.Minutes), ct)
            ? NoContent() : Conflict();

    /// <summary>One unfiltered, bounded Day scan. Private cursor travels in a header, not a URL.</summary>
    [HttpGet("day")]
    public async Task<IActionResult> Day(CancellationToken ct)
    {
        try
        {
            StringValues dateType = Request.Query["dateType"];
            if (dateType.Count != 1 || dateType[0] != "day") return BadRequest();
            var scope = TimelineCalendarScope.Parse(Request.Query, false, SystemClock.Instance.GetCurrentInstant(), db.HistoryEnvironment);
            return Ok(await services.GetRequiredService<TimelinePhotoDiscovery>().ReadAsync(Subject, scope, Reference, ct));
        }
        catch (HistoryRequestException) { return BadRequest(); }
        catch (HistoryQualificationException) { return StatusCode(503); }
    }

    /// <summary>Reads only a current owned Location without exposing provider IDs.</summary>
    [HttpGet("stop/{id:int}")]
    public async Task<IActionResult> Stop(int id, CancellationToken ct) =>
        await Owner.AtAsync(Subject, id, ct) is { } detail ? Ok(detail) : NotFound();

    /// <summary>Pages the manually selectable owned catalog, regardless of GPS evidence.</summary>
    [HttpGet("catalog")]
    public async Task<IActionResult> Catalog(int page, CancellationToken ct)
    {
        if (page is < 1 or > 10000) return BadRequest();
        try { return await Owner.CatalogAsync(Subject, page, ct) is { } catalog ? Ok(catalog) : StatusCode(503); }
        catch (PhotoProviderUnavailable) { return StatusCode(503); }
    }

    /// <summary>Returns only a generated derivative and its bound selection, never an Immich redirect.</summary>
    [HttpGet("preview")]
    public async Task<IActionResult> Preview(CancellationToken ct)
    {
        if (await Owner.PreviewAsync(Subject, Reference, ct) is not { } photo) return NotFound();
        Response.Headers["X-Wayfarer-Photo-Selection"] = photo.Selection;
        return File(photo.Bytes, "image/jpeg");
    }

    /// <summary>Runs a visitor admission check independently of the saved choice.</summary>
    [HttpGet("visibility")]
    public async Task<IActionResult> Visibility(CancellationToken ct) =>
        await Owner.VisibilityAsync(Subject, Reference, ct) is { } status ? Ok(status) : NotFound();

    /// <summary>A separate read of the connected asset's current placement after a historical receipt.</summary>
    [HttpGet("placement")]
    public async Task<IActionResult> Placement(CancellationToken ct) =>
        await Owner.PlacementAsync(Subject, Reference, ct) is { } placement ? Ok(placement) : StatusCode(503);

    /// <summary>Produces the exact reviewed state before the owner confirms the final save.</summary>
    [HttpPost("review"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Review([FromBody] TimelinePhotoReviewInput? body, CancellationToken ct)
    {
        if (body == null) return BadRequest();
        try
        {
            return await services.GetRequiredService<TimelinePhotoReviewer>()
                .ReviewAsync(Subject, new(body.Location, body.Version, body.Handle, body.Kind), ct) is { } review
                ? Ok(review) : Conflict();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(503); }
    }

    /// <summary>Prepares a proof over the exact retained JSON bytes.</summary>
    [HttpPost("prepare"), ValidateAntiForgeryToken, RequestSizeLimit(16384)]
    public async Task<IActionResult> Prepare(CancellationToken ct) =>
        await Mutations.PrepareAsync(Subject, await BodyAsync(ct), ct) is { } proof ? Ok(new { proof }) : BadRequest();

    /// <summary>Dispatches a single protected action and returns its historical terminal outcome.</summary>
    [HttpPost("save"), ValidateAntiForgeryToken, RequestSizeLimit(16384)]
    public async Task<IActionResult> Save(CancellationToken ct) =>
        await Mutations.ExecuteAsync(Subject, await BodyAsync(ct), Reference, ct) is { } outcome ? Ok(outcome) : Conflict();

    /// <summary>Returns historical evidence or seals an expired attempt without applying a photo edit.</summary>
    [HttpGet("receipt")]
    public async Task<IActionResult> Receipt(CancellationToken ct) =>
        await Mutations.LookupAsync(Subject, Reference, ct) is { } outcome ? Ok(outcome) : NoContent();

    private async Task<byte[]> BodyAsync(CancellationToken ct)
    {
        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, ct);
        return body.ToArray();
    }
}

/// <summary>Cookie owner matching preferences within the installation envelope.</summary>
public sealed record TimelinePhotoSettingsRequest(Guid Revision, bool Enabled, int Metres, int Minutes);

/// <summary>Requests a review of one explicit action at a saved record version.</summary>
public sealed record TimelinePhotoReviewInput(int Location, Guid? Version, string? Handle, string Kind);
