using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Dtos.Editor;

namespace Wayfarer.Services;

public sealed partial class PlaceRegionLifecycleService
{
    /// <summary>Shares only the bounded Region-order owner and existing confirmation authority, without a generic ordering layer.</summary>
    internal async Task<object> OrderRegionsAsync(Guid tripId, string userId, RegionOrderRequest request, bool web,
        bool prepare, Func<CancellationToken, Task<bool>>? authority, CancellationToken token)
    {
        var service = new RegionOrderingService(_dbContext, _confirmation);
        return prepare ? await service.PrepareAsync(tripId, userId, request, web, token)
            : await service.ApplyAsync(tripId, userId, request, web, authority, token);
    }

    /// <summary>Compares retained public originals and prepares a coherent, explicitly reviewed private dependency base.</summary>
    internal async Task<object> PreparePlaceStructureAsync(Guid tripId, Guid targetId, string userId, PlaceStructuralRequest request,
        IReadOnlySet<string> icons, IReadOnlySet<string> colors, CancellationToken token)
    {
        await using var transaction = await BeginTransactionAsync(token, IsolationLevel.RepeatableRead);
        var snapshot = await ReadPlaceStructureAsync(tripId, targetId, userId, request, token);
        ValidatePlaceStructure(snapshot, request, icons, colors);
        ValidatePlaceRouteRewrite(snapshot, request.Location);
        var fingerprint = PlaceStructureFingerprint(snapshot, request);
        return new { contract = "bd2-1", operation = request.Operation, tripId, targetId, requiresReview = true,
            place = snapshot.Place == null ? null : PlaceStructuralRequest.Original(snapshot.Place),
            placesByRegion = snapshot.Siblings.GroupBy(p => p.RegionId).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Id).Select(PlaceStructuralRequest.Original).ToArray()),
            affectedSegmentIds = snapshot.Segments.Select(s => s.Id).ToArray(),
            conditionToken = _confirmation.IssuePlaceStructure(request.Operation, userId, tripId, targetId, request.IntentFingerprint(), fingerprint) };
    }

    /// <summary>One compare/apply transaction for coordinate, move, vector, and combined Web intent; never retries unknown outcomes.</summary>
    internal async Task<EditorMutationResult<object>> ApplyPlaceStructureAsync(Guid tripId, Guid targetId, string userId,
        PlaceStructuralRequest request, IReadOnlySet<string> icons, IReadOnlySet<string> colors,
        Func<CancellationToken, Task<bool>>? revalidateBearer,
        Func<Place, Task<PlaceStructuralAddress>>? explicitAddress,
        CancellationToken token, Func<PlaceStructuralSnapshot, EditorMutationResult<object>, bool, Task>? capture = null)
    {
        // Every reachable combined Web save is receipt-backed. The superseded action is
        // rejected by RequireTripStructureDispatch before binding and has no receipt grammar.
        var candidates = await ReviewPlaceStructureAsync(tripId, targetId, userId, request, icons, colors, token, checkReplacement: capture != null);
        var address = explicitAddress == null ? null : await explicitAddress(candidates.Place!);
        var tracker = LifecycleTrackerSnapshot.Capture(_dbContext);
        var scope = new LifecycleRecoveryScope(candidates.Locks.PlaceIds, candidates.Locks.RegionIds, candidates.Locks.SegmentIds);
        var isolated = false;
        var commitStarted = false;
        var committed = false;
        await using var transaction = capture == null ? await BeginTransactionAsync(token, IsolationLevel.ReadCommitted) : null;
        try
        {
            await LockAsync(candidates.Locks, token);
            if (_dbContext.Database.IsRelational())
                await _dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM public.\"Trips\" WHERE \"Id\" = {tripId} FOR UPDATE", token);
            var active = !_dbContext.Database.IsRelational() || await _dbContext.Users.FromSqlInterpolated($"SELECT * FROM public.\"AspNetUsers\" WHERE \"Id\" = {userId} AND \"IsActive\" FOR SHARE")
                .AsNoTracking().AnyAsync(token);
            if (!active || revalidateBearer != null && !await revalidateBearer(token))
                throw new TripMetadataMutationRejected(401, "mutation-authority-unavailable", "Authentication is no longer valid.");
            var current = await ReadPlaceStructureAsync(tripId, targetId, userId, request, token, checkReplacement: capture != null);
            ValidatePlaceStructure(current, request, icons, colors);
            if (current.Locks.RequiresLocksOutside(candidates.Locks)
                || !_confirmation.MatchesPlaceStructure(request.ConditionToken, request.Operation, userId, tripId, targetId,
                    request.IntentFingerprint(), PlaceStructureFingerprint(current, request))) throw PlaceStructureStale();

            foreach (var entry in _dbContext.ChangeTracker.Entries().ToArray()) entry.State = EntityState.Detached;
            isolated = true;
            var applied = true;
            var result = await ApplyLockedPlaceStructureAsync(current, request, address, token,
                capture == null ? null : changed => applied = changed);
            if (capture != null) await capture(current, result, applied);
            commitStarted = true;
            if (transaction != null) await transaction.CommitAsync(token);
            committed = true;
            return result;
        }
        catch (Exception original) when (capture == null)
        {
            try { await RecoverUnappliedRegionDeletionAsync(original, transaction); }
            catch { isolated = false; throw; }
            if (!commitStarted && IsPlaceStructureContention(original))
                throw new TripMetadataMutationRejected(409, "mutation-contention", "Contention prevented this operation. Keep your draft and review current state.");
            throw;
        }
        finally
        {
            if (isolated && committed) RestoreAfterRegionDeletion(scope, tracker);
            else if (isolated)
            {
                foreach (var entry in _dbContext.ChangeTracker.Entries().ToArray()) entry.State = EntityState.Detached;
                RestoreTracker(scope, tracker);
            }
        }
    }

    /// <summary>Reuses the prepared private review before a provider claim and before acquiring the final write locks.</summary>
    internal async Task<PlaceStructuralSnapshot> ReviewPlaceStructureAsync(Guid tripId, Guid targetId, string userId,
        PlaceStructuralRequest request, IReadOnlySet<string> icons, IReadOnlySet<string> colors, CancellationToken token,
        bool checkReplacement = true)
    {
        var snapshot = await ReadPlaceStructureAsync(tripId, targetId, userId, request, token, checkReplacement);
        ValidatePlaceStructure(snapshot, request, icons, colors);
        if (!request.Reviewed || string.IsNullOrWhiteSpace(request.ConditionToken))
            throw new TripMetadataMutationRejected(409, "mutation-review-required", "Keep your draft. Review the prepared dependency base before applying this operation.");
        if (!_confirmation.MatchesPlaceStructure(request.ConditionToken, request.Operation, userId, tripId, targetId,
            request.IntentFingerprint(), PlaceStructureFingerprint(snapshot, request))) throw PlaceStructureStale();
        return snapshot;
    }

    /// <summary>Reuses scalar publication validation and preserves exact public originals through both prepare and final locks.</summary>
    private static void ValidatePlaceStructure(PlaceStructuralSnapshot snapshot, PlaceStructuralRequest request,
        IReadOnlySet<string> icons, IReadOnlySet<string> colors)
    {
        var expected = request.Expected;
        var place = snapshot.Place;
        if (request.Operation == "order")
        {
            if (!expected.TryGetProperty("places", out var originals) || !OriginalPlacesMatch(originals, snapshot.Siblings)) throw PlaceStructureStale();
            ValidatedPlaceOrders(snapshot, request);
            return;
        }
        if (request.Destination.HasValue)
        {
            if (request.Destination == place!.RegionId || !expected.TryGetProperty("place", out var original)
                || !PlaceStructuralRequest.Equal(original, PlaceStructuralRequest.Original(place))) throw PlaceStructureStale();
            if (!expected.TryGetProperty("placesByRegion", out var regions) || !OriginalOrdersMatch(regions, snapshot)) throw PlaceStructureStale();
        }
        else
        {
            var fields = PlaceStructuralRequest.Fields(expected, "regionId", "location", "name", "notesHtml", "iconName", "markerColor", "address");
            if (!fields.TryGetValue("regionId", out var region) || !PlaceStructuralRequest.Equal(region, place!.RegionId)) throw PlaceStructureStale();
            if (snapshot.Coordinates && (!fields.TryGetValue("location", out var location) || !PlaceStructuralRequest.Equal(location, PlaceStructuralRequest.Pair(place.Location)))) throw PlaceStructureStale();
        }
        ValidatedPlaceOrders(snapshot, request);
        if (request.Operation != "web-update") return;
        foreach (var field in request.Changes.EnumerateObject())
        {
            if (field.Name is "regionId" or "location" or "reverseGeocode"
                || field.Name == "notesHtml" && field.Value.ValueKind == JsonValueKind.Null) continue;
            var originalKey = field.Name == "notesHtml" && request.Destination.HasValue ? "notes" : field.Name;
            var originals = request.Destination.HasValue ? expected.GetProperty("place") : expected;
            if (!originals.TryGetProperty(originalKey, out var original)) throw PlaceStructuralRequest.Invalid();
            if (field.Name == "address")
            {
                if (!PlaceStructuralRequest.Equal(original, place!.Address)) throw PlaceStructureStale();
                continue;
            }
            var key = field.Name == "notesHtml" ? "notes" : field.Name;
            PlaceConditionalRequest.Value(field.Name, field.Value, true, icons, colors);
            var value = PlaceConditionalRequest.Value(field.Name, original, false, icons, colors);
            if (!Equals(value, PlaceConditionalMutationService.Current(place!, key))) throw PlaceStructureStale();
        }
        if (request.Changes.TryGetProperty("reverseGeocode", out var reverse) && reverse.GetBoolean())
        {
            if (PlaceStructuralRequest.Pair(request.Changes.TryGetProperty("location", out _) ? request.Location : place!.Location) == null)
                throw PlaceStructuralRequest.Invalid();
            var originals = request.Destination.HasValue ? expected.GetProperty("place") : expected;
            if (!originals.TryGetProperty("address", out var address) || !PlaceStructuralRequest.Equal(address, place!.Address)
                || !originals.TryGetProperty("location", out var location) || !PlaceStructuralRequest.Equal(location, PlaceStructuralRequest.Pair(place.Location))) throw PlaceStructureStale();
        }
    }

    /// <summary>Compares complete scoped material originals independently of enumeration order.</summary>
    private static bool OriginalPlacesMatch(JsonElement originals, Place[] places) => originals.ValueKind == JsonValueKind.Array
        && PlaceStructuralRequest.Equal(OrderedOriginalEntries(originals), places.OrderBy(p => p.Id).Select(PlaceStructuralRequest.Original).ToArray());

    /// <summary>Requires the complete source/destination membership and exact stored nullable orders.</summary>
    private static bool OriginalOrdersMatch(JsonElement originals, PlaceStructuralSnapshot snapshot)
    {
        if (originals.ValueKind != JsonValueKind.Object) return false;
        var fields = originals.EnumerateObject().ToArray();
        return fields.Length == snapshot.Regions.Length && fields.Select(f => f.Name).Distinct().Count() == fields.Length
            && snapshot.Regions.All(r => originals.TryGetProperty(r.Id.ToString(), out var values)
                && values.ValueKind == JsonValueKind.Array && PlaceStructuralRequest.Equal(OrderedOriginalEntries(values),
                    snapshot.Siblings.Where(p => p.RegionId == r.Id).OrderBy(p => p.Id).Select(p => new { p.Id, p.DisplayOrder }).ToArray()));
    }

    /// <summary>Original sets are unordered on the wire, while missing/malformed IDs never become a server error.</summary>
    private static JsonElement OrderedOriginalEntries(JsonElement values)
    {
        try { return JsonSerializer.SerializeToElement(values.EnumerateArray().OrderBy(p => p.GetProperty("id").GetGuid()), PlaceStructuralRequest.Json); }
        catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or FormatException) { throw PlaceStructuralRequest.Invalid(); }
    }

    /// <summary>Binds every order key/member to the owned snapshot scope, reused before comparison and locked writes/response reads.</summary>
    private static Dictionary<Guid, Guid[]> ValidatedPlaceOrders(PlaceStructuralSnapshot snapshot, PlaceStructuralRequest request)
    {
        if (request.Operation == "order")
        {
            if (request.Orders.Count != 1 || !request.Orders.TryGetValue(Guid.Empty, out var vector)
                || !vector.Order().SequenceEqual(snapshot.Siblings.Select(p => p.Id).Order())) throw PlaceStructuralRequest.Invalid();
            return new() { [snapshot.Regions.Single().Id] = vector };
        }
        if (!request.Destination.HasValue)
        {
            if (request.Orders.Count != 0) throw PlaceStructuralRequest.Invalid();
            return [];
        }
        var source = snapshot.Place!.RegionId;
        var destination = request.Destination!.Value;
        if (request.Orders.Count != 2 || !request.Orders.ContainsKey(source) || !request.Orders.ContainsKey(destination)) throw PlaceStructuralRequest.Invalid();
        foreach (var (regionId, ids) in request.Orders)
        {
            var required = snapshot.Siblings.Where(p => p.RegionId == regionId && p.Id != snapshot.Place.Id).Select(p => p.Id)
                .Concat(regionId == destination ? new[] { snapshot.Place.Id } : []).Order();
            if (!ids.Order().SequenceEqual(required)) throw PlaceStructuralRequest.Invalid();
        }
        return snapshot.Regions.ToDictionary(r => r.Id, r => request.Orders[r.Id]);
    }

    /// <summary>Recognizes nested PostgreSQL aborts only after successful rollback and before commit starts.</summary>
    private static bool IsPlaceStructureContention(Exception error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
            if (current is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected }) return true;
        return false;
    }

    /// <summary>Material conflicts prove no write only before commit starts; callers retain drafts instead of rebasing.</summary>
    private static TripMetadataMutationRejected PlaceStructureStale() => new(409, "mutation-dependency-stale", "The original Place, order or dependencies changed. Keep your draft and explicitly review a new base.");
}
