using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Services;

public sealed partial class TripCompositionService
{
    /// <summary>Returns an authorized coherent live preview and per-object originals without persisting a workspace.</summary>
    public async Task<object> PreviewCopyAsync(string owner, Guid sourceTripId, Guid destinationTripId,
        Func<CancellationToken, Task<bool>>? credential = null, CancellationToken token = default,
        bool includeReplacement = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var (source, current) = await CopyContextAsync(owner, sourceTripId, destinationTripId, [], credential, token);
        var own = source.UserId == owner;
        var omitted = !own && TripCopyMedia.OmitUnqualified(source);
        var projection = TripCompositionSnapshot.Project(source, own, omitted);
        var originals = TripCopyOriginals.Capture(source, own, projection);
        var savedSource = System.Text.Json.JsonSerializer.SerializeToElement(projection, TripCompositionSnapshot.Json);
        var destination = TripCompositionSnapshot.Project(current, true);
        // Original comparisons describe the live source. Replacement always refers to the owned destination.
        var replacementBase = await TripReplacement.ReadAsync(db, current, includeReplacement, token);
        return replacementBase == null
            ? new { sourceTripId, tripId = current.Id, source = savedSource, current = destination,
                context = originals.Context, originals = originals.Objects }
            : new { sourceTripId, tripId = current.Id, source = savedSource, current = destination,
                context = originals.Context, originals = originals.Objects, replacementBase };
    }

    /// <summary>Copies/adopts the complete reviewed selection through the composition core, committing dependencies and credits together.</summary>
    public async Task<object> CopyAsync(string owner, TripCopyRequest request,
        PlaceRegionLifecycleService lifecycle, SegmentAggregateTokenService routeTokens, SegmentRouteClearConfirmation routeConsent,
        IReadOnlySet<string> icons, IReadOnlySet<string> colors,
        Func<CancellationToken, Task<bool>>? credential = null, CancellationToken token = default) =>
        await CopyCoreAsync(owner, request, lifecycle, routeTokens, routeConsent, icons, colors, credential, token, null);

    /// <summary>Runs the live-source Copy under operation ownership and retains its transient mappings.</summary>
    internal Task<TripCompositionApplied> CopyProtectedAsync(string owner, TripCopyRequest request,
        PlaceRegionLifecycleService lifecycle, SegmentAggregateTokenService routeTokens, SegmentRouteClearConfirmation routeConsent,
        IReadOnlySet<string> icons, IReadOnlySet<string> colors, Func<CancellationToken, Task<bool>> credential,
        TripLifecycleSelection evidence, CancellationToken token) =>
        CopyCoreAsync(owner, request, lifecycle, routeTokens, routeConsent, icons, colors, credential, token, evidence);

    /// <summary>Shares the existing comparison and staged copy owner for both entry points.</summary>
    private async Task<TripCompositionApplied> CopyCoreAsync(string owner, TripCopyRequest request,
        PlaceRegionLifecycleService lifecycle, SegmentAggregateTokenService routeTokens, SegmentRouteClearConfirmation routeConsent,
        IReadOnlySet<string> icons, IReadOnlySet<string> colors, Func<CancellationToken, Task<bool>>? credential,
        CancellationToken token, TripLifecycleSelection? evidence)
    {
        if (request.Items == null || request.Items.Count is < 1 or > 128 || request.Items.Any(i => i == null)
            || request.Items.Sum(i => 1 + (i.Children?.Count ?? 0)) > 128) throw TripCompositionSource.Invalid();
        // This entry point has no removal/metadata/workspace decisions. Nested items obey the same boundary.
        if (TripCopyOriginals.Flatten(request.Items).Any(i => i == null || i.Kind == "trip" || i.Decision is not ("copy" or "reuse" or "skip")
            || i.ExpectedDecision != null || i.Children?.Any(c => c == null || c.Children != null) == true)) throw TripCompositionSource.Invalid();
        var routes = TripCompositionRouteInput.Validate(request.Items);
        SegmentRouteReconciler.EnsureCleanContext(db);
        if (evidence != null && db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Protected Copy requires an operation transaction.");
        await using var transaction = evidence == null ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token) : null;
        var committing = false;
        try
        {
            var (live, current) = await CopyContextAsync(owner, request.SourceTripId, request.DestinationTripId,
                routes.Values.Select(r => r.TransportProfileId).OfType<Guid>().ToArray(), credential, token);
            await CheckSelectionAsync(current, request.Items, request.ReplacementBase, evidence != null, token);
            var previousUpdatedAt = current.UpdatedAt;
            var own = live.UserId == owner;
            var omitted = !own && TripCopyMedia.OmitUnqualified(live);
            var projection = TripCompositionSnapshot.Project(live, own, omitted);
            var originals = TripCopyOriginals.Capture(live, own, projection);
            TripCopyOriginals.Validate(request, originals.Context, originals.Objects);
            if (evidence != null) await evidence.CaptureAsync(await DestinationAsync(current.Id, owner, false, token), [], token);
            // Decode the same normalized authorized representation as retained composition; source graphs stay detached.
            var source = TripCompositionSource.Read(System.Text.Json.JsonSerializer.Serialize(projection, TripCompositionSnapshot.Json));
            TripCompositionProviderDuration.Restore(source.Trip, TripCompositionProviderDuration.Capture(live));
            var mappings = new List<TripCompositionMapping>();
            var apply = new TripCompositionApply(db, current, source, "b", mappings, lifecycle, routeTokens, routeConsent, icons, colors, routes);
            await apply.ApplyAsync(request.Items, token);
            await db.SaveChangesAsync(token);
            db.ChangeTracker.Clear();
            var saved = await DestinationAsync(current.Id, owner, false, token);
            var response = new TripCompositionApplied(Guid.Empty, current.Id, "copied", mappings,
                TripCompositionSnapshot.Project(saved, true), omitted, saved.UpdatedAt != previousUpdatedAt, saved.UpdatedAt);
            if (evidence != null) await evidence.CompleteAsync(saved, response, apply.CreatedTagIds, token);
            committing = true;
            if (transaction != null) await transaction.CommitAsync(token);
            return response;
        }
        catch (Exception primary) when (transaction != null)
        {
            db.ChangeTracker.Clear();
            try { await transaction.RollbackAsync(CancellationToken.None); }
            catch (Exception cleanup) { throw new AggregateException("Copy failed and rollback could not be confirmed.", primary, cleanup); }
            if (!committing && primary.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.UniqueViolation })
                throw new TripMetadataMutationRejected(409, "copy-contention", "Source or destination changed while saving. Keep your choices and explicitly refresh and review before another attempt.");
            throw;
        }
    }

    /// <summary>Orders against account erasure, workspace mutation and domain writers; final reads follow every wait.</summary>
    private async Task<(Trip Source, Trip Destination)> CopyContextAsync(string owner, Guid sourceId, Guid destinationId,
        Guid[] requestedProfiles, Func<CancellationToken, Task<bool>>? credential, CancellationToken token)
    {
        var ids = new[] { sourceId, destinationId }.Distinct().ToArray();
        var owners = await db.Trips.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => t.UserId).Distinct().ToArrayAsync(token);
        foreach (var user in owners.Append(owner).Distinct().Order(StringComparer.Ordinal)) await LocationDeletionFence.AcquireAsync(db, user, token);
        await TripCompositionLifecycle.LockAsync(db, owner, destinationId, null, token);
        var construction = new TripCloneCoordinator(db);
        var source = await construction.LoadSourceAsync(sourceId, token) ?? throw Unavailable();
        var destination = await DestinationAsync(destinationId, owner, false, token);
        var profiles = source.Segments.Concat(destination.Segments).Select(s => s.TransportProfileId).OfType<Guid>()
            .Concat(requestedProfiles).Distinct().Order().ToArray();
        await LockGraphsAsync([source, destination], profiles, token);
        foreach (var user in owners.Append(owner).Distinct().Order(StringComparer.Ordinal)) await RequireActiveAsync(user, token);
        if (credential != null && !await credential(token)) throw Unavailable();
        var live = await construction.LoadSourceAsync(sourceId, token) ?? throw Unavailable();
        var current = await DestinationAsync(destinationId, owner, true, token);
        if (!owners.Contains(live.UserId) || live.UserId != owner && (!live.IsPublic || !TripReusePolicy.GrantsReuse(live))
            || current.Regions.Any(r => r.UserId != owner || r.Places.Any(p => p.UserId != owner)) || current.Segments.Any(s => s.UserId != owner)) throw Unavailable();
        if (!Identities(live).IsSubsetOf(Identities(source)) || !Identities(current).IsSubsetOf(Identities(destination))
            || live.Segments.Concat(current.Segments).Select(s => s.TransportProfileId).OfType<Guid>().Except(profiles).Any()) throw TripCompositionOrdering.Stale();
        return (live, current);
    }
}
