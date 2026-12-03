using Wayfarer.Services.TripPhotos;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Planning;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Deletes an exactly confirmed Trip lifetime and captures the actual cascades at the locked boundary.</summary>
internal sealed class TripLifecycleDelete(ApplicationDbContext db)
{
    /// <summary>Keeps the workspace and graph lock order and projects effect keys before cascades erase them.</summary>
    internal async Task<TripLifecycleResult> ApplyAsync(string owner, Guid id, Guid instance, string continuation,
        Func<CancellationToken, Task> authority, CancellationToken token,
        TripDeletePhotoApproval? photoApproval = null, string? photoToken = null)
    {
        await LocationDeletionFence.AcquireAsync(db, owner, token);
        await PlanningPhotoLoss.FenceAsync(db, owner, token);
        await TripCompositionLifecycle.LockAsync(db, owner, id, null, token);
        var graphs = new TripCloneCoordinator(db);
        var discovery = await graphs.LoadSourceAsync(id, token);
        if (discovery?.UserId != owner) throw TripMetadataMutationService.MissingTrip();
        await new TripCompositionService(db).LockGraphsAsync([discovery], [], token);
        var current = await graphs.LoadSourceAsync(id, token);
        if (current?.UserId != owner) throw TripMetadataMutationService.MissingTrip();
        await authority(token);
        if (current.TripInstanceId != instance)
            throw new TripMetadataMutationRejected(409, "mutation-base-stale", "Confirm the current Trip before deleting it.");
        if (!TripCompositionService.Identities(current).IsSubsetOf(TripCompositionService.Identities(discovery)))
            throw new TripMetadataMutationRejected(409, "mutation-contention", "Trip membership changed while locking deletion.");

        var photos = await PlanningPhotoLoss.ReadAsync(db, id, token, rootGallery: true);
        photoApproval?.Require(owner, id, instance, photos, photoToken);
        await PlanningPhotoLoss.RetireApprovedAsync(db, photos, photoApproval != null && photoToken != null, token);
        var effects = await CaptureAsync(current, token);
        var deleted = await db.Trips.Where(trip => trip.Id == id && trip.UserId == owner && trip.TripInstanceId == instance)
            .ExecuteDeleteAsync(token);
        if (deleted != 1) throw TripMetadataMutationService.MissingTrip();
        return new(true, new { format = 1, outcome = "deleted", tripId = id, tripInstanceId = instance, continuation, cascades = effects });
    }

    /// <summary>Summarizes fully locked root children, joins and dependent visits without retaining their content.</summary>
    private async Task<object> CaptureAsync(Trip current, CancellationToken token)
    {
        var id = current.Id;
        var places = current.Regions.SelectMany(region => region.Places).ToArray();
        var placeIds = places.Select(place => place.Id).ToArray();
        var areas = current.Regions.SelectMany(region => region.Areas).ToArray();
        // Cross-root anchors are not valid current graph membership. Do not delete across an unverified barrier.
        if (await db.Segments.AnyAsync(s => s.TripId != id && (s.FromPlaceId.HasValue && placeIds.Contains(s.FromPlaceId.Value)
                || s.ToPlaceId.HasValue && placeIds.Contains(s.ToPlaceId.Value)), token))
            throw new TripMetadataMutationRejected(409, "mutation-dependency-stale", "A route has an unverified Trip dependency.");
        var visits = await db.Database.SqlQuery<Association>($"""
            SELECT "Id", "PlaceId" FROM public."PlaceVisitEvents" WHERE "PlaceId" = ANY({placeIds})
            ORDER BY "Id" FOR UPDATE
            """).ToListAsync(token);
        var candidates = await db.Database.SqlQuery<Association>($"""
            SELECT "Id", "PlaceId" FROM public."PlaceVisitCandidates" WHERE "PlaceId" = ANY({placeIds})
            ORDER BY "Id" FOR UPDATE
            """).ToListAsync(token);
        var tags = await db.Database.SqlQuery<Guid>($"""
            SELECT "TagId" AS "Value" FROM public."TripTags" WHERE "TripId" = {id}
            ORDER BY "TagId" FOR UPDATE
            """).ToListAsync(token);
        var origins = await db.Set<TripOrigin>().Where(origin => origin.TripId == id).OrderBy(origin => origin.Id)
            .Select(origin => origin.Id).ToArrayAsync(token);
        var workspaces = await db.Set<TripComposition>().Where(workspace => workspace.TripId == id).OrderBy(workspace => workspace.Id)
            .Select(workspace => workspace.Id).ToArrayAsync(token);
        var planning = Planning("trip", id, current)
            .Concat(current.Regions.SelectMany(row => Planning("region", row.Id, row)))
            .Concat(places.SelectMany(row => Planning("place", row.Id, row)))
            .Concat(areas.SelectMany(row => Planning("area", row.Id, row)))
            .Concat(current.Segments.SelectMany(row => Planning("segment", row.Id, row)));
        return new
        {
            originIds = origins, workspaceIds = workspaces,
            regions = Summary("region", current.Regions.Select(row => Key(row.Id))),
            places = Summary("place", places.Select(row => Key(row.Id))),
            areas = Summary("area", areas.Select(row => Key(row.Id))),
            segments = Summary("segment", current.Segments.Select(row => Key(row.Id))),
            waypoints = Summary("waypoint", current.Segments.SelectMany(segment => segment.Waypoints.Select(row => Key(segment.Id, row.PlaceId)))),
            tagMembership = Summary("tag", tags.Select(tag => Key(id, tag))),
            planning = Summary("planning", planning),
            visitUnlinks = Summary("visit-unlink", visits.Select(row => Key(row.Id, row.PlaceId))),
            candidateDeletes = Summary("candidate-delete", candidates.Select(row => Key(row.Id, row.PlaceId)))
        };
    }

    /// <summary>Frames sorted typed association keys for a bounded summary of an arbitrarily large set.</summary>
    private static object Summary(string kind, IEnumerable<string> values)
    {
        var keys = values.Order(StringComparer.Ordinal).ToArray();
        return new
        {
            count = keys.Length,
            digest = TripMetadataIdentity.Hash([TripLifecycleWire.Text("trip-lifecycle-delete-effects-1"),
                TripLifecycleWire.Text(kind), .. keys.Select(TripLifecycleWire.Text)])
        };
    }

    /// <summary>Identifies each removed Planning entry at its typed parent.</summary>
    private static IEnumerable<string> Planning(string kind, Guid id, IPlanningTarget target) =>
        target.Planning?.Entries.Select(entry => kind + "/" + Key(id, entry.Id)) ?? [];

    /// <summary>Returns a canonical single or composite key without private account data.</summary>
    private static string Key(Guid first, Guid? second = null) =>
        second.HasValue ? $"{first:D}/{second:D}" : $"{first:D}";

    /// <summary>One locked visit or candidate association.</summary>
    private sealed record Association(Guid Id, Guid PlaceId);
}
