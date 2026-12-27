using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Dtos.Editor;
using static Wayfarer.Services.TripMetadataReceipts.SegmentReceiptBodies;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Owns protected Segment scalar, collection and deletion effects within the typed receipt transaction.</summary>
internal sealed class SegmentReceiptMutations(ApplicationDbContext db, SegmentReceiptTokens tokens)
{
    /// <summary>Applies independent Title and Notes using the existing locked scalar comparison.</summary>
    internal async Task<TripStructureResult> FieldsAsync(TripStructureWrite write)
    {
        var request = SegmentNotesConditionalRequest.Parse(write.Payload, write.Web);
        await SegmentRouteReconciler.LockSegmentAsync(db, write.TargetId, write.Token);
        var trip = await LockTripAsync(db, write);
        var segment = await db.Segments.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == write.TargetId && row.TripId == write.TripId && row.UserId == write.Subject, write.Token)
            ?? throw Missing();
        if (request.HasNotes)
            await TripReplacement.RequireAsync(db, trip, write.ReplacementBase, true, write.Token);
        var applied = await SegmentNotesConditionalMutationService.ApplyLockedFieldsAsync(db, segment, request, write.Token);
        if (applied) await StampAsync(db, trip, write.Token);
        var saved = applied ? await db.Segments.AsNoTracking().SingleAsync(row => row.Id == segment.Id, write.Token) : segment;
        return new(applied, new { saved.Id, fieldDigests = SegmentReceiptEffects.Fields(saved, request.HasTitle, request.HasNotes) });
    }

    /// <summary>Sets or resets the active duration against final locked saved inputs without authoring route fields.</summary>
    internal async Task<TripStructureResult> DurationAsync(TripStructureWrite write)
    {
        Require(write.Payload, ["expected", "change"]);
        var expected = write.Payload.GetProperty("expected");
        Require(expected, ["durationToken"]);
        var change = SegmentDuration.Parse(write.Payload.GetProperty("change"));
        var original = await OwnedRouteAsync(db, write);
        if (original.TransportProfileId is { } profile)
            await SegmentRouteReconciler.LockProfilesAsync(db, [profile], write.Token);
        await SegmentRouteReconciler.LockSegmentAsync(db, write.TargetId, write.Token);
        var sampled = await OwnedRouteAsync(db, write);
        var anchors = SegmentReceiptEffects.Anchors(sampled).Select(place => (place.Id, place.RegionId)).ToArray();
        await SegmentRouteReconciler.LockPlacesAndRegionsAsync(db, anchors.Select(anchor => anchor.Id).ToArray(), write.Token);
        var trip = await LockTripAsync(db, write);
        var current = await OwnedRouteAsync(db, write);
        if (current.TransportProfileId != original.TransportProfileId
            || !anchors.SequenceEqual(SegmentReceiptEffects.Anchors(current).Select(place => (place.Id, place.RegionId))))
            throw Stale();
        SegmentDuration.RequireOriginal(Opaque(expected.GetProperty("durationToken")), current, tokens);
        var (duration, source) = SegmentDuration.Select(current, change);
        var applied = current.EstimatedDuration != duration || current.EstimatedDurationSource != source;
        if (applied)
        {
            await db.Segments.Where(row => row.Id == current.Id).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.EstimatedDuration, duration)
                .SetProperty(row => row.EstimatedDurationSource, source), write.Token);
            await StampAsync(db, trip, write.Token);
            current = await SegmentReceiptEffects.ReadAsync(db, current.Id, write.Token);
        }
        return new(applied, new { segment = SegmentReceiptEffects.Project(current) });
    }

    /// <summary>Compares complete original stored positions before assigning contiguous positions.</summary>
    internal async Task<TripStructureResult> OrderAsync(TripStructureWrite write)
    {
        Require(write.Payload, ["expected", "segmentIds"]);
        var expected = write.Payload.GetProperty("expected");
        Require(expected, ["segmentOrder"]);
        var original = Order(expected.GetProperty("segmentOrder"));
        var desired = Array(write.Payload.GetProperty("segmentIds")).Select(Id).ToArray();
        if (desired.Distinct().Count() != desired.Length) throw TripStructureBodies.Invalid();

        var (trip, segments, _) = await LockCollectionAsync(write, deleting: false);
        RequireOrder(original, segments);
        if (!desired.ToHashSet().SetEquals(segments.Select(row => row.Id))) throw TripStructureBodies.Invalid();
        var applied = await NormalizeAsync(segments, desired, write.Token);
        if (applied) await StampAsync(db, trip, write.Token);
        return new(applied, new { segmentOrder = await ReadOrderAsync(db, write.TripId, write.Token) });
    }

    /// <summary>Projects deletion consequences from one coherent current owner snapshot.</summary>
    internal async Task<object> PreviewDeletionAsync(TripStructureWrite write)
    {
        var payload = TripStructureBodies.ReadWrite(write.FrozenBody!, SegmentVersion);
        Require(payload, ["expected"]);
        var expected = payload.GetProperty("expected");
        Require(expected, ["materialToken", "segmentOrder"]);
        var original = Order(expected.GetProperty("segmentOrder"));
        var material = Opaque(expected.GetProperty("materialToken"));

        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, write.Token);
        await VerifyOwnerAsync(db, write);
        var target = await OwnedRouteAsync(db, write);
        var current = await ReadOrderAsync(db, write.TripId, write.Token);
        if (!current.SequenceEqual(original) || !tokens.MatchesMaterial(material, target)) throw StaleDeletion();
        var confirmation = tokens.Issue("delete", DeletionFingerprint(write, target, current));
        return new
        {
            contract = SegmentVersion, write.TripId, segmentId = target.Id, target.Title,
            hasPlanning = target.Planning != null,
            removedWaypoints = target.Waypoints.OrderBy(row => row.Position).Select(Association).ToArray(),
            resultingSegmentOrder = Positions(current.Where(row => row.Id != target.Id).Select(row => row.Id)).ToArray(),
            confirmation
        };
    }

    /// <summary>Deletes the confirmed aggregate and Planning, normalizing surviving siblings atomically.</summary>
    internal async Task<TripStructureResult> DeleteAsync(TripStructureWrite write)
    {
        Require(write.Payload, ["confirmationToken"]);
        var consent = Opaque(write.Payload.GetProperty("confirmationToken"));
        var (trip, segments, target) = await LockCollectionAsync(write, deleting: true);
        if (target == null) throw Missing();
        var current = SegmentReceiptEffects.Order(segments);
        if (!tokens.Matches("delete", consent, DeletionFingerprint(write, target, current))) throw StaleDeletion();

        var removedWaypoints = target.Waypoints.OrderBy(row => row.PlaceId).Select(Association).ToArray();
        var planningDigest = TripStructureDigests.Planning(target.Planning);
        await db.Segments.Where(row => row.Id == target.Id).ExecuteDeleteAsync(write.Token);
        await NormalizeAsync(segments, current.Where(row => row.Id != target.Id).Select(row => row.Id), write.Token);
        await StampAsync(db, trip, write.Token);
        return new(true, new { target.Id, removedWaypoints, planningDigest, segmentOrder = await ReadOrderAsync(db, trip.Id, write.Token) });
    }

    /// <summary>Locks sampled siblings, target dependencies and the Trip, then rejects membership drift.</summary>
    private async Task<(Trip Trip, Segment[] Segments, Segment? Target)> LockCollectionAsync(TripStructureWrite write, bool deleting)
    {
        var segments = await db.Segments.FromSqlInterpolated($"""
            SELECT *, xmin FROM public."Segments" WHERE "TripId" = {write.TripId} ORDER BY "Id" FOR UPDATE
            """).AsNoTracking().ToArrayAsync(write.Token);
        if (segments.Any(row => row.UserId != write.Subject)) throw Missing();
        Segment? target = null;
        if (deleting)
        {
            target = await OwnedRouteAsync(db, write);
            var anchors = SegmentReceiptEffects.Anchors(target).ToArray();
            await SegmentRouteReconciler.LockPlacesAndRegionsAsync(db, anchors.Select(place => place.Id).ToArray(), write.Token);
            var locked = await OwnedRouteAsync(db, write);
            if (!anchors.Select(place => (place.Id, place.RegionId)).SequenceEqual(
                SegmentReceiptEffects.Anchors(locked).Select(place => (place.Id, place.RegionId)))) throw StaleDeletion();
            target = locked;
        }
        var trip = await LockTripAsync(db, write);
        if (!(await ReadOrderAsync(db, write.TripId, write.Token)).SequenceEqual(SegmentReceiptEffects.Order(segments)))
            throw Stale("mutation-dependency-stale");
        return (trip, segments, target);
    }

    /// <summary>Validates the owned Trip under its final barrier and rechecks current incoming authority.</summary>
    internal static async Task<Trip> LockTripAsync(ApplicationDbContext db, TripStructureWrite write)
    {
        var trip = await db.Trips.FromSqlInterpolated($"""
            SELECT * FROM public."Trips" WHERE "Id" = {write.TripId} AND "UserId" = {write.Subject} FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(write.Token) ?? throw Missing();
        await write.Readmit(write.Token);
        return trip;
    }

    /// <summary>Verifies owner identity inside a coherent preview snapshot.</summary>
    internal static async Task VerifyOwnerAsync(ApplicationDbContext db, TripStructureWrite write)
    {
        if (!await db.Trips.AnyAsync(row => row.Id == write.TripId && row.UserId == write.Subject, write.Token)) throw Missing();
        await write.Readmit(write.Token);
    }

    /// <summary>Returns an owned target and its route from the caller's snapshot.</summary>
    internal static async Task<Segment> OwnedRouteAsync(ApplicationDbContext db, TripStructureWrite write)
    {
        var segment = await SegmentReceiptEffects.WithRoute(db.Segments)
            .SingleOrDefaultAsync(row => row.Id == write.TargetId && row.TripId == write.TripId && row.UserId == write.Subject, write.Token);
        return segment != null && SegmentReceiptEffects.OwnsAnchors(segment) ? segment : throw Missing();
    }

    /// <summary>Ships exact persisted positions before or after a domain write.</summary>
    internal static Task<SegmentReceiptPosition[]> ReadOrderAsync(ApplicationDbContext db, Guid tripId, CancellationToken token) =>
        db.Segments.AsNoTracking().Where(row => row.TripId == tripId).OrderBy(row => row.DisplayOrder).ThenBy(row => row.Id)
            .Select(row => new SegmentReceiptPosition(row.Id, row.DisplayOrder)).ToArrayAsync(token);

    /// <summary>Rejects stale membership or sparse/tied original positions.</summary>
    internal static void RequireOrder(SegmentReceiptPosition[] original, IEnumerable<Segment> current)
    {
        if (!original.SequenceEqual(SegmentReceiptEffects.Order(current))) throw Stale();
    }

    /// <summary>Advances freshness monotonically even if a compatibility SaveChanges stamped earlier.</summary>
    internal static Task<int> StampAsync(ApplicationDbContext db, Trip trip, CancellationToken token)
    {
        var minimum = trip.UpdatedAt.AddTicks(10);
        var stamp = DateTime.UtcNow > minimum ? DateTime.UtcNow : minimum;
        return db.Trips.Where(row => row.Id == trip.Id).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.UpdatedAt, row => row.UpdatedAt > stamp ? row.UpdatedAt : stamp), token);
    }

    /// <summary>Builds the complete normalized result in desired order.</summary>
    private static IEnumerable<SegmentReceiptPosition> Positions(IEnumerable<Guid> ids) =>
        ids.Select((id, index) => new SegmentReceiptPosition(id, index + 1));

    /// <summary>Writes only siblings whose stored order changes.</summary>
    private async Task<bool> NormalizeAsync(Segment[] rows, IEnumerable<Guid> ids, CancellationToken token)
    {
        var originals = rows.ToDictionary(row => row.Id, row => row.DisplayOrder);
        var changes = Positions(ids).Where(row => originals[row.Id] != row.DisplayOrder).ToArray();
        foreach (var row in changes)
            await db.Segments.Where(segment => segment.Id == row.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(segment => segment.DisplayOrder, row.DisplayOrder), token);
        return changes.Length != 0;
    }

    /// <summary>Authenticates the complete locked approval boundary for this adapter.</summary>
    private static string DeletionFingerprint(TripStructureWrite write, Segment target, SegmentReceiptPosition[] order) =>
        Hash(Utf8(write.Web ? "web" : "bearer"), Utf8(SegmentReceiptTokens.MaterialFingerprint(target)), JsonSerializer.SerializeToUtf8Bytes(order));

    /// <summary>Returns a durable composite waypoint identity.</summary>
    internal static EditorLifecycleWaypointAssociationDto Association(SegmentWaypoint row) => new(row.SegmentId, row.PlaceId);

    /// <summary>Conceals inaccessible or missing scope.</summary>
    internal static TripMetadataMutationRejected Missing() => new(404, "mutation-scope-unavailable", "Segment edit scope is unavailable.");

    /// <summary>Requires deliberate review against current originals.</summary>
    internal static TripMetadataMutationRejected Stale(string code = "mutation-base-stale") =>
        new(409, code, "Review the current Segment state before saving.");

    /// <summary>Refuses stale consent without renewing it.</summary>
    private static TripMetadataMutationRejected StaleDeletion() => Stale("segment-deletion-preview-stale");
}
