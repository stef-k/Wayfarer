using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Wayfarer.Models;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Util;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Projects the saved Segment and anchor comparisons without leaking authored content.</summary>
internal static class SegmentReceiptEffects
{
    /// <summary>Selects detached route, waypoint and complete anchor ownership data under the caller's snapshot.</summary>
    internal static IQueryable<Segment> WithRoute(IQueryable<Segment> segments) => segments.AsNoTracking().AsSplitQuery()
        .Include(row => row.TransportProfile)
        .Include(row => row.FromPlace).ThenInclude(place => place!.Region)
        .Include(row => row.ToPlace).ThenInclude(place => place!.Region)
        .Include(row => row.Waypoints).ThenInclude(waypoint => waypoint.Place).ThenInclude(place => place.Region);

    /// <summary>Reads database precision for the exact saved aggregate before commit.</summary>
    internal static Task<Segment> ReadAsync(ApplicationDbContext db, Guid id, CancellationToken token) =>
        WithRoute(db.Segments).SingleAsync(row => row.Id == id, token);

    /// <summary>Returns complete canonical stored order, preserving gaps and ties.</summary>
    internal static SegmentReceiptPosition[] Order(IEnumerable<Segment> segments) => segments
        .OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id)
        .Select(row => new SegmentReceiptPosition(row.Id, row.DisplayOrder)).ToArray();

    /// <summary>Returns each referenced Place once, sorted by canonical UUID.</summary>
    internal static IEnumerable<Place> Anchors(Segment segment) => new[] { segment.FromPlace, segment.ToPlace }
        .Concat(segment.Waypoints.Select(row => row.Place)).OfType<Place>().DistinctBy(place => place.Id).OrderBy(place => place.Id);

    /// <summary>Verifies exact referenced identity and owner chain without requiring usable coordinates.</summary>
    internal static bool OwnsAnchors(Segment segment) =>
        OwnsAnchor(segment, segment.FromPlaceId, segment.FromPlace) && OwnsAnchor(segment, segment.ToPlaceId, segment.ToPlace)
        && segment.Waypoints.All(row => OwnsAnchor(segment, row.PlaceId, row.Place));

    /// <summary>Checks the optional endpoint or resolved Via against the Segment's scope.</summary>
    private static bool OwnsAnchor(Segment segment, Guid? id, Place? place) =>
        id == null ? place == null : place?.Id == id && place.UserId == segment.UserId
            && place.Region?.UserId == segment.UserId && place.Region.TripId == segment.TripId;

    /// <summary>Uses a digest for unusable stored geography, distinct from genuinely absent geography.</summary>
    internal static SegmentReceiptAnchor Anchor(Place place) => new(place.Id, place.RegionId,
        JsonSerializer.SerializeToElement<object?>(place.Location switch
        {
            null => null,
            var point when IsUsable(point) => new[] { point.X, point.Y },
            var point => new { kind = "unusable", digest = GeometryDigest(point) }
        }));

    /// <summary>Tests the supported owner comparison coordinate domain.</summary>
    internal static bool IsUsable(Point point) => point is { IsEmpty: false, SRID: 4326 }
        && point.X is >= -180 and <= 180 && point.Y is >= -90 and <= 90;

    /// <summary>Uses little-endian XY EWKB with the stored SRID.</summary>
    internal static string? GeometryDigest(Geometry? geometry) => geometry == null ? null
        : "sha256:" + Convert.ToHexStringLower(SHA256.HashData(new WKBWriter(ByteOrder.LittleEndian, true).Write(geometry)));

    /// <summary>Hashes the five exact text frames for Segment effects.</summary>
    internal static string Text(string field, string? value) =>
        Hash(Utf8("trip-segment-result-1"), Utf8("segment"), Utf8(field), Utf8(value == null ? "n" : "s"), Utf8(value ?? ""));

    /// <summary>Captures selected scalar digests from exact published saved values.</summary>
    internal static Dictionary<string, string> Fields(Segment segment, bool title, bool notes)
    {
        var digests = new Dictionary<string, string>();
        if (title) digests.Add("title", Text("title", segment.Title));
        if (notes) digests.Add("notes", Text("notes", RichNotes.Normalize(segment.Notes)));
        return digests;
    }

    /// <summary>Captures every saved route, anchor, order, duration and provenance effect.</summary>
    internal static object Project(Segment segment)
    {
        var ticks = SegmentProviderDuration.QualifiedTicks(segment);
        return new
        {
            segment.Id, segment.DisplayOrder, segment.FromPlaceId, segment.ToPlaceId,
            anchors = Anchors(segment).Select(place => new { placeId = place.Id, place.RegionId, locationDigest = GeometryDigest(place.Location) }).ToArray(),
            waypoints = segment.Waypoints.OrderBy(row => row.Position).Select(row => new { row.PlaceId, row.Position, row.RouteVertexIndex }).ToArray(),
            route = new
            {
                storedDigest = GeometryDigest(segment.RouteGeometry),
                effectiveDigest = GeometryDigest(segment.RouteGeometry ?? EditorTripStateMapper.BuildEffectiveRoute(segment))
            },
            segment.Mode, segment.TransportProfileId, segment.EstimatedDistanceKm,
            estimatedDurationTicks = segment.EstimatedDuration?.Ticks.ToString(CultureInfo.InvariantCulture),
            estimatedDurationSource = segment.EstimatedDurationSource.ToString(),
            provenanceDigests = TripStructureSegmentEffects.Provenance(segment, Text),
            durationBasis = new
            {
                providerAutomaticTicks = ticks?.ToString(CultureInfo.InvariantCulture),
                providerRouteDigest = ticks.HasValue ? segment.ProviderRouteDigest : null
            }
        };
    }
}
