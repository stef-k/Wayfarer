using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.VisitPhotos;

namespace Wayfarer.Areas.Public.Controllers;

/// <summary>Opaque public journal projection, independent of Visit progress and Timeline exposure.</summary>
[Area("Public"), AllowAnonymous, Route("visit-photos/visitor/{trip:guid}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class VisitPhotoVisitorController(IServiceProvider services) : ControllerBase
{
    private VisitPhotoVisitor Visitor => services.GetRequiredService<VisitPhotoVisitor>();

    /// <summary>Returns only currently admitted images, with no Visit IDs or provider facts.</summary>
    [HttpGet]
    public async Task<IActionResult> List(Guid trip, CancellationToken ct) => Ok(await Visitor.ListAsync(trip, ct));

    /// <summary>Never serves a retired or withheld URL, including conditional and owner-cookie requests.</summary>
    [HttpGet("image/{photo:guid}")]
    public async Task<IActionResult> Image(Guid trip, Guid photo, CancellationToken ct) =>
        await Visitor.ImageAsync(trip, photo, ct) is { } bytes ? File(bytes, "image/jpeg") : NotFound();
}
