using System.Security.Claims;
using System.Text.Json;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>
/// Mobile API controller for visit-related queries.
/// Provides endpoints for polling visit events when SSE is unavailable (e.g., background mode).
/// </summary>
[Area("Api")]
[Route("api/mobile/visits")]
public class MobileVisitsController : MobileApiController
{
    /// <summary>
    /// Maximum allowed value for the 'since' parameter in seconds.
    /// </summary>
    private const int MaxSinceSeconds = 300;

    /// <summary>
    /// Default value for the 'since' parameter in seconds.
    /// </summary>
    private const int DefaultSinceSeconds = 30;

    public MobileVisitsController(
        ApplicationDbContext dbContext,
        ILogger<BaseApiController> logger,
        IMobileCurrentUserAccessor userAccessor)
        : base(dbContext, logger, userAccessor)
    {
    }

    /// <summary>
    /// Gets recent visit events for the authenticated user.
    /// Use this endpoint to poll for visits when SSE is unavailable (e.g., mobile background mode).
    /// Returns visits that started within the specified time window.
    /// </summary>
    /// <param name="since">
    /// Time window in seconds to look back for visits (default: 30, max: 300).
    /// Returns visits where LastSeenAtUtc >= (now - since seconds).
    /// Uses LastSeenAtUtc because it reflects when the visit was confirmed/created,
    /// whereas ArrivedAtUtc is the first hit time which may predate confirmation.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of recent visit events in the same format as SSE broadcasts.</returns>
    /// <response code="200">Returns the list of recent visits (may be empty).</response>
    /// <response code="401">Invalid or missing API token.</response>
    [HttpGet("recent")]
    [ProducesResponseType(typeof(RecentVisitsResponse), 200)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> GetRecentVisitsAsync(
        [FromQuery] int since = DefaultSinceSeconds,
        CancellationToken cancellationToken = default)
    {
        if (Request.Headers.ContainsKey(MobilePhotoProtocol.Context))
            return await RecentWithPhotosAsync(since, cancellationToken);

        var (caller, error) = await EnsureAuthenticatedUserAsync(cancellationToken);
        if (error != null) return error;

        var visitEntities = await Recent(caller!.Id, since).ToListAsync(cancellationToken);
        var visits = visitEntities.Select(VisitSseEventDto.FromVisitEvent).ToList();
        return Ok(new RecentVisitsResponse { Success = true, Visits = visits });
    }

    /// <summary>Both representations use the same last-seen cutoff and ordering.</summary>
    private IOrderedQueryable<PlaceVisitEvent> Recent(string owner, int since)
    {
        // Clamp 'since' to valid range
        var clampedSince = Math.Clamp(since, 1, MaxSinceSeconds);
        var cutoffUtc = DateTime.UtcNow.AddSeconds(-clampedSince);

        return DbContext.PlaceVisitEvents.AsNoTracking()
            .Where(v => v.UserId == owner && v.LastSeenAtUtc >= cutoffUtc)
            .OrderByDescending(v => v.LastSeenAtUtc);
    }

    private sealed record JournalContext(Guid Id, Guid JournalLifetime, Guid JournalVersion);

    /// <summary>Join the trigger-maintained columns in the polling query only. SSE remains unchanged.</summary>
    private async Task<IActionResult> RecentWithPhotosAsync(int since, CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (Request.Headers[MobilePhotoProtocol.Context] is not ["1"]) return BadRequest();
        var denied = Unauthorized(new { message = "Invalid or missing API token." });
        if (!Request.IsHttps || MobilePhotoProtocol.Bearer(Request) is not { } credential) return denied;
        var resolver = IncomingApiTokenResolver.ForRequest(HttpContext, DbContext);
        var ip = RateLimitHelper.GetClientIpAddress(HttpContext);
        var caller = await resolver.ResolveTokenAsync(credential, ip, ct);
        if (caller == null || User.Identity?.IsAuthenticated == true &&
            User.FindFirstValue(ClaimTypes.NameIdentifier) != caller.Id) return denied;
        if (!await MobilePhotoProtocol.HasUserRoleAsync(DbContext, caller.Id, ct)) return StatusCode(403);

        var contexts = DbContext.Database.SqlQuery<JournalContext>($"""
            SELECT "Id", "JournalLifetime", "JournalVersion" FROM public."PlaceVisitEvents" WHERE "UserId" = {caller.Id}
            """);
        var rows = await Recent(caller.Id, since)
            .Join(contexts, v => v.Id, c => c.Id, (visit, context) => new { visit, context })
            .OrderByDescending(row => row.visit.LastSeenAtUtc).ToListAsync(ct);
        var visits = rows.Select(row =>
        {
            var item = JsonSerializer.SerializeToNode(VisitSseEventDto.FromVisitEvent(row.visit))!.AsObject();
            item["photoInstanceId"] = row.context.JournalLifetime;
            item["photoVersion"] = row.context.JournalVersion;
            return item;
        }).ToArray();

        resolver.Reset();
        if ((await resolver.ResolveTokenAsync(credential, ip, ct))?.Id != caller.Id) return denied;
        if (!await MobilePhotoProtocol.HasUserRoleAsync(DbContext, caller.Id, ct)) return StatusCode(403);
        return Ok(new { success = true, visits });
    }
}

/// <summary>
/// Response model for the recent visits endpoint.
/// </summary>
public sealed class RecentVisitsResponse
{
    /// <summary>
    /// Indicates whether the request was successful.
    /// </summary>
    public bool Success { get; init; }

    /// <summary>
    /// List of recent visit events, in the same format as SSE broadcasts.
    /// </summary>
    public IReadOnlyList<VisitSseEventDto> Visits { get; init; } = Array.Empty<VisitSseEventDto>();
}
