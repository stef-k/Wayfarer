using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Areas.Public.Controllers;

/// <summary>Live photo-only projection used by the full public Timeline and its exact image URLs.</summary>
[Area("Public"), AllowAnonymous, Route("timeline-photos/visitor")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TimelinePhotoVisitorController(IServiceProvider services) : ControllerBase
{
    /// <summary>Only admitted URLs appear, independent of login state.</summary>
    [HttpGet("{location:int}")]
    public async Task<IActionResult> List(int location, CancellationToken ct) =>
        Ok(await services.GetRequiredService<TimelinePhotoVisitor>().ListAsync(location, ct));

    /// <summary>No cache validators are issued. Withheld and retired URLs return 404 even when conditional.</summary>
    [HttpGet("{location:int}/image/{id:guid}"), HttpHead("{location:int}/image/{id:guid}")]
    public async Task<IActionResult> Image(int location, Guid id, CancellationToken ct) =>
        await services.GetRequiredService<TimelinePhotoVisitor>().ImageAsync(location, id, ct) is { } bytes
            ? File(bytes, "image/jpeg") : NotFound();
}
