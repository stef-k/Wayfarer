using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Planning;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Collects the comparison or live Copy result from the actual saved destination under its outer locks.</summary>
internal sealed class TripLifecycleSelection(ApplicationDbContext db, Guid? sourceId, string side, IReadOnlyList<TripCompositionItem> items)
{
    private Trip? before;
    private TripCompositionMapping[] originalMappings = [];
    private Link[] visits = [];
    private Link[] candidates = [];

    /// <summary>The bounded projection is populated only after all tentative saves and reconciliation.</summary>
    internal TripLifecycleResult? Result { get; private set; }

    /// <summary>Freezes previous mappings and any visit associations that a selected deletion can affect.</summary>
    internal async Task CaptureAsync(Trip destination, IReadOnlyList<TripCompositionMapping> mappings, CancellationToken token)
    {
        before = destination;
        originalMappings = mappings.ToArray();
        if (!items.Any(item => item.Decision == "remove" && item.Kind is "place" or "region")) return;
        var placeIds = destination.Regions.SelectMany(region => region.Places).Select(place => place.Id).ToArray();
        visits = await db.Database.SqlQuery<Link>($"""
            SELECT "Id", "PlaceId" FROM public."PlaceVisitEvents" WHERE "PlaceId" = ANY({placeIds})
            ORDER BY "Id" FOR UPDATE
            """).ToArrayAsync(token);
        candidates = await db.Database.SqlQuery<Link>($"""
            SELECT "Id", "PlaceId" FROM public."PlaceVisitCandidates" WHERE "PlaceId" = ANY({placeIds})
            ORDER BY "Id" FOR UPDATE
            """).ToArrayAsync(token);
    }

    /// <summary>Records actual graph, mapping, catalogue and association effects without retaining authored content.</summary>
    internal async Task CompleteAsync(Trip after, TripCompositionApplied applied, IReadOnlyList<Guid> newTags, CancellationToken token)
    {
        var prior = before ?? throw new InvalidOperationException("The selected graph's original was not captured.");
        var graph = GraphChanges(prior, after);
        var effects = DecisionChanges(applied.Mappings).Concat(graph).ToList();
        var added = after.Tags.Select(tag => tag.Id).Except(prior.Tags.Select(tag => tag.Id)).Order().ToArray();
        var removed = prior.Tags.Select(tag => tag.Id).Except(after.Tags.Select(tag => tag.Id)).Order().ToArray();
        if (added.Length + removed.Length + newTags.Count != 0)
            effects.Add(new { kind = "tagMembership", addedJoins = added, removedJoins = removed, createdCatalogue = newTags.Distinct().Order().ToArray() });
        var previousCredits = TripMetadataResultDigests.For("credits", prior);
        var currentCredits = TripMetadataResultDigests.For("credits", after);
        if (previousCredits != currentCredits)
            effects.Add(new { kind = "credits", beforeDigest = previousCredits, afterDigest = currentCredits });

        await RecordAssociationsAsync(effects, token);
        var result = new Dictionary<string, object?>
        {
            ["format"] = 1, ["outcome"] = sourceId.HasValue ? "copied" : "compositionApplied",
            ["tripId"] = after.Id, ["updatedAtUtc"] = after.UpdatedAt, ["continuation"] = "none", ["mediaOmitted"] = applied.MediaOmitted
        };
        if (sourceId.HasValue) result.Add("sourceTripId", sourceId);
        else result.Add("compositionId", applied.CompositionId);
        if (after.Regions.SingleOrDefault(r => r.Name == "Unassigned Places") is { } fallback
            && prior.Regions.All(region => region.Id != fallback.Id)) result.Add("fallbackRegionId", fallback.Id);
        var appliedEffect = graph.Count != 0 || applied.PublicChanged || previousCredits != currentCredits || newTags.Count != 0
            || !sourceId.HasValue && !originalMappings.SequenceEqual(applied.Mappings);
        Result = new(appliedEffect, result, effects);
    }

    /// <summary>Includes each acted decision and every changed, superseded or disappearing mapping.</summary>
    private IEnumerable<object> DecisionChanges(IReadOnlyList<TripCompositionMapping> mappings)
    {
        var acted = items.SelectMany(item => new[] { item }.Concat(item.Children ?? []))
            .Select(item => (item.Kind, item.SourceId)).ToHashSet();
        var previous = originalMappings.ToDictionary(Key);
        var current = mappings.ToDictionary(Key);
        foreach (var key in previous.Keys.Union(current.Keys).Order())
        {
            var old = previous.GetValueOrDefault(key);
            var next = current.GetValueOrDefault(key);
            var selected = key.Source == side && acted.Contains((key.Kind, key.SourceId));
            if (old == next && !selected) continue;
            yield return new
            {
                kind = "decision", side = key.Source, targetKind = key.Kind, key.SourceId, key.DestinationId,
                oldDecision = old?.Decision, newDecision = next?.Decision, acted = selected
            };
        }
    }

    /// <summary>Compares persisted identities, scalar fingerprints, both sides of route changes and sibling order.</summary>
    private static List<object> GraphChanges(Trip prior, Trip after)
    {
        var old = Nodes(prior);
        var saved = Nodes(after);
        var effects = new List<object>();
        var reordered = new HashSet<(string Kind, Guid? Parent)>();
        foreach (var key in old.Keys.Union(saved.Keys).Order())
        {
            var before = old.GetValueOrDefault(key);
            var now = saved.GetValueOrDefault(key);
            var fieldChanges = FieldChanges(before, now);
            var route = now?.Content is Segment segment ? SegmentReceiptEffects.Project(segment) : null;
            var originalRoute = before?.Content is Segment former ? SegmentReceiptEffects.Project(former) : null;
            var routeChanged = !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(route), JsonSerializer.SerializeToElement(originalRoute));
            if (before != null && now != null && before.Parent == now.Parent && before.Order == now.Order
                && fieldChanges.Length == 0 && !routeChanged) continue;
            if (before?.Parent != now?.Parent || before?.Order != now?.Order)
            {
                if (before != null) reordered.Add((key.Kind, before.Parent));
                if (now != null) reordered.Add((key.Kind, now.Parent));
            }
            effects.Add(new
            {
                kind = key.Kind, key.Id, effect = before == null ? "created" : now == null ? "removed" : "changed",
                oldParentId = before?.Parent, parentId = now?.Parent, oldOrder = before?.Order, order = now?.Order,
                fields = fieldChanges, oldRoute = routeChanged ? originalRoute : null, route = routeChanged ? route : null,
                oldPlanningKeys = (before?.Content as IPlanningTarget)?.Planning?.Entries.Select(entry => entry.Id).ToArray(),
                planningKeys = (now?.Content as IPlanningTarget)?.Planning?.Entries.Select(entry => entry.Id).ToArray()
            });
        }
        foreach (var group in reordered.Order())
        {
            var members = saved.Where(row => row.Key.Kind == group.Kind && row.Value.Parent == group.Parent)
                .OrderBy(row => row.Value.Order == null).ThenBy(row => row.Value.Order)
                .ThenBy(row => row.Value.Content is Area area ? area.Name : "", StringComparer.Ordinal).ThenBy(row => row.Key.Id);
            effects.AddRange(members.Select((row, position) => new
            {
                kind = "siblingOrder", targetKind = group.Kind, parentId = group.Parent,
                row.Key.Id, row.Value.Order, position
            }));
        }
        return effects;
    }

    /// <summary>Reports only real field differences and fingerprints canonical private values.</summary>
    private static object[] FieldChanges(Node? before, Node? after)
    {
        var fields = before?.Fields ?? after?.Fields ?? [];
        return fields.Select(field =>
        {
            var old = before == null ? null : FieldDigest(before.Content, field);
            var current = after == null ? null : FieldDigest(after.Content, field);
            return new { field, beforeDigest = old, afterDigest = current };
        }).Where(field => field.beforeDigest != field.afterDigest).ToArray<object>();
    }

    /// <summary>Reuses the owner's canonical comparisons, including explicit null.</summary>
    private static string FieldDigest(object content, string key) =>
        TripMetadataIdentity.FieldDigest(key, TripCompositionFieldValues.Element(TripCompositionFieldValues.Current(content, key)).GetRawText());

    /// <summary>Indexes actual graph nodes by kind and records their persisted hierarchy.</summary>
    private static Dictionary<(string Kind, Guid Id), Node> Nodes(Trip trip)
    {
        var result = new Dictionary<(string, Guid), Node>
        {
            [("trip", trip.Id)] = new(trip, null, null, ["name", "notes", "cover", "viewport", "planning"])
        };
        foreach (var region in trip.Regions)
        {
            result.Add(("region", region.Id), new(region, trip.Id, region.DisplayOrder, ["name", "notes", "cover", "center", "planning"]));
            foreach (var place in region.Places)
                result.Add(("place", place.Id), new(place, region.Id, place.DisplayOrder, ["name", "notes", "iconName", "markerColor", "address", "location", "planning"]));
            foreach (var area in region.Areas)
                result.Add(("area", area.Id), new(area, region.Id, area.DisplayOrder, ["name", "notes", "fillHex", "geometry", "planning"]));
        }
        foreach (var segment in trip.Segments)
            result.Add(("segment", segment.Id), new(segment, trip.Id, segment.DisplayOrder, ["title", "notes", "planning"]));
        return result;
    }

    /// <summary>Confirms the recorded links actually disappeared rather than relying on a membership inference alone.</summary>
    private async Task RecordAssociationsAsync(List<object> effects, CancellationToken token)
    {
        var visitIds = visits.Select(link => link.Id).ToArray();
        var candidateIds = candidates.Select(link => link.Id).ToArray();
        if (visitIds.Length != 0)
        {
            var unlinked = await db.PlaceVisitEvents.Where(row => visitIds.Contains(row.Id) && row.PlaceId == null)
                .Select(row => row.Id).ToArrayAsync(token);
            AddAssociation("visitUnlinks", visits.Where(link => unlinked.Contains(link.Id)), effects);
        }
        if (candidateIds.Length != 0)
        {
            var retained = await db.PlaceVisitCandidates.Where(row => candidateIds.Contains(row.Id)).Select(row => row.Id).ToArrayAsync(token);
            AddAssociation("candidateDeletes", candidates.Where(link => !retained.Contains(link.Id)), effects);
        }
    }

    /// <summary>Retains typed association count and fingerprint only.</summary>
    private static void AddAssociation(string kind, IEnumerable<Link> links, List<object> effects)
    {
        var keys = links.Select(link => $"{link.Id:D}/{link.PlaceId:D}").Order(StringComparer.Ordinal).ToArray();
        if (keys.Length > 0) effects.Add(new { kind, count = keys.Length, digest = TripMetadataIdentity.Hash([
            TripLifecycleWire.Text("trip-lifecycle-association-1"), TripLifecycleWire.Text(kind), .. keys.Select(TripLifecycleWire.Text)]) });
    }

    /// <summary>Keys mappings by their exact side, type and two identities.</summary>
    private static (string Source, string Kind, Guid SourceId, Guid DestinationId) Key(TripCompositionMapping mapping) =>
        (mapping.Source, mapping.Kind, mapping.SourceId, mapping.DestinationId);

    /// <summary>One protected destination node with a fixed comparison registry.</summary>
    private sealed record Node(object Content, Guid? Parent, int? Order, string[] Fields);

    /// <summary>Private association identities used to prove an actual unlink or cascade.</summary>
    private sealed record Link(Guid Id, Guid PlaceId);
}
