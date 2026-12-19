using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Planning;
using Wayfarer.Models.ViewModels;
using Wayfarer.Util;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripEditorController
{
    /// <summary>Read the current active owner's Trip, including shared Trips, under one private snapshot.</summary>
    [HttpGet("planning/schedule")]
    public async Task<IActionResult> Schedule(Guid tripId, CancellationToken token)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(owner)) return Unauthorized();
        await using var snapshot = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var trip = await ScheduleGraph()
            .SingleOrDefaultAsync(t => t.Id == tripId && t.UserId == owner && t.User.IsActive, token);
        if (trip == null) return NotFound();

        // One local inventory for the graph. Only populated uses need a fresh owner preview check.
        var photos = await PlanningPhotoLoss.ReadAsync(_dbContext, tripId, token, rootGallery: true);
        var media = photos.Where(photo => photo.Count > 0).Select(photo => new { photo.Kind, photo.Id, photo.Instance });
        var targets = new List<object>();
        targets.Add(new { type = "trip", trip.Id, trip.Name,
            cover = ImageProxyHelper.ToProxyUrl(trip.CoverImageUrl), entries = Entries(trip, "trip") });
        foreach (var region in ItineraryPresentation.OrderRegions(trip.Regions).OrderByDescending(ItineraryPresentation.IsShadowRegion))
        {
            token.ThrowIfCancellationRequested();
            // The viewer mounts the canonical accordion (including its Areas) only while it has Places.
            var shadow = ItineraryPresentation.IsShadowRegion(region);
            var viewerMissing = shadow && region.Places.Count == 0;
            var entries = Entries(region, "region");
            if (!viewerMissing || entries.Length > 0 || region.Areas.Count > 0 ||
                !string.IsNullOrWhiteSpace(region.CoverImageUrl) || HtmlHelpers.HasVisibleContent(region.Notes) ||
                photos.Any(p => p.Id == region.Id && p.Kind is "region" or "region-cover" && p.Count > 0))
            {
                targets.Add(new { type = "region", region.Id, region.Name, shadow, viewerMissing,
                    cover = ImageProxyHelper.ToProxyUrl(region.CoverImageUrl), entries });
            }
            foreach (var place in ItineraryPresentation.OrderPlaces(region.Places))
                targets.Add(new { type = "place", place.Id, place.Name, place.RegionId, place.IconName, place.MarkerColor,
                    entries = Entries(place, "place") });
            foreach (var area in region.Areas.OrderBy(a => a.DisplayOrder).ThenBy(a => a.Id))
                targets.Add(new { type = "area", area.Id, area.Name, area.RegionId, viewerMissing,
                    entries = Entries(area, "area") });
        }
        foreach (var segment in trip.Segments.OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id))
        {
            token.ThrowIfCancellationRequested();
            var journey = ViewerSegmentJourneyResolver.Resolve(segment, tripId, waypointsLoaded: true);
            targets.Add(new
            {
                type = "segment", segment.Id, name = segment.Title, segment.Mode, segment.EstimatedDistanceKm,
                minutes = segment.EstimatedDuration?.TotalMinutes,
                anchors = journey.Anchors.Select(a => a.IsPlaceholder ? null : a.DisplayName),
                entries = Entries(segment, "segment")
            });
        }
        return Ok(new { tripId, trip.TripInstanceId, title = trip.Name, targets, media });
    }

    /// <summary>Share viewer membership and journey hydration with the approved guide.</summary>
    private IQueryable<Wayfarer.Models.Trip> ScheduleGraph() => _dbContext.Trips.AsNoTracking().AsSplitQuery()
            .Include(t => t.Regions).ThenInclude(r => r.Places)
            .Include(t => t.Regions).ThenInclude(r => r.Areas)
            .Include(t => t.Segments).ThenInclude(s => s.FromPlace).ThenInclude(p => p!.Region)
            .Include(t => t.Segments).ThenInclude(s => s.ToPlace).ThenInclude(p => p!.Region)
            .Include(t => t.Segments).ThenInclude(s => s.Waypoints).ThenInclude(w => w.Place).ThenInclude(p => p.Region);

    /// <summary>Preserve ordered local identities and current TZDB diagnostics without running an assessment.</summary>
    private static ScheduleOccurrence[] Entries(IPlanningTarget target, string kind) => Entries(target.Planning, kind);

    /// <summary>Shared projection for narrow combined reads and the full viewer.</summary>
    private static ScheduleOccurrence[] Entries(PlanningAggregate? planning, string kind)
    {
        if (planning == null) return [];
        var diagnostics = PlanningValidation.Diagnostics(planning, kind).ToDictionary(d => d.EntryId);
        return planning.Entries.Select(e => ScheduleOccurrence.Read(e, diagnostics.GetValueOrDefault(e.Id))).ToArray();
    }
}
