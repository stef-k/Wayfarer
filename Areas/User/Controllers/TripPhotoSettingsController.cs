using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Areas.User.Controllers;

/// <summary>Per-owner Immich connection and publication policy writes.</summary>
[Area("User"), ApiController, Route("trip-photos/settings")]
[Authorize(AuthenticationSchemes = "Identity.Application"), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(64 * 1024)]
public sealed class TripPhotoSettingsController(PhotoProfileService profiles) : ControllerBase
{
    /// <summary>The current owner cannot modify another account's credential or policy.</summary>
    private string Owner => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

    /// <summary>Receives a candidate without echoing it in success or rejection.</summary>
    [HttpPost("connect")]
    public async Task<IActionResult> Connect(PhotoConnectRequest request, CancellationToken ct) =>
        await profiles.ConnectAsync(Owner, request.Endpoint, request.Key, ct) ? NoContent() : BadRequest();

    /// <summary>Retires the current connection without reaching the provider.</summary>
    [HttpPost("disconnect")]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        await profiles.DisconnectAsync(Owner, ct);
        return NoContent();
    }

    /// <summary>Installs the complete validated policy, including an explicit empty rule list.</summary>
    [HttpPost("rules")]
    public async Task<IActionResult> Rules(PhotoRulesRequest request, CancellationToken ct) =>
        await profiles.RulesAsync(Owner, request.Revision, request.Policy, ct) ? NoContent() : BadRequest();
}

/// <summary>Candidate endpoint and secret accepted only on the protected owner connection route.</summary>
public sealed record PhotoConnectRequest(string? Endpoint, string? Key);

/// <summary>Complete versioned policy edit. The root paths are owner-authored, not provider disclosures.</summary>
public sealed record PhotoRulesRequest(Guid Revision, PhotoFolderRules Policy);
