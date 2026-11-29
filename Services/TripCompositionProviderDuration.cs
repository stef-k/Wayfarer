using System.Text.Json;
using Wayfarer.Models;

namespace Wayfarer.Services;

/// <summary>Preserves source qualification separately from the client-visible Compose and Copy graph.</summary>
internal static class TripCompositionProviderDuration
{
    /// <summary>Captures only qualified evidence from the same authorized snapshot as the reusable graph.</summary>
    internal static string? Capture(Trip source)
    {
        var entries = new List<Entry>();
        foreach (var segment in source.Segments)
        {
            if (segment.UserId != source.UserId || segment.TripId != source.Id
                || SegmentProviderDuration.QualifiedTicks(segment) is not { } ticks
                || SegmentProviderDuration.Capture(segment) is not { } material) continue;
            entries.Add(new(segment.Id, ticks, segment.ProviderRouteDigest!, material));
        }
        return entries.Count == 0 ? null : JsonSerializer.Serialize(new Evidence(source.UserId, source.Id, entries), TripCompositionSnapshot.Json);
    }

    /// <summary>Checks the exact captured geometry and private source binding before granting transfer eligibility.</summary>
    internal static void Restore(Trip source, string? json)
    {
        if (json == null) return;
        Evidence? evidence;
        try { evidence = JsonSerializer.Deserialize<Evidence>(json, TripCompositionSnapshot.Json); }
        catch (JsonException) { return; }
        if (evidence?.TripId != source.Id || string.IsNullOrEmpty(evidence.Owner) || evidence.Entries == null) return;

        foreach (var region in source.Regions)
        {
            region.UserId = evidence.Owner;
            foreach (var place in region.Places) place.UserId = evidence.Owner;
        }
        var segments = source.Segments.ToDictionary(segment => segment.Id);
        foreach (var entry in evidence.Entries.DistinctBy(entry => entry.Id))
        {
            if (!segments.TryGetValue(entry.Id, out var segment) || entry.Ticks < 0 || entry.Ticks % 10 != 0
                || entry.Material == null || entry.Binding == null) continue;
            segment.UserId = evidence.Owner;
            var captured = SegmentProviderDuration.Capture(segment)?.Digest(evidence.Owner, source.Id, segment.Id);
            if (captured != entry.Binding || !Matches(entry, evidence)) continue;
            segment.ProviderAutomaticTicks = entry.Ticks;
            segment.ProviderRouteDigest = captured;
        }
    }

    /// <summary>Fails closed on incomplete private input before enumerating binding frames.</summary>
    private static bool Matches(Entry entry, Evidence evidence)
    {
        var material = entry.Material;
        return material.Line != null && material.Mode != null
            && material.AnchorIds is { Length: >= 2 } && material.Points?.Length == material.AnchorIds.Length
            && material.ViaPositions?.Length == material.AnchorIds.Length - 2
            && material.ViaIndices?.Length == material.ViaPositions.Length
            && material.Provenance?.Length == 9
            && material.Points.All(point => point != null) && material.Provenance.All(digest => digest != null)
            && material.Digest(evidence.Owner, evidence.TripId, entry.Id) == entry.Binding;
    }

    /// <summary>Captured scope and qualified routes belonging to one server-owned source slot.</summary>
    private sealed record Evidence(string Owner, Guid TripId, List<Entry> Entries);

    /// <summary>Exact protected binding and independent ticks for one reusable source Segment.</summary>
    private sealed record Entry(Guid Id, long Ticks, string Binding, ProviderRouteBasis Material);
}
