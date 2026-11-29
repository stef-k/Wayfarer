using Wayfarer.Models;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Projects protected Segment originals from the already coherent owner graph.</summary>
internal static class SegmentOwnerOriginals
{
    /// <summary>Includes every stored order position, Place comparison and deletion material token.</summary>
    internal static object Web(Trip trip, SegmentReceiptTokens tokens) => new
    {
        segmentOrder = SegmentReceiptEffects.Order(trip.Segments),
        anchors = trip.Regions.SelectMany(region => region.Places).OrderBy(place => place.Id).Select(SegmentReceiptEffects.Anchor).ToArray(),
        materialTokens = trip.Segments.ToDictionary(segment => segment.Id, tokens.Material)
    };
}
