using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Parsers;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Captures typed allocation, replacement and actual FK effects at the native import owner.</summary>
internal sealed class TripLifecycleImport(ApplicationDbContext db, bool web)
{
    /// <summary>Only the Web workflow can accept destructive private photo loss.</summary>
    internal bool IsWeb => web;

    private static readonly string[] ReplacementFields = ["name", "notes", "coverImage", "center", "zoom"];
    private Trip? previous;
    private string formatClass = "generic";
    private IReadOnlyDictionary<string, string> choices = new Dictionary<string, string>();
    private readonly Dictionary<(string Kind, Guid Id), Input> identities = [];
    private readonly List<Guid> catalogue = [];
    private HashSet<(string Kind, Guid Id)>? discovered;
    private Guid[] profiles = [];
    // Segment replacement cascades every old (SegmentId, PlaceId) key, even when it is inserted again.
    private Dictionary<Guid, Guid[]> deletedWaypointPlaces = [];
    private Link[] visits = [];
    private Link[] candidates = [];

    /// <summary>Locks early-class measurement profiles before replacement child locks can be acquired.</summary>
    internal async Task LockProfilesAsync(Trip mapped, CancellationToken token)
    {
        var current = await NativeTripGraph.Query(db).SingleOrDefaultAsync(trip => trip.Id == mapped.Id && trip.UserId == mapped.UserId, token);
        if (current != null) discovered = TripCompositionService.Identities(current);
        profiles = mapped.Segments.Concat(current?.Segments ?? []).Select(row => row.TransportProfileId).OfType<Guid>()
            .Concat(mapped.Segments.Select(row => row.RouteTransportProfileId).OfType<Guid>()).Distinct().Order().ToArray();
        await SegmentRouteReconciler.LockProfilesAsync(db, profiles, token);
    }

    /// <summary>Protects the concrete old FK associations before physical child replacement.</summary>
    internal async Task BeforeReplaceAsync(Trip current, IReadOnlyDictionary<string, string> accepted, CancellationToken token)
    {
        if (discovered == null || !TripCompositionService.Identities(current).IsSubsetOf(discovered)
            || current.Segments.Select(row => row.TransportProfileId).OfType<Guid>().Except(profiles).Any())
            throw new TripMetadataMutationRejected(409, "mutation-contention", "The current import dependencies changed. Review the current Trip.");
        previous = current;
        choices = accepted;
        deletedWaypointPlaces = current.Segments.ToDictionary(segment => segment.Id,
            segment => WaypointPlaces(segment));
        var places = current.Regions.SelectMany(region => region.Places).Select(row => row.Id).ToArray();
        if (await db.Segments.AnyAsync(s => s.TripId != current.Id && (s.FromPlaceId.HasValue && places.Contains(s.FromPlaceId.Value)
            || s.ToPlaceId.HasValue && places.Contains(s.ToPlaceId.Value)), token))
            throw new TripMetadataMutationRejected(409, "mutation-dependency-stale", "A route has an unverified Trip dependency.");
        visits = await db.Database.SqlQuery<Link>($"""
            SELECT "Id", "PlaceId" FROM public."PlaceVisitEvents" WHERE "PlaceId" = ANY({places}) ORDER BY "Id" FOR UPDATE
            """).ToArrayAsync(token);
        candidates = await db.Database.SqlQuery<Link>($"""
            SELECT "Id", "PlaceId" FROM public."PlaceVisitCandidates" WHERE "PlaceId" = ANY({places}) ORDER BY "Id" FOR UPDATE
            """).ToArrayAsync(token);
    }

    /// <summary>Records the mapper's actual input-order native typed identities, with fresh allocation keys when creating.</summary>
    internal void MappedNative(WayfarerKmlDocument source, Trip mapped)
    {
        formatClass = "native-v" + source.Version;
        Add("trip", mapped.Id, source.TripId, 0, source.Planning);
        foreach (var (original, region) in source.Regions.Zip(mapped.Regions))
        {
            Add("region", region.Id, original.Id, identities.Count, original.Planning);
            foreach (var (old, saved) in original.Places.Zip(region.Places))
                Add("place", saved.Id, old.Id, identities.Count, old.Planning);
            foreach (var (old, saved) in original.Areas.Zip(region.Areas))
                Add("area", saved.Id, old.Id, identities.Count, old.Planning);
        }
        foreach (var (original, segment) in source.Segments.Zip(mapped.Segments))
            Add("segment", segment.Id, original.Id, identities.Count, original.Planning);
    }

    /// <summary>Records detached generic traversal positions before the server adds any fallback.</summary>
    internal void MappedGeneric(Trip mapped)
    {
        foreach (var group in NativeTripGraph.Targets(mapped).GroupBy(row => row.Kind))
        {
            var position = 0;
            foreach (var row in group) Add(row.Kind, row.Id, null, position++, null);
        }
    }

    /// <summary>Records a tag callback only for rows actually inserted by the shared reconciler.</summary>
    internal void CatalogueAdded(Guid id) => catalogue.Add(id);

    /// <summary>Reads database precision and reconciled routes before staging the import receipt.</summary>
    internal async Task<TripLifecycleResult> ProjectAsync(TripImportResult import, CancellationToken token)
    {
        var saved = await NativeTripGraph.Query(db).SingleAsync(trip => trip.Id == import.TripId, token);
        var rows = ProjectMembers(saved).ToList();
        rows.AddRange(choices.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
            new { kind = "choice", key = pair.Key, action = pair.Value }));
        var priorTags = previous?.Tags.Select(tag => tag.Id).ToArray() ?? [];
        var tags = saved.Tags.Select(tag => tag.Id).ToArray();
        rows.Add(new { kind = "tags", addedJoins = tags.Except(priorTags).Order().ToArray(),
            removedJoins = priorTags.Except(tags).Order().ToArray(), createdCatalogue = catalogue.Distinct().Order().ToArray() });
        if (previous != null)
        {
            rows.AddRange(ProjectTripFields(previous, saved));
            await ProjectLinksAsync(rows, token);
        }
        var result = new Dictionary<string, object?>
        {
            ["format"] = 1, ["outcome"] = previous == null ? "importCreated" : "importReplaced",
            ["tripId"] = saved.Id, ["updatedAtUtc"] = saved.UpdatedAt, ["continuation"] = web ? "edit" : "none",
            ["formatClass"] = formatClass, ["notices"] = import.Notices, ["transportReminder"] = import.IsGenericWithRoutes,
            ["creditsDigest"] = TripMetadataResultDigests.For("credits", saved),
            ["contributionPolicyDigest"] = TripMetadataResultDigests.For("contributionPolicy", saved),
            ["isPublic"] = saved.IsPublic, ["shareProgressEnabled"] = saved.ShareProgressEnabled
        };
        if (saved.Regions.SingleOrDefault(row => row.Name == "Unassigned Places") is { } fallback)
            result.Add("fallbackRegionId", fallback.Id);
        return new(true, result, rows);
    }

    /// <summary>Compares locked originals with the persisted replacement, retaining no field content.</summary>
    private static IEnumerable<object> ProjectTripFields(Trip previous, Trip saved)
    {
        foreach (var field in ReplacementFields)
        {
            var beforeDigest = TripMetadataResultDigests.For(field, previous);
            var afterDigest = TripMetadataResultDigests.For(field, saved);
            if (beforeDigest != afterDigest)
                yield return new { kind = "tripField", field, beforeDigest, afterDigest };
        }
    }

    /// <summary>Includes physical replacement of members and waypoint associations alongside saved state.</summary>
    private IEnumerable<object> ProjectMembers(Trip saved)
    {
        var after = NativeTripGraph.Targets(saved).ToDictionary(row => (row.Kind, row.Id));
        var before = previous == null ? [] : NativeTripGraph.Targets(previous).ToDictionary(row => (row.Kind, row.Id));
        foreach (var key in after.Keys.Union(before.Keys).Order())
        {
            var old = before.GetValueOrDefault(key);
            var current = after.GetValueOrDefault(key);
            var supplied = identities.GetValueOrDefault(key);
            var originalPlan = old.Target?.Planning;
            var plan = current.Target?.Planning;
            var segment = current.Target as Segment;
            yield return new
            {
                kind = key.Kind, id = key.Id, sourceId = supplied?.Id, position = supplied?.Position,
                parentId = current.Target == null ? (Guid?)null : current.Parent, order = Order(current.Target),
                logical = old.Target == null ? "new" : current.Target == null ? "removed" : "retained",
                physicallyDeleted = previous != null && old.Target != null && key.Kind != "trip",
                physicallyInserted = current.Target != null && (key.Kind != "trip" || previous == null),
                beforePlanningDigest = TripStructureDigests.Planning(originalPlan),
                planningDigest = TripStructureDigests.Planning(plan),
                previousPlanningKeys = originalPlan?.Entries.Select(entry => entry.Id).ToArray(),
                planningKeys = plan?.Entries.Select(entry => entry.Id).ToArray(),
                sourcePlanningKeys = supplied?.Planning?.Entries.Select(entry => entry.Id).ToArray(),
                titleDigest = segment == null ? null : TripMetadataIdentity.FieldDigest("title", segment.Title),
                route = segment == null ? null : SegmentReceiptEffects.Project(segment),
                waypointReplacement = previous != null && key.Kind == "segment" ? new
                {
                    deletedPlaceIds = deletedWaypointPlaces.GetValueOrDefault(key.Id) ?? [],
                    insertedPlaceIds = WaypointPlaces(segment)
                } : null
            };
        }
    }

    /// <summary>Returns the Place component of each association key in stored order for one Segment.</summary>
    private static Guid[] WaypointPlaces(Segment? segment) => segment?.Waypoints.OrderBy(row => row.Position)
        .Select(row => row.PlaceId).ToArray() ?? [];

    /// <summary>Confirms event unlinks and candidate deletion even when a new Place retains the identical UUID.</summary>
    private async Task ProjectLinksAsync(List<object> rows, CancellationToken token)
    {
        var eventIds = visits.Select(row => row.Id).ToArray();
        var candidateIds = candidates.Select(row => row.Id).ToArray();
        var unlinked = await db.PlaceVisitEvents.Where(row => eventIds.Contains(row.Id) && row.PlaceId == null)
            .Select(row => row.Id).ToArrayAsync(token);
        var retained = await db.PlaceVisitCandidates.Where(row => candidateIds.Contains(row.Id))
            .Select(row => row.Id).ToArrayAsync(token);
        rows.Add(LinkSummary("visitUnlinks", visits.Where(row => unlinked.Contains(row.Id))));
        rows.Add(LinkSummary("candidateDeletes", candidates.Where(row => !retained.Contains(row.Id))));
    }

    /// <summary>Uses counts and typed association digests without retaining visit content.</summary>
    private static object LinkSummary(string kind, IEnumerable<Link> links)
    {
        var keys = links.Select(link => $"{link.Id:D}/{link.PlaceId:D}").Order(StringComparer.Ordinal).ToArray();
        return new { kind, count = keys.Length, digest = TripMetadataIdentity.Hash([
            TripLifecycleWire.Text("trip-lifecycle-import-association-1"), TripLifecycleWire.Text(kind), .. keys.Select(TripLifecycleWire.Text)]) };
    }

    /// <summary>Preserves the transport identity associated with its generated database identity.</summary>
    private void Add(string kind, Guid saved, Guid? original, int position, PlanningAggregate? planning) =>
        identities.Add((kind, saved), new(original, position, planning));

    /// <summary>Uses stored nullable sibling positions from the actual mutation result.</summary>
    private static int? Order(IPlanningTarget? value) => value switch
    {
        Region region => region.DisplayOrder, Place place => place.DisplayOrder, Area area => area.DisplayOrder,
        Segment segment => segment.DisplayOrder, _ => null
    };

    /// <summary>Detached input identity and position carried through allocation.</summary>
    private sealed record Input(Guid? Id, int Position, PlanningAggregate? Planning);

    /// <summary>Internal association identity retained only for deriving bounded effects.</summary>
    private sealed record Link(Guid Id, Guid PlaceId);
}
