using Wayfarer.Models;
using Wayfarer.Util;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Projects protected Segment originals from the already coherent owner graph.</summary>
internal static class SegmentOwnerOriginals
{
    /// <summary>Includes every stored order position, Place comparison and deletion material token.</summary>
    internal static object Web(Trip trip, SegmentReceiptTokens tokens) => new
    {
        segmentOrder = SegmentReceiptEffects.Order(trip.Segments),
        anchors = trip.Regions.SelectMany(region => region.Places).OrderBy(place => place.Id).Select(SegmentReceiptEffects.Anchor).ToArray(),
        materialTokens = trip.Segments.ToDictionary(segment => segment.Id, tokens.Material),
        durations = trip.Segments.ToDictionary(segment => segment.Id, segment => SegmentDuration.Original(segment, tokens))
    };

    /// <summary>Publishes only the private scalar originals and duration state needed by the bearer adapter.</summary>
    internal static object Bearer(string subjectId, Guid tripId, Segment[] segments, SegmentReceiptTokens tokens,
        string? replacementBase)
    {
        const string contract = TripMetadataIdentity.SegmentVersion;
        var rows = segments.OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id).Select(segment => new
        {
            segment.Id, segment.Title, notes = RichNotes.Normalize(segment.Notes),
            hasPlanning = segment.Planning != null, materialToken = tokens.Material(segment),
            duration = SegmentDuration.Original(segment, tokens)
        }).ToArray();
        var segmentOrder = SegmentReceiptEffects.Order(segments);
        return replacementBase == null
            ? new { contract, subjectId, tripId, segments = rows, segmentOrder }
            : new { contract, subjectId, tripId, segments = rows, segmentOrder, replacementBase };
    }
}
