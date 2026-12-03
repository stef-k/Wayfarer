using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Areas.Public.Controllers;

/// <summary>Revocable live media projection. The containing Trip page is a media-free shell.</summary>
[Area("Public"), AllowAnonymous, Route("trip-photos/{trip:guid}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TripPhotoVisitorController(TripPhotoProjection photos) : ControllerBase
{
    /// <summary>Visitor results are independent of cookies and contain only admitted entries.</summary>
    [HttpGet("visitor/{instance:guid}")]
    public async Task<IActionResult> Gallery(Guid trip, Guid instance, CancellationToken ct) =>
        Ok(await photos.VisitorAsync(trip, instance, ct));

    /// <summary>Independent entity gallery projection without private media metadata.</summary>
    [HttpGet("planning/{kind}/{target:guid}/visitor")]
    public async Task<IActionResult> PlanningGallery(Guid trip, string kind, Guid target, CancellationToken ct) =>
        Ok(await photos.VisitorAsync(trip, null, ct, new(kind, target)));

    /// <summary>Revalidates the exact entity use before delivering a byte.</summary>
    [HttpGet("planning/{kind}/{target:guid}/image/{attachment:guid}")]
    [HttpHead("planning/{kind}/{target:guid}/image/{attachment:guid}")]
    public async Task<IActionResult> PlanningImage(Guid trip, string kind, Guid target, Guid attachment, CancellationToken ct) =>
        await photos.ImageAsync(trip, attachment, null, ct, new(kind, target)) is { } bytes
            ? File(bytes, "image/jpeg") : NotFound();

    /// <summary>Dedicated cover discovery for cards that re-enter view.</summary>
    [HttpGet("cover")]
    public async Task<IActionResult> Cover(Guid trip, Guid? region, CancellationToken ct) =>
        Ok(new { livePreviewUrl = await photos.CoverAsync(trip, region, ct) });

    /// <summary>Revalidates the live projection before returning bytes even on HEAD or conditional GET.</summary>
    [HttpGet("image/{attachment:guid}"), HttpHead("image/{attachment:guid}")]
    public async Task<IActionResult> Image(Guid trip, Guid attachment, CancellationToken ct) =>
        await photos.ImageAsync(trip, attachment, null, ct) is { } bytes
            ? File(bytes, "image/jpeg") : NotFound();
}
