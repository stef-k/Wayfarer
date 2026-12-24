using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Planning;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>One current page ordered by kind and unique target UUID. No state survives this read.</summary>
internal static class ScheduleCalendar
{
    private const int PageSize = 12;
    private const int PageBudget = 4 * 1024 * 1024;

    /// <summary>Stop at the first further match and enrich only the selected summaries.</summary>
    internal static async Task<byte[]> ReadAsync(ApplicationDbContext db, string owner, ScheduleRange range,
        CancellationToken token)
    {
        var query = ScheduleRange.Fold(range.Search?.Trim() ?? "", token);
        var skip = (range.Page - 1L) * PageSize;
        var targets = new List<ScheduleCard.Preview>();
        int? nextPage = null;
        await foreach (var card in Sources(db, owner, range, token))
        {
            token.ThrowIfCancellationRequested();
            var entries = card.Matches(range, query, token);
            if (entries == null || skip-- > 0) continue;
            if (targets.Count == PageSize)
            {
                nextPage = checked(range.Page + 1);
                break;
            }
            targets.Add(card.Project(entries));
        }
        if (targets.Count > 0) await AttachAsync(db, owner, targets, token);
        var page = new { contract = "owner-schedule-1", subjectId = owner,
            zoneRulesVersion = DateTimeZoneProviders.Tzdb.VersionId, photoHints = MobilePhotoProtocol.Contract,
            targets, nextPage = JsonSerializer.SerializeToElement(nextPage) };
        // Preserve explicit null nextPage while omitting null optional target fields.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(page, PlanningCodec.Json);
        if (bytes.Length > PageBudget) throw new InvalidDataException("Calendar page exceeds response budget.");
        return bytes;
    }

    /// <summary>Positive hints require a complete local slot read, independent of provider availability.</summary>
    private static async Task AttachAsync(ApplicationDbContext db, string owner, List<ScheduleCard.Preview> targets,
        CancellationToken token)
    {
        var slots = await PlanningPhotoContext.SlotsAsync(db, owner, targets.Select(t => t.TripId).Distinct().ToArray(),
            targets.Select(t => t.Id).ToArray(), token);
        foreach (var target in targets)
        {
            if (target.Type == "segment" || target.Type == "region" && target.Name == "Unassigned Places") continue;
            var gallery = slots[(target.Type, target.Id)];
            var cover = target.Type is "trip" or "region" && slots[(target.Type + "-cover", target.Id)].Attached;
            if (gallery.Attached || cover) target.PhotoHint = new(gallery.Instance, gallery.Attached, cover);
        }
    }

    /// <summary>Keep ownership in SQL for every kind. Only a potentially unused shadow needs a content check.</summary>
    private static async IAsyncEnumerable<ScheduleCard> Sources(ApplicationDbContext db, string owner,
        ScheduleRange range, [EnumeratorCancellation] CancellationToken token)
    {
        var ids = range.TripIds.Distinct().ToArray();
        var owned = db.Trips.Where(t => t.UserId == owner && (ids.Length == 0 || ids.Contains(t.Id)));
        var roots = owned.Select(t => t.Id);
        var loose = range.IncludeLoose;
        var trips = owned.Where(t => loose || t.Planning != null).OrderBy(t => t.Id)
            .Select(t => new { t.Id, t.TripInstanceId, t.Name, t.Planning });
        await foreach (var t in trips.AsAsyncEnumerable().WithCancellation(token))
            yield return new(t.Id, t.TripInstanceId, t.Name, "trip", t.Id, t.Name, t.Planning);

        var regions = db.Regions.Where(r => roots.Contains(r.TripId) && (loose || r.Planning != null))
            .OrderBy(r => r.Id).Select(r => new { r.TripId, r.Trip.TripInstanceId, tripName = r.Trip.Name,
                r.Id, r.Name, r.Planning, r.DisplayOrder, populated = r.Places.Any(), areas = r.Areas.Any(),
                cover = !string.IsNullOrWhiteSpace(r.CoverImageUrl),
                notes = r.Name == "Unassigned Places" && r.Planning == null && !r.Places.Any() && !r.Areas.Any()
                    ? r.Notes : null });
        await foreach (var r in regions.AsAsyncEnumerable().WithCancellation(token))
        {
            var shadow = r.Name == "Unassigned Places";
            var missing = shadow && !r.populated;
            if (missing && !r.areas && r.Planning == null && !r.cover && !HtmlHelpers.HasVisibleContent(r.notes)) continue;
            yield return new(r.TripId, r.TripInstanceId, r.tripName, "region", r.Id, r.Name, r.Planning,
                r.DisplayOrder, shadow, missing);
        }

        var places = db.Places.Where(p => roots.Contains(p.Region.TripId) && (loose || p.Planning != null))
            .OrderBy(p => p.Id).Select(p => new { p.Region.TripId, p.Region.Trip.TripInstanceId,
                tripName = p.Region.Trip.Name, p.Id, p.Name, p.Planning, p.DisplayOrder, p.RegionId,
                regionName = p.Region.Name, regionOrder = p.Region.DisplayOrder, p.IconName, p.MarkerColor });
        await foreach (var p in places.AsAsyncEnumerable().WithCancellation(token))
            yield return new(p.TripId, p.TripInstanceId, p.tripName, "place", p.Id, p.Name, p.Planning,
                p.DisplayOrder, false, false, p.RegionId, p.regionName, p.regionOrder, p.IconName, p.MarkerColor);

        var areas = db.Areas.Where(a => roots.Contains(a.Region.TripId) && (loose || a.Planning != null))
            .OrderBy(a => a.Id).Select(a => new { a.Region.TripId, a.Region.Trip.TripInstanceId,
                tripName = a.Region.Trip.Name, a.Id, a.Name, a.Planning, a.DisplayOrder, a.RegionId,
                regionName = a.Region.Name, regionOrder = a.Region.DisplayOrder, populated = a.Region.Places.Any() });
        await foreach (var a in areas.AsAsyncEnumerable().WithCancellation(token))
            yield return new(a.TripId, a.TripInstanceId, a.tripName, "area", a.Id, a.Name, a.Planning,
                a.DisplayOrder, false, !a.populated && a.regionName == "Unassigned Places", a.RegionId, a.regionName, a.regionOrder);

        var segments = db.Segments.Where(s => roots.Contains(s.TripId) && (loose || s.Planning != null)).OrderBy(s => s.Id);
        await foreach (var row in ScheduleTraversal.SegmentSources(segments).AsAsyncEnumerable().WithCancellation(token))
            yield return ScheduleCard.Journey(row.TripName, row.Instance, row.Value);
    }
}
