using System.Globalization;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;

namespace Wayfarer.Services;

/// <summary>Qualifies provider totals against the exact persisted route, independently of active duration.</summary>
internal static class SegmentProviderDuration
{
    /// <summary>Rounds a protected proposal total once to the nearest PostgreSQL microsecond.</summary>
    internal static long NormalizeTicks(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new OverflowException();
        var microseconds = checked((long)Math.Round(seconds * 1_000_000d, MidpointRounding.AwayFromZero));
        return checked(microseconds * 10);
    }

    /// <summary>Returns a source total only when both persisted fields still qualify against current saved material.</summary>
    internal static long? QualifiedTicks(Segment segment) =>
        segment.ProviderAutomaticTicks is >= 0 and var ticks && ticks % 10 == 0
        && segment.ProviderRouteDigest is { } digest && digest == Capture(segment)?.Digest(segment.UserId, segment.TripId, segment.Id)
            ? ticks : null;

    /// <summary>Installs a provider total for the final route or explicitly removes its basis.</summary>
    internal static void Assign(Segment segment, long? ticks)
    {
        var digest = ticks.HasValue ? Capture(segment)?.Digest(segment.UserId, segment.TripId, segment.Id) : null;
        segment.ProviderAutomaticTicks = digest == null ? null : ticks;
        segment.ProviderRouteDigest = digest;
    }

    /// <summary>Rebinds only an exactly equivalent route under the approved anchor identity map.</summary>
    internal static void Transfer(Segment source, Segment destination, IReadOnlyDictionary<Guid, Guid>? anchorMap = null)
    {
        var ticks = QualifiedTicks(source);
        if (!ticks.HasValue || Capture(source) is not { } before || Capture(destination) is not { } after) return;
        var mapped = before.AnchorIds.Select(id => anchorMap == null ? id : anchorMap.GetValueOrDefault(id));
        if (before.Line != after.Line || before.Mode != after.Mode || before.Profile != after.Profile
            || !mapped.SequenceEqual(after.AnchorIds) || !before.Points.SequenceEqual(after.Points)
            || !before.ViaPositions.SequenceEqual(after.ViaPositions) || !before.ViaIndices.SequenceEqual(after.ViaIndices)
            || !before.Provenance.SequenceEqual(after.Provenance)) return;
        Assign(destination, ticks);
    }

    /// <summary>Removes the two stored fields together when the accepted route no longer owns the estimate.</summary>
    internal static void Clear(Segment segment) => Assign(segment, null);

    /// <summary>Checks persisted provider rights, route geometry and the complete owned anchor chain before binding.</summary>
    internal static ProviderRouteBasis? Capture(Segment segment)
    {
        if (SegmentRouteProvenance.Capture(segment) is not { } provenance || !provenance.IsQualifiedProvider()
            || segment.RouteGeometry is not { } line || !SegmentRouteReconciler.IsValidSavedLine(line)) return null;
        try { provenance.Validate(segment); }
        catch (InvalidOperationException) { return null; }

        var vias = segment.Waypoints.OrderBy(row => row.Position).ToArray();
        var anchors = new[] { segment.FromPlace }.Concat(vias.Select(row => row.Place)).Append(segment.ToPlace).ToArray();
        if (anchors.Any(place => !IsOwnedLocated(segment, place))) return null;
        var identities = new[] { segment.FromPlaceId }.Concat(vias.Select(row => (Guid?)row.PlaceId)).Append(segment.ToPlaceId);
        if (!identities.SequenceEqual(anchors.Select(place => (Guid?)place!.Id))) return null;
        if (SegmentRouteReconciler.ValidateProjectedAggregate(segment).Count != 0) return null;

        var points = anchors.Select(place => SegmentReceiptEffects.GeometryDigest(place!.Location)!).ToArray();
        return new(SegmentReceiptEffects.GeometryDigest(line)!, segment.Mode, segment.TransportProfileId,
            anchors.Select(place => place!.Id).ToArray(), points, vias.Select(row => row.Position).ToArray(),
            vias.Select(row => row.RouteVertexIndex).ToArray(), TripStructureSegmentEffects.Provenance(segment, SegmentReceiptEffects.Text).Values.ToArray());
    }

    /// <summary>Checks anchor ownership without making its Region identity part of the provider binding.</summary>
    internal static bool IsOwnedLocated(Segment segment, Place? place) =>
        place?.Location is { } point && SegmentReceiptEffects.IsUsable(point) && place.UserId == segment.UserId
        && place.Region?.TripId == segment.TripId && place.Region.UserId == segment.UserId;
}

/// <summary>Exact database inputs for a provider basis, in route order.</summary>
internal sealed record ProviderRouteBasis(string Line, string Mode, Guid? Profile, Guid[] AnchorIds, string[] Points,
    int[] ViaPositions, int?[] ViaIndices, string[] Provenance)
{
    /// <summary>Frames all fields in the published binding order, including empty nullable values.</summary>
    internal string Digest(string owner, Guid tripId, Guid segmentId) => Hash(Frames(owner, tripId, segmentId).Select(Utf8).ToArray());

    /// <summary>Enumerates the fixed scope, route and provenance frames in their receipt order.</summary>
    private IEnumerable<string> Frames(string owner, Guid tripId, Guid segmentId)
    {
        yield return "trip-segment-provider-duration-basis-1";
        yield return owner;
        yield return tripId.ToString("D");
        yield return segmentId.ToString("D");
        yield return Line;
        yield return Mode;
        yield return Profile?.ToString("D") ?? "";
        yield return ViaPositions.Length.ToString(CultureInfo.InvariantCulture);
        for (var index = 0; index < AnchorIds.Length; index++)
        {
            yield return AnchorIds[index].ToString("D");
            yield return Points[index];
            if (index == 0 || index == AnchorIds.Length - 1) continue;
            yield return ViaPositions[index - 1].ToString(CultureInfo.InvariantCulture);
            yield return ViaIndices[index - 1]?.ToString(CultureInfo.InvariantCulture) ?? "";
        }
        foreach (var digest in Provenance) yield return digest;
    }
}
