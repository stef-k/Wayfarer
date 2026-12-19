using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services.LocationProviders;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Services;

/// <summary>Describes an eligibility or success outcome from one authoritative Trip clone attempt.</summary>
public sealed record TripCloneResult(
    TripCloneStatus Status,
    Guid? ClonedTripId = null,
    string? SourceTripName = null,
    bool RequiresImageWarmup = false, bool MediaOmitted = false);

/// <summary>Identifies path-neutral Trip clone outcomes translated by each controller.</summary>
public enum TripCloneStatus
{
    /// <summary>The source Trip does not exist.</summary>
    NotFound,
    /// <summary>The source Trip is not public.</summary>
    NotPublic,
    /// <summary>The destination user already owns the source Trip.</summary>
    AlreadyOwned,
    /// <summary>The incoming bearer credential is no longer valid at acquisition.</summary>
    Unauthorized,
    /// <summary>The complete private clone committed successfully.</summary>
    Succeeded,
    /// <summary>A confirmed transaction conflict left the source snapshot unusable and the destination unchanged.</summary>
    Contention,
    /// <summary>The required source terms cannot be carried intact.</summary>
    AttributionInvalid
}

/// <summary>Loads, validates, constructs, reconciles, and atomically persists complete Trip clones.</summary>
public sealed partial class TripCloneCoordinator(ApplicationDbContext dbContext)
{
    /// <summary>Clones one eligible public Trip into the destination user's account.</summary>
    public Task<TripCloneResult> CloneAsync(
        Guid sourceTripId,
        string destinationUserId,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task<bool>>? credential = null) =>
        CloneCoreAsync(sourceTripId, destinationUserId, cancellationToken, credential, null);

    /// <summary>Stages a clone in the protected adapter's transaction and returns its committed projection.</summary>
    internal async Task<TripLifecycleResult> CloneProtectedAsync(Guid source, string owner, bool web,
        Func<CancellationToken, Task> credential, Action<TripCloneResult>? onCreated, CancellationToken token)
    {
        TripLifecycleResult? projection = null;
        var clone = await CloneCoreAsync(source, owner, token, async ct =>
        {
            await credential(ct);
            return true;
        }, (before, saved, mappings, omitted) =>
        {
            projection = TripLifecycleConstruction.Project(before, saved, null, null, mappings, omitted, false, web);
        });
        if (clone.Status == TripCloneStatus.AlreadyOwned && web)
            return new(false, new { format = 1, outcome = "alreadyOwned", tripId = source, continuation = "edit" });
        if (clone.Status != TripCloneStatus.Succeeded)
            throw clone.Status switch
            {
                TripCloneStatus.AttributionInvalid => new TripMetadataMutationRejected(400, "clone-attribution-invalid", "The copy cannot include all required credits."),
                TripCloneStatus.AlreadyOwned => new TripMetadataMutationRejected(400, "clone-already-owned", "You already own the source Trip."),
                TripCloneStatus.Unauthorized => new TripMetadataMutationRejected(401, "mutation-authority-unavailable", "Authentication is no longer valid."),
                TripCloneStatus.Contention => new TripMetadataMutationRejected(409, "mutation-contention", "The source changed while cloning."),
                _ => TripMetadataMutationService.MissingTrip()
            };
        onCreated?.Invoke(clone);
        return projection ?? throw new InvalidOperationException("The saved clone has no effect projection.");
    }

    /// <summary>Shares the established source eligibility, locks, copy and route reconciliation for both adapters.</summary>
    private async Task<TripCloneResult> CloneCoreAsync(Guid sourceTripId, string destinationUserId,
        CancellationToken cancellationToken, Func<CancellationToken, Task<bool>>? credential,
        Action<Trip, Trip, IReadOnlyList<TripCompositionMapping>, bool>? project)
    {
        var sourceOwner = await dbContext.Trips.AsNoTracking().Where(t => t.Id == sourceTripId).Select(t => t.UserId).SingleOrDefaultAsync(cancellationToken);
        var relational = dbContext.Database.IsRelational();
        if (project != null && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Protected cloning requires an operation transaction.");
        await using var transaction = relational && project == null
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            : null;
        var commitStarted = false;
        try
        {
            if (relational && sourceOwner != null)
                foreach (var owner in new[] { sourceOwner, destinationUserId }.Distinct().Order(StringComparer.Ordinal))
                    await LocationDeletionFence.AcquireAsync(dbContext, owner, cancellationToken);
            if (relational)
                foreach (var owner in new[] { sourceOwner, destinationUserId }.OfType<string>().Distinct().Order(StringComparer.Ordinal))
                    await dbContext.Users.FromSqlInterpolated($"SELECT * FROM public.\"AspNetUsers\" WHERE \"Id\" = {owner} FOR SHARE")
                        .AsNoTracking().ToListAsync(cancellationToken);
            if (relational)
            {
                var profiles = await dbContext.Segments.AsNoTracking().Where(s => s.TripId == sourceTripId && s.TransportProfileId != null)
                    .Select(s => s.TransportProfileId!.Value).Distinct().OrderBy(id => id).ToArrayAsync(cancellationToken);
                await SegmentRouteReconciler.LockProfilesAsync(dbContext, profiles, cancellationToken);
            }
            if (relational)
                await dbContext.Trips.FromSqlInterpolated($"SELECT * FROM public.\"Trips\" WHERE \"Id\" = {sourceTripId} FOR SHARE")
                    .AsNoTracking().ToListAsync(cancellationToken);
            if (credential != null)
            {
                try
                {
                    // The incoming token row stays locked through commit, just as in other acquisitions.
                    if (!await credential(cancellationToken)) return new(TripCloneStatus.Unauthorized);
                }
                catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure })
                {
                    // A token changed/deleted since this RepeatableRead snapshot cannot authorize capture.
                    return new(TripCloneStatus.Unauthorized);
                }
            }
            var source = await LoadSourceAsync(sourceTripId, cancellationToken);
            if (source == null) return new(TripCloneStatus.NotFound);
            if (!source.IsPublic) return new(TripCloneStatus.NotPublic);
            if (source.UserId == destinationUserId) return new(TripCloneStatus.AlreadyOwned);
            if (project != null && source.UserId != sourceOwner)
                return new(TripCloneStatus.Contention);
            if (!TripReusePolicy.GrantsReuse(source)
                || !await dbContext.Users.AnyAsync(u => u.Id == source.UserId && u.IsActive, cancellationToken)
                || !await dbContext.Users.AnyAsync(u => u.Id == destinationUserId && u.IsActive, cancellationToken))
                return new(TripCloneStatus.NotPublic);

            if (source.Regions.Count(region => region.Name == "Unassigned Places") > 1)
                throw new InvalidOperationException("Duplicate Unassigned Places Regions require reconciliation.");

            var credits = PublicCredits(source);
            if (credits == null) return new(TripCloneStatus.AttributionInvalid);
            var mappings = project == null ? null : new List<TripCompositionMapping>();
            var clone = await ConstructCloneAsync(source, destinationUserId, cancellationToken, identities: mappings, publicCredits: credits);
            var mediaOmitted = TripCopyMedia.OmitUnqualified(clone);
            TripRichNotes.NormalizeDestination(clone);
            await PersistConstructedAsync(clone, cancellationToken);
            if (project != null)
            {
                var saved = await LoadSourceAsync(clone.Id, cancellationToken) ?? throw TripMetadataOperations.Unavailable();
                project(source, saved, mappings!, mediaOmitted);
            }
            commitStarted = true;
            if (transaction != null) await transaction.CommitAsync(cancellationToken);

            var requiresWarmup = !string.IsNullOrWhiteSpace(clone.CoverImageUrl)
                || HtmlHelpers.ExtractExternalImageUrls(clone.Notes).Any();
            return new(TripCloneStatus.Succeeded, clone.Id, source.Name, requiresWarmup, mediaOmitted);
        }
        catch (Exception cloneFailure)
        {
            // A controller may audit with this context after rollback; never leave the failed clone staged.
            dbContext.ChangeTracker.Clear();
            if (transaction == null) throw;
            try { await transaction.RollbackAsync(CancellationToken.None); }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException("Trip cloning failed and its transaction rollback also failed.",
                    cloneFailure, rollbackFailure);
            }
            // An older snapshot can lose the source lock after a tag-only commit advances the Trip row.
            if (!commitStarted && (cloneFailure is TripMetadataMutationRejected { Code: "mutation-contention" }
                || cloneFailure.GetBaseException() is PostgresException
                    { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected }))
                return new(TripCloneStatus.Contention);
            throw;
        }
    }

    /// <summary>Explicitly loads every clone-owned aggregate child inside the coordinator snapshot.</summary>
    internal Task<Trip?> LoadSourceAsync(Guid sourceTripId, CancellationToken cancellationToken) =>
        dbContext.Trips.AsNoTracking()
            .Include(trip => trip.User)
            .Include(trip => trip.Tags)
            .Include(trip => trip.Regions).ThenInclude(region => region.Places)
            .Include(trip => trip.Regions).ThenInclude(region => region.Areas)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.Waypoints).ThenInclude(row => row.Place).ThenInclude(place => place.Region)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.FromPlace).ThenInclude(place => place!.Region)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.ToPlace).ThenInclude(place => place!.Region)
            .Include(trip => trip.Segments).ThenInclude(segment => segment.TransportProfile)
            .AsSplitQuery()
            .SingleOrDefaultAsync(trip => trip.Id == sourceTripId, cancellationToken);

}
