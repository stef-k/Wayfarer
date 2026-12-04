using Wayfarer.Util;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Services;

namespace Wayfarer.Parsers;

/// <summary>Serializes complete portable native v5 content, with private planning included only on explicit owner opt-in.</summary>
public static class TripWayfarerKmlExporter
{
    private static readonly XNamespace Kml = "http://www.opengis.net/kml/2.2";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Emits portable cover URLs and the active measurement set. Rejects malformed geometry, identities or numbers.</summary>
    public static string BuildKml(Trip trip, bool includePrivatePlanning = false)
    {
        ArgumentNullException.ThrowIfNull(trip);
        ValidateAggregate(trip);

        var document = new XElement(Kml + "Document", new XElement(Kml + "name", trip.Name));
        AddData(document,
            ("WayfarerSchemaVersion", "5"),
            ("TripId", GuidText(trip.Id)),
            ("UpdatedAt", trip.UpdatedAt.ToString("O", Invariant)),
            ("CoverImageUrl", ImageProxyHelper.PortableCover(trip.CoverImageUrl)),
            ("NotesHtml", RichNotes.Normalize(trip.Notes)),
            ("CenterLat", Number(trip.CenterLat)),
            ("CenterLon", Number(trip.CenterLon)),
            ("Zoom", Number(trip.Zoom)),
            ("Tags", string.Join(',', trip.Tags.OrderBy(tag => tag.Name).Select(tag => tag.Slug))));
        AddData(document, ("ContentReuse", TripCreditCodec.Policy(trip.ContributionPolicy) ?? ""),
            ("Credits", TripCreditCodec.Write(trip.Credits)));
        AddPlanning(document, trip, "trip", includePrivatePlanning);
        document.Add(trip.Regions.SelectMany(region => region.Places)
            .Select(place => (place.IconName, place.MarkerColor)).Distinct()
            .Select(icon => new XElement(Kml + "Style", new XAttribute("id", $"wf_{icon.IconName}_{icon.MarkerColor}"),
                new XElement(Kml + "IconStyle", new XElement(Kml + "Icon",
                    new XElement(Kml + "href", $"/icons/wayfarer-map-icons/dist/png/marker/{icon.MarkerColor}/{icon.IconName}.png"))))));

        foreach (var region in trip.Regions.OrderBy(region => region.DisplayOrder).ThenBy(region => region.Id))
            document.Add(BuildRegion(region, trip.Id, includePrivatePlanning));

        if (trip.Segments.Count > 0)
        {
            var folder = new XElement(Kml + "Folder", new XElement(Kml + "name", "Segments"));
            foreach (var segment in trip.Segments.OrderBy(segment => segment.DisplayOrder).ThenBy(segment => segment.Id))
                folder.Add(BuildSegment(segment, trip.Id, includePrivatePlanning));
            document.Add(folder);
        }

        var result = new XDocument(new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(Kml + "kml", document)).ToString();
        if (result.Length > WayfarerKmlParser.MaximumDocumentCharacters)
            throw new InvalidOperationException("The complete native export exceeds the supported file limit.");
        return result;
    }

    /// <summary>Preserves eligible Region covers and emits children in their established visible per-type order.</summary>
    private static XElement BuildRegion(Region region, Guid tripId, bool includePrivatePlanning)
    {
        var folder = new XElement(Kml + "Folder", new XElement(Kml + "name", region.Name));
        AddData(folder,
            ("RegionId", GuidText(region.Id)), ("TripId", GuidText(tripId)),
            ("DisplayOrder", Number(region.DisplayOrder)), ("NotesHtml", RichNotes.Normalize(region.Notes)),
            ("CenterLat", Number(region.Center?.Y)), ("CenterLon", Number(region.Center?.X)),
            ("CoverImageUrl", ImageProxyHelper.PortableCover(region.CoverImageUrl)));
        AddPlanning(folder, region, "region", includePrivatePlanning);
        foreach (var place in region.Places.OrderBy(place => place.DisplayOrder.HasValue ? 0 : 1).ThenBy(place => place.DisplayOrder).ThenBy(place => place.Id))
            folder.Add(BuildPlace(place, region.Id, includePrivatePlanning));
        foreach (var area in region.Areas.OrderBy(area => area.DisplayOrder).ThenBy(area => area.Name).ThenBy(area => area.Id))
            folder.Add(BuildArea(area, region.Id, includePrivatePlanning));
        return folder;
    }

    private static XElement BuildPlace(Place place, Guid regionId, bool includePrivatePlanning)
    {
        var placemark = new XElement(Kml + "Placemark", new XElement(Kml + "name", place.Name),
            new XElement(Kml + "styleUrl", $"#wf_{place.IconName}_{place.MarkerColor}"));
        AddData(placemark,
            ("PlaceId", GuidText(place.Id)), ("RegionId", GuidText(regionId)),
            ("DisplayOrder", Number(place.DisplayOrder)), ("NotesHtml", RichNotes.Normalize(place.Notes)),
            ("IconName", place.IconName), ("MarkerColor", place.MarkerColor),
            ("Address", place.Address), ("ResolvedFeatureName", place.ResolvedFeatureName ?? ""),
            ("ResolvedFeatureType", place.ResolvedFeatureType ?? ""),
            ("AddressEnrichmentProvider", place.AddressEnrichmentProvider ?? ""),
            ("AddressEnrichmentStorageMode", place.AddressEnrichmentStorageMode ?? ""),
            ("AddressEnrichedAt", place.AddressEnrichedAt?.ToUniversalTime().ToString("O") ?? ""));
        AddPlanning(placemark, place, "place", includePrivatePlanning);
        if (place.Location is not null)
            placemark.Add(new XElement(Kml + "Point", new XElement(Kml + "coordinates", CoordinateText(place.Location.Coordinate))));
        return placemark;
    }

    /// <summary>Preserves each Area ring as its own standard KML boundary without changing native metadata.</summary>
    private static XElement BuildArea(Area area, Guid regionId, bool includePrivatePlanning)
    {
        var placemark = new XElement(Kml + "Placemark", new XElement(Kml + "name", area.Name));
        AddData(placemark,
            ("AreaId", GuidText(area.Id)), ("RegionId", GuidText(regionId)),
            ("DisplayOrder", Number(area.DisplayOrder)), ("FillHex", area.FillHex),
            ("NotesHtml", RichNotes.Normalize(area.Notes)));
        AddPlanning(placemark, area, "area", includePrivatePlanning);
        if (area.Geometry is Polygon polygon)
            placemark.Add(new XElement(Kml + "Polygon", KmlPolygonGeometry.WriteBoundaries(polygon)));
        return placemark;
    }

    /// <summary>Writes the active double, exact duration ticks and existing credential-free route provenance.</summary>
    private static XElement BuildSegment(Segment segment, Guid tripId, bool includePrivatePlanning)
    {
        var waypoints = segment.Waypoints.OrderBy(waypoint => waypoint.Position).ToArray();
        var hasCustomRoute = segment.RouteGeometry is not null;
        var line = segment.RouteGeometry ?? BuildFallback(segment, waypoints);
        var placemark = new XElement(Kml + "Placemark", new XElement(Kml + "name", segment.Title ?? segment.Mode));
        AddData(placemark,
            ("SegmentId", GuidText(segment.Id)), ("FromPlaceId", GuidText(segment.FromPlaceId)),
            ("ToPlaceId", GuidText(segment.ToPlaceId)), ("Mode", segment.Mode),
            ("TransportProfileKey", segment.TransportProfile?.Key ?? ""),
            ("DistanceKm", segment.EstimatedDistanceKm?.ToString("R", Invariant) ?? ""),
            ("DurationTicks", Number(segment.EstimatedDuration?.Ticks)),
            ("DurationSource", segment.EstimatedDurationSource.ToString()),
            ("DisplayOrder", Number(segment.DisplayOrder)), ("NotesHtml", RichNotes.Normalize(segment.Notes)),
            ("HasCustomRoute", hasCustomRoute ? "true" : "false"),
            ("WaypointPlaceIds", string.Join(',', waypoints.Select(waypoint => GuidText(waypoint.PlaceId)))),
            ("WaypointRouteVertexIndices", string.Join(',', waypoints.Select(waypoint => waypoint.RouteVertexIndex?.ToString(Invariant) ?? "null"))));
        AddData(placemark, ("TripId", GuidText(tripId)), ("Title", TripCreditCodec.Title(segment.Title) ?? ""));
        AddData(placemark, ("RouteProvenance", SegmentRouteProvenance.Capture(segment) is { } provenance
            ? JsonSerializer.Serialize(provenance) : ""));
        AddPlanning(placemark, segment, "segment", includePrivatePlanning);
        if (line is not null)
            placemark.Add(new XElement(Kml + "LineString", new XElement(Kml + "tessellate", "1"),
                new XElement(Kml + "coordinates", string.Join(' ', line.Coordinates.Select(CoordinateText)))));
        return placemark;
    }

    private static LineString? BuildFallback(Segment segment, IReadOnlyList<SegmentWaypoint> waypoints)
    {
        var places = new[] { segment.FromPlace }.Concat(waypoints.Select(waypoint => waypoint.Place)).Append(segment.ToPlace).ToArray();
        if (places.Any(place => place?.Location is null)) return null;
        return new LineString(places.Select(place => new Coordinate(place!.Location!.X, place.Location.Y)).ToArray()) { SRID = 4326 };
    }

    /// <summary>Checks complete ownership/geometry state and valid saved values without recalculating them.</summary>
    private static void ValidateAggregate(Trip trip)
    {
        var regionIds = new HashSet<Guid>();
        var placeIds = new HashSet<Guid>();
        foreach (var region in trip.Regions)
        {
            if (!regionIds.Add(region.Id) || region.TripId != Guid.Empty && region.TripId != trip.Id)
                throw new InvalidOperationException("The Trip contains malformed Region identity state.");
            foreach (var place in region.Places)
                if (!placeIds.Add(place.Id) || place.RegionId != Guid.Empty && place.RegionId != region.Id)
                    throw new InvalidOperationException("The Trip contains malformed Place identity state.");
            if (region.Areas.Any(area => area.Id == Guid.Empty || area.RegionId != Guid.Empty && area.RegionId != region.Id
                || area.Geometry is not { SRID: 4326, IsValid: true }))
                throw new InvalidOperationException("The Trip contains malformed Area state.");
        }
        var segmentIds = new HashSet<Guid>();
        foreach (var segment in trip.Segments)
        {
            if (!segmentIds.Add(segment.Id) || segment.TripId != trip.Id)
                throw new InvalidOperationException("The Trip contains malformed Segment identity state.");
            var errors = SegmentRouteReconciler.ValidateProjectedAggregate(segment);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
            if (segment.TransportProfileId.HasValue && segment.TransportProfile is null)
                throw new InvalidOperationException("The Segment transport profile was not loaded.");
            if (segment.TransportProfile is { } profile
                && (profile.Key != TransportProfile.NormalizeKey(profile.Key)
                    || TransportProfile.NormalizeKey(segment.Mode) != profile.Key))
                throw new InvalidOperationException("Segment mode and transport profile key do not match.");
            SegmentMeasurementState.Validate(segment);
        }
    }

    /// <summary>Encodes trusted saved values without losing historical zone choices or optional qualifiers.</summary>
    private static void AddPlanning(XElement owner, IPlanningTarget target, string kind, bool include)
    {
        if (!include || target.Planning is not { } value) return;
        PlanningValidation.Validate(value, kind, value);
        var json = PlanningCodec.Write(value);
        if (json.Length > WayfarerKmlParser.MaximumPlanningCharacters)
            throw new InvalidOperationException("The complete planning aggregate exceeds the supported limit.");
        AddData(owner, ("Planning", json));
    }

    /// <summary>Absent optional text stays null; present empty text remains an explicit empty value in native v5.</summary>
    private static void AddData(XElement owner, params (string Name, string? Value)[] values) =>
        owner.Add(new XElement(Kml + "ExtendedData", values.Where(value => value.Value != null).Select(value =>
            new XElement(Kml + "Data", new XAttribute("name", value.Name), new XElement(Kml + "value", value.Value)))));

    private static string GuidText(Guid value) => value.ToString("D", Invariant).ToLowerInvariant();
    private static string GuidText(Guid? value) => value.HasValue ? GuidText(value.Value) : "";
    private static string Number(IFormattable? value) => value?.ToString(null, Invariant) ?? "";
    private static string CoordinateText(Coordinate coordinate) =>
        $"{coordinate.X.ToString("R", Invariant)},{coordinate.Y.ToString("R", Invariant)},0";
}
