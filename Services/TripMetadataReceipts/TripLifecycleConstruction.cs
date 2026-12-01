using System.Text.Json;
using Wayfarer.Models;
using Wayfarer.Models.Planning;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Strict construction intent and mappings projected from its saved destination.</summary>
internal sealed record TripLifecycleConstruction(Guid SourceA, Guid? SourceB, string? Name, string? ChangeNote, bool KeepPlanning)
{
    /// <summary>Requires the new marker, exact construction members and the correct ordered source pair.</summary>
    internal static TripLifecycleConstruction Read(byte[] body, bool start)
    {
        var root = TripLifecycleWire.ReadObject(body, "receiptContract", "sourceA", "sourceB", "name", "changeNote", "keepOwnBasePlanning");
        if (TripLifecycleWire.ReadString(root, "receiptContract") != TripLifecycleWire.Contract)
            throw TripLifecycleWire.Invalid();
        var sourceA = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(root, "sourceA"));
        var second = TripLifecycleWire.ReadOptionalString(root, "sourceB");
        if (start != (second != null)) throw TripLifecycleWire.Invalid();
        Guid? sourceB = second == null ? null : TripLifecycleWire.ScopeId(second);
        var keep = !root.TryGetProperty("keepOwnBasePlanning", out var planning) || planning.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw TripLifecycleWire.Invalid()
        };
        var name = TripLifecycleWire.ReadOptionalString(root, "name");
        var changeNote = TripLifecycleWire.ReadOptionalString(root, "changeNote");
        if (name?.Contains('\0') == true || changeNote?.Contains('\0') == true) throw TripLifecycleWire.Invalid();
        return new(sourceA, sourceB, name, changeNote, keep);
    }

    /// <summary>Retains the allocated identifiers and bounded graph effects from this transaction.</summary>
    internal static TripLifecycleResult Project(Trip source, Trip saved, TripOrigin? origin, Guid? composition,
        IReadOnlyList<TripCompositionMapping> mappings, bool mediaOmitted, bool keepPlanning, bool web)
    {
        var result = new Dictionary<string, object?>
        {
            ["format"] = 1, ["outcome"] = composition.HasValue ? "compositionStarted" : origin == null ? "cloned" : "versionCreated",
            ["tripId"] = saved.Id, ["updatedAtUtc"] = saved.UpdatedAt, ["mediaOmitted"] = mediaOmitted,
            ["continuation"] = web ? composition.HasValue ? "workspace" : "edit" : "none",
            ["keepOwnBasePlanning"] = keepPlanning, ["creditsDigest"] = TripMetadataResultDigests.For("credits", saved)
        };
        if (origin != null)
        {
            result.Add("originId", origin.Id);
            if (origin.ChangeNote != null)
                result.Add("changeNoteDigest", TripMetadataIdentity.FieldDigest("changeNote", origin.ChangeNote));
        }
        if (composition.HasValue)
        {
            result.Add("compositionId", composition);
            result.Add("status", "inProgress");
        }
        var fallback = saved.Regions.SingleOrDefault(r => r.Name == "Unassigned Places");
        if (fallback != null) result.Add("fallbackRegionId", fallback.Id);

        var sourceMembers = Members(source);
        var savedMembers = Members(saved);
        string[] kinds = ["trip", "region", "place", "area", "segment"];
        var ordered = mappings.OrderBy(m => Array.IndexOf(kinds, m.Kind))
            .ThenBy(m => m.SourceId.ToString("D"), StringComparer.Ordinal);
        var effects = new List<object>();
        foreach (var mapping in ordered)
        {
            var before = sourceMembers[(mapping.Kind, mapping.SourceId)];
            var after = savedMembers[(mapping.Kind, mapping.DestinationId)];
            effects.Add(new
            {
                mapping.Kind, mapping.Source, mapping.SourceId, mapping.DestinationId, mapping.Decision,
                after.ParentId, after.Order, planning = origin == null ? null : PlanningEffect(before.Planning, after.Planning),
                route = after.Value is Segment segment ? SegmentReceiptEffects.Project(segment) : null
            });
        }
        effects.AddRange(saved.Tags.OrderBy(tag => tag.Id).Select(tag => new { kind = "tag", id = tag.Id, effect = "joined" }));
        return new(true, result, effects);
    }

    /// <summary>Indexes the typed hierarchy without relying on UUID uniqueness across tables.</summary>
    private static Dictionary<(string Kind, Guid Id), Member> Members(Trip trip)
    {
        var members = new Dictionary<(string, Guid), Member> { [("trip", trip.Id)] = new(trip, null, null) };
        foreach (var region in trip.Regions)
        {
            members.Add(("region", region.Id), new(region, trip.Id, region.DisplayOrder));
            foreach (var place in region.Places) members.Add(("place", place.Id), new(place, region.Id, place.DisplayOrder));
            foreach (var area in region.Areas) members.Add(("area", area.Id), new(area, region.Id, area.DisplayOrder));
        }
        foreach (var segment in trip.Segments) members.Add(("segment", segment.Id), new(segment, trip.Id, segment.DisplayOrder));
        return members;
    }

    /// <summary>Reports allocated owned keys and canonical comparison values without retaining authored plans.</summary>
    private static object? PlanningEffect(PlanningAggregate? before, PlanningAggregate? after) => before == null && after == null
        ? null : new
        {
            beforeDigest = TripMetadataIdentity.FieldDigest("planning", before == null ? null : PlanningCodec.Write(before)),
            afterDigest = TripMetadataIdentity.FieldDigest("planning", after == null ? null : PlanningCodec.Write(after)),
            entries = after?.Entries.Select((entry, position) => new { position, sourceId = before?.Entries[position].Id, destinationId = entry.Id }).ToArray()
        };

    /// <summary>Pairs entity content with its persisted hierarchy and position for receipt projection.</summary>
    private sealed record Member(IPlanningTarget Value, Guid? ParentId, int? Order)
    {
        internal PlanningAggregate? Planning => Value.Planning;
    }
}
