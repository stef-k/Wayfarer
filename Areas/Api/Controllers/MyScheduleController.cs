using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Models.ViewModels;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripEditorController
{
    /// <summary>Empty selection means all. Null month bounds request the searchable inventory.</summary>
    public sealed record ScheduleScope(Guid[] Trips, string? First, string? Last)
    {
        /// <summary>Keep loose rows and a conservative month envelope. The shared calendar decides exact membership.</summary>
        internal bool Includes(ScheduleOccurrence occurrence)
        {
            if (First == null || Last == null) return true;
            var timing = occurrence.Entry.When;
            var start = (timing.Value ?? timing.Start?.Value)?.Local[..7];
            var end = (timing.End?.Value ?? occurrence.DerivedEnd)?.Local[..7];
            bool Within(string? month) => string.CompareOrdinal(month, First) >= 0 && string.CompareOrdinal(month, Last) <= 0;
            return start == null && end == null || Within(start) || Within(end) ||
                occurrence.Continuous && string.CompareOrdinal(start, First) < 0 && string.CompareOrdinal(end, Last) > 0;
        }
    }

    /// <summary>Each flush continues the same MVCC snapshot. Only the terminal frame certifies coverage.</summary>
    [HttpPost("~/api/trips/planning/schedule")]
    public async Task<IActionResult> MySchedule(ScheduleScope scope, CancellationToken token)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(owner)) return Unauthorized();
        await using var snapshot = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        if (!await _dbContext.Users.AnyAsync(u => u.Id == owner && u.IsActive, token)) return Unauthorized();
        Response.ContentType = "application/x-ndjson";
        Response.Headers["X-Accel-Buffering"] = "no";
        // A transaction-local portal avoids repeated owner-wide top-N scans. Its physical order
        // is private to this stream. The shared calendar applies stable presentation order.
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE schedule_trips NO SCROLL CURSOR FOR
            SELECT "Id", "Name", "TripInstanceId" FROM public."Trips" WHERE "UserId" = {owner}
            """, token);
        var selected = scope.Trips.ToHashSet();
        while (true)
        {
            var batch = await _dbContext.Database.SqlQuery<DirectoryItem>($"FETCH FORWARD 24 FROM schedule_trips")
                .ToArrayAsync(token);
            if (batch.Length == 0) break;
            await Frame(new { trips = batch }, token);
            var ids = batch.Select(t => t.Id).Where(id => selected.Count == 0 || selected.Contains(id)).ToArray();
            if (ids.Length > 0) await StreamTargets(ids, scope, token);
        }
        await snapshot.CommitAsync(token);
        await Frame(new { complete = true }, token);
        return new EmptyResult();
    }

    /// <summary>Only IDs admitted from this snapshot reach child queries. Avoid Notes, geometry and route payloads.</summary>
    private async Task StreamTargets(Guid[] ids, ScheduleScope scope, CancellationToken token)
    {
        var db = _dbContext;
        // Only populated current uses can lead to a separate authorized Day preview.
        await Send(db.Database.SqlQuery<Gallery>($"""
            SELECT t.kind AS "Kind", t.id AS "Id", t.instance AS "Instance"
            FROM public.planning_photo_targets t JOIN public.planning_photo_uses p
              ON t.kind = p.kind AND t.id = p.target_id AND t.instance = p.instance_id
            WHERE t.trip_id = ANY({ids}) AND jsonb_array_length(p.photos) > 0
            UNION ALL
            SELECT 'trip', t."Id", t."TripInstanceId" FROM public."Trips" t
            JOIN public.trip_photo_galleries g ON g.trip_id = t."Id" AND g.instance_id = t."TripInstanceId"
              AND g.subject_id = t."UserId"
            WHERE t."Id" = ANY({ids}) AND jsonb_array_length(g.photos) > 0
            """), gallery => new { gallery }, token);

        await Send(db.Trips.Where(t => ids.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, t.Planning, t.CoverImageUrl }),
            t => Target(scope, t.Id, "trip", t.Id, t.Name, t.Planning, new { cover = ImageProxyHelper.ToProxyUrl(t.CoverImageUrl) }), token);

        await Send(db.Regions.Where(r => ids.Contains(r.TripId))
            .Select(r => new { r.TripId, r.Id, r.Name, r.DisplayOrder, r.Planning, r.CoverImageUrl,
                populated = r.Places.Any(), areas = r.Areas.Any(), notes = r.Name == "Unassigned Places" ? r.Notes : null }),
            r => {
                var shadow = ItineraryPresentation.IsShadowRegion(new Region { Name = r.Name });
                var viewerMissing = shadow && !r.populated;
                if (viewerMissing && !r.areas && r.Planning == null && string.IsNullOrWhiteSpace(r.CoverImageUrl)
                    && !HtmlHelpers.HasVisibleContent(r.notes)) return null;
                return Target(scope, r.TripId, "region", r.Id, r.Name, r.Planning,
                    new { r.DisplayOrder, shadow, viewerMissing, cover = ImageProxyHelper.ToProxyUrl(r.CoverImageUrl) });
            }, token);

        await Send(db.Places.Where(p => ids.Contains(p.Region.TripId))
            .Select(p => new { p.Region.TripId, p.Id, p.Name, p.Planning, p.DisplayOrder,
                p.RegionId, regionName = p.Region.Name, regionOrder = p.Region.DisplayOrder, p.IconName, p.MarkerColor }),
            p => Target(scope, p.TripId, "place", p.Id, p.Name, p.Planning,
                new { p.DisplayOrder, p.RegionId, p.regionName, p.regionOrder, p.IconName, p.MarkerColor }), token);

        await Send(db.Areas.Where(a => ids.Contains(a.Region.TripId))
            .Select(a => new { a.Region.TripId, a.Id, a.Name, a.Planning, a.DisplayOrder, a.RegionId,
                regionName = a.Region.Name, regionOrder = a.Region.DisplayOrder, populated = a.Region.Places.Any() }),
            a => Target(scope, a.TripId, "area", a.Id, a.Name, a.Planning,
                new { a.DisplayOrder, a.RegionId, a.regionName, a.regionOrder,
                    viewerMissing = !a.populated && ItineraryPresentation.IsShadowRegion(new Region { Name = a.regionName }) }), token);

        await Send(db.Segments.Where(s => ids.Contains(s.TripId)).Select(s => new Segment {
            Id = s.Id, TripId = s.TripId, Title = s.Title, DisplayOrder = s.DisplayOrder, Planning = s.Planning,
            Mode = s.Mode, EstimatedDistanceKm = s.EstimatedDistanceKm, EstimatedDuration = s.EstimatedDuration,
            FromPlaceId = s.FromPlaceId, ToPlaceId = s.ToPlaceId,
            FromPlace = s.FromPlace == null ? null : new Place { Id = s.FromPlace.Id, Name = s.FromPlace.Name,
                Region = new Region { TripId = s.FromPlace.Region.TripId } },
            ToPlace = s.ToPlace == null ? null : new Place { Id = s.ToPlace.Id, Name = s.ToPlace.Name,
                Region = new Region { TripId = s.ToPlace.Region.TripId } },
            Waypoints = s.Waypoints.Select(w => new SegmentWaypoint { PlaceId = w.PlaceId, Position = w.Position,
                Place = new Place { Id = w.Place.Id, Name = w.Place.Name, Region = new Region { TripId = w.Place.Region.TripId } }
            }).ToList()
        }), s => Target(scope, s.TripId, "segment", s.Id, s.Title, s.Planning,
            new { s.DisplayOrder, s.Mode, s.EstimatedDistanceKm, minutes = s.EstimatedDuration?.TotalMinutes,
                anchors = ViewerSegmentJourneyResolver.Resolve(s, s.TripId, true).Anchors.Select(a => a.IsPlaceholder ? null : a.DisplayName) }), token);
    }

    /// <summary>Owner directory identity for filtering and destination revalidation.</summary>
    private sealed record DirectoryItem(Guid Id, string Name, Guid TripInstanceId);

    /// <summary>Reference only, never provider metadata.</summary>
    private sealed record Gallery(string Kind, Guid Id, Guid Instance);

    /// <summary>Retain original entry ordinals when skipping unrelated dates.</summary>
    private static object? Target(ScheduleScope scope, Guid tripId, string type, Guid id, string? name,
        PlanningAggregate? planning, object details)
    {
        var all = Entries(planning, type);
        var entries = all.Select((item, index) => new { item, index }).Where(e => scope.Includes(e.item)).ToArray();
        return all.Length > 0 && entries.Length == 0 ? null : new { tripId, type, id, name, details, entries };
    }

    /// <summary>Stream each projection once, including empty continuations for skipped candidates.</summary>
    private async Task Send<T>(IQueryable<T> query, Func<T, object?> project, CancellationToken token)
    {
        var targets = new List<object>();
        var candidates = 0;
        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(token))
        {
            token.ThrowIfCancellationRequested();
            if (project(row) is { } target) targets.Add(target);
            if (++candidates < 32) continue;
            await Frame(new { targets }, token);
            targets.Clear();
            candidates = 0;
        }
        if (candidates > 0) await Frame(new { targets }, token);
    }

    /// <summary>Line framing permits rendering before a slow later query or detecting a truncated response.</summary>
    private async Task Frame(object value, CancellationToken token)
    {
        await JsonSerializer.SerializeAsync(Response.Body, value, PlanningCodec.Json, token);
        await Response.WriteAsync("\n", token);
        await Response.Body.FlushAsync(token);
    }
}
