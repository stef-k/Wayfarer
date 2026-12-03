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

    /// <summary>Revalidates the live projection before returning bytes even on HEAD or conditional GET.</summary>
    [HttpGet("image/{attachment:guid}"), HttpHead("image/{attachment:guid}")]
    public async Task<IActionResult> Image(Guid trip, Guid attachment, CancellationToken ct) =>
        await photos.ImageAsync(trip, attachment, null, ct) is { } bytes
            ? File(bytes, "image/jpeg") : NotFound();
}
