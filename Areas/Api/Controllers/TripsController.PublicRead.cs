using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    /// <summary>
    /// Returns a paginated, searchable list of all public trips.
    /// </summary>
    /// <param name="q">Optional search query to filter trips by name or notes</param>
    /// <param name="sort">Sort order: 'updated' (default) or 'name'</param>
    /// <param name="page">Page number (default: 1)</param>
    /// <param name="pageSize">Items per page (default: 24, max: 100)</param>
    /// <remarks>
    /// No authentication required (optional for ownership flag).
    /// Returns lightweight trip summaries without full regions/segments data.
    /// Breaks sort ties by ascending Trip ID. Offset pages reflect the catalogue at each request.
    ///
    /// Notes field includes HTML limited to 200 words for trip descriptions.
    /// NotesExcerpt provides plain text preview limited to 140 characters.
    /// Only ordinary authored URLs occupy coverImageUrl. Live covers are admitted separately.
    ///
    /// Example: GET /api/trips/public?q=europe&amp;sort=name&amp;page=1&amp;pageSize=20
    /// </remarks>
    /// <returns>
    /// JSON object with:
    /// - items: Array of trip summaries (includes notes HTML limited to 200 words)
    /// - totalCount: Total number of matching trips
    /// - page: Current page number
    /// - pageSize: Items per page
    /// - totalPages: Total number of pages
    /// </returns>
    /// <response code="200">Returns paginated public trips</response>
    [HttpGet("public")]
    [Route("api/trips/public", Order = 0)]
    public async Task<IActionResult> GetPublicTrips(
        [FromQuery] string? q = null,
        [FromQuery] string sort = "updated",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 24,
        [FromQuery] string? tags = null,
        [FromQuery(Name = "tagMode")] string tagMode = "all")
    {
        // Get current user ID if authenticated (to determine IsOwner)
        var currentUser = GetUserFromToken();
        var currentUserId = currentUser?.Id;

        // Validate and cap page size
        pageSize = Math.Min(Math.Max(pageSize, 1), 100);
        page = Math.Max(page, 1);

        // Base query: only public trips
        var query = _dbContext.Trips
            .Include(t => t.User) // Include user for display name
            .Include(t => t.Regions).ThenInclude(r => r.Places)
            .Include(t => t.Segments)
            .Include(t => t.Tags)
            .Where(t => t.IsPublic)
            .AsNoTracking();

        // Apply search filter
        if (!string.IsNullOrWhiteSpace(q))
        {
            var searchTerm = q.ToLower();
            query = query.Where(t =>
                t.Name.ToLower().Contains(searchTerm) ||
                (t.Notes != null && t.Notes.ToLower().Contains(searchTerm))
            );
        }

        var parsedTags = ParseTagSlugs(tags);
        var normalizedTagMode = string.Equals(tagMode, "any", StringComparison.OrdinalIgnoreCase) ? "any" : "all";
        if (parsedTags.Length > 0)
        {
            query = _tripTagService.ApplyTagFilter(query, parsedTags, normalizedTagMode);
        }

        // Apply sorting
        var orderedQuery = sort.ToLower() switch
        {
            "name" => query.OrderBy(t => t.Name),
            _ => query.OrderByDescending(t => t.UpdatedAt) // "updated" or default
        };

        // Get total count before pagination
        var totalCount = await query.CountAsync();

        // Apply pagination and project to DTO
        var items = await orderedQuery
            .ThenBy(t => t.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(t => new
            {
                Trip = new ApiPublicTripSummaryDto
                {
                    Id = t.Id,
                    Name = t.Name,
                    OwnerDisplayName = t.User.DisplayName,
                    NotesExcerpt = RichNotes.ToPlainText(t.Notes),
                    Notes = RichNotes.Normalize(t.Notes), // Full HTML notes (will be word-limited below)
                    CoverImageUrl = PublicAuthoredCover(t.CoverImageUrl),
                    CenterLat = t.CenterLat,
                    CenterLon = t.CenterLon,
                    Zoom = t.Zoom,
                    UpdatedAt = t.UpdatedAt,
                    RegionsCount = t.Regions!.Count(),
                    AreasCount = t.Regions!.Where(r => r.Areas != null).SelectMany(r => r.Areas!).Count(),
                    PlacesCount = t.Regions!.Where(r => r.Places != null).SelectMany(r => r.Places!).Count(),
                    SegmentsCount = t.Segments!.Count(),
                    IsOwner = t.UserId == currentUserId,
                    Tags = t.Tags.Select(tag => new TripTagDto(tag.Id, tag.Name, tag.Slug)).ToList()
                },
                t.UserId // Keep internally for IsOwner calculation
            })
            .ToListAsync();

        // Extract just the DTOs (UserId was only needed for IsOwner calculation)
        var tripItems = items.Select(x => x.Trip).ToList();

        // Process notes: strip HTML for excerpt, limit HTML notes to 200 words
        foreach (var item in tripItems)
        {
            // Process plain text excerpt
            if (!string.IsNullOrWhiteSpace(item.NotesExcerpt))
            {

                if (item.NotesExcerpt.Length > 140)
                {
                    item.NotesExcerpt = item.NotesExcerpt.Substring(0, 137) + "...";
                }
            }

            // Limit HTML notes to 200 words
            if (!string.IsNullOrWhiteSpace(item.Notes))
            {
                item.Notes = RichNotes.Normalize(LimitHtmlToWords(item.Notes, 200));
            }
        }

        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        IReadOnlyList<TripTagDto> selectedTags = parsedTags.Length == 0
            ? Array.Empty<TripTagDto>()
            : await _dbContext.Tags
                .Where(t => parsedTags.Contains(t.Slug))
                .Select(t => new TripTagDto(t.Id, t.Name, t.Slug))
                .ToListAsync();

        await ProjectLiveCoversAsync(tripItems.Select(item => new LiveCoverSlot(item.Id, null, item.CoverImageUrl,
            url => item.LiveCoverPreviewUrl = url)), HttpContext.RequestAborted);

        return Ok(new
        {
            items = tripItems,
            totalCount,
            page,
            pageSize,
            totalPages,
            selectedTags,
            tagMode = normalizedTagMode
        });
    }

    /// <summary>
    /// Returns JSON metadata with absolute URLs for a public trip's cover image and map snapshot.
    /// Either URL may be null if the trip lacks a cover image or coordinates respectively.
    /// Rate limited for anonymous users.
    /// GET: /api/trips/public/{id}/images
    /// </summary>
    /// <param name="id">The trip identifier.</param>
    /// <returns>JSON with tripId, coverImageUrl, and mapSnapshotUrl.</returns>
    /// <response code="200">Returns image URLs for the public trip</response>
    /// <response code="404">If trip does not exist or is not public</response>
    /// <response code="429">If rate limit exceeded for anonymous users</response>
    [HttpGet("public/{id}/images")]
    [Route("api/trips/public/{id}/images", Order = 0)]
    public async Task<IActionResult> GetPublicTripImages(Guid id)
    {
        // Rate limit anonymous requests to prevent abuse
        var settings = _settingsService.GetSettings();
        if (User.Identity?.IsAuthenticated != true && settings.ProxyImageRateLimitEnabled)
        {
            var clientIp = RateLimitHelper.GetClientIpAddress(HttpContext);
            if (RateLimitHelper.IsRateLimitExceeded(RateLimitCache, clientIp, settings.ProxyImageRateLimitPerMinute))
            {
                _logger.LogWarning("Trip images API rate limit exceeded for IP: {ClientIp}", clientIp);
                return StatusCode(429, "Too many requests. Please try again later.");
            }
        }

        var trip = await _dbContext.Trips
            .Where(t => t.IsPublic && t.Id == id)
            .Select(t => new
            {
                t.Id,
                t.CoverImageUrl,
                t.CenterLat,
                t.CenterLon,
                t.Zoom
            })
            .FirstOrDefaultAsync();

        if (trip == null)
        {
            return NotFound(new { error = "Trip not found or not public" });
        }

        var scheme = Request.Scheme;
        var host = Request.Host.ToString();

        // A stored live photo link does not claim the ordinary cover endpoint or block the live fallback.
        string? coverImageUrl = !string.IsNullOrWhiteSpace(PublicAuthoredCover(trip.CoverImageUrl))
            ? $"{scheme}://{host}/Public/Trips/{trip.Id}/CoverImage"
            : null;

        // A live URL in the single-cover response is also revocable and must not be cached.
        if (coverImageUrl == null && CoverPhotos() is { } photos &&
            await photos.CoverAsync(id, null, HttpContext.RequestAborted) is { } live)
        {
            coverImageUrl = $"{scheme}://{host}{live}";
            Response.Headers.CacheControl = "no-store";
        }

        string? mapSnapshotUrl = trip.CenterLat.HasValue && trip.CenterLon.HasValue && trip.Zoom.HasValue
            ? $"{scheme}://{host}/Public/Trips/{trip.Id}/MapSnapshot"
            : null;

        return Ok(new
        {
            tripId = trip.Id,
            coverImageUrl,
            mapSnapshotUrl
        });
    }
}
