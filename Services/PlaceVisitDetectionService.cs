using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Parsers;

namespace Wayfarer.Services;

/// <summary>
/// Service interface for detecting and tracking place visits based on location pings.
/// </summary>
public interface IPlaceVisitDetectionService
{
    /// <summary>
    /// Evaluates a capture in the current selection period. Filtered captures may earn a visit hit.
    /// </summary>
    /// <param name="userId">The user's ID.</param>
    /// <param name="observation">The capture used for period and key admission.</param>
    /// <param name="accuracyMeters">Optional GPS accuracy in meters.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A confirmed visit to publish after the caller commits, or null.</returns>
    Task<VisitSseEventDto?> ProcessPingAsync(
        string userId,
        AutomaticVisitObservation observation,
        double? accuracyMeters,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Implements place visit detection using PostGIS spatial queries.
/// Detects when users visit planned trip places and tracks visit events.
/// </summary>
public class PlaceVisitDetectionService : IPlaceVisitDetectionService
{
    private readonly ApplicationDbContext _dbContext;
    private readonly IApplicationSettingsService _settingsService;
    private readonly ILogger<PlaceVisitDetectionService> _logger;

    /// <summary>Uses the location writer’s scoped context for atomic visit decisions.</summary>
    public PlaceVisitDetectionService(
        ApplicationDbContext dbContext,
        IApplicationSettingsService settingsService,
        ILogger<PlaceVisitDetectionService> logger)
    {
        _dbContext = dbContext;
        _settingsService = settingsService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<VisitSseEventDto?> ProcessPingAsync(
        string userId,
        AutomaticVisitObservation observation,
        double? accuracyMeters,
        CancellationToken cancellationToken = default)
    {
        var settings = _settingsService.GetSettings();
        if (ShouldRejectForAccuracy(accuracyMeters, settings))
        {
            _logger.LogDebug("Visit detection skipped for user {UserId}: poor accuracy", userId);
            return null;
        }
        // Post-admission and filtered callers already own the fence. Keyless pre-filter pings acquire it here.
        await using var owned = _dbContext.Database.CurrentTransaction == null
            ? await LocationDeletionFence.BeginAsync(_dbContext, userId, cancellationToken) : null;
        var period = new AutomaticVisitPeriod(_dbContext, userId);
        if (observation.CaptureKey is { } key && _dbContext.Database.IsNpgsql()
            && await period.SuppressedAsync(key, cancellationToken)) return null;
        var match = _dbContext.Database.IsNpgsql()
            ? await period.NearestAsync(observation.Coordinates, settings.VisitedMaxSearchRadiusMeters, cancellationToken) : null;
        VisitSseEventDto? notice = null;
        if (match != null && match.Distance <= CalculateEffectiveRadius(accuracyMeters, settings))
            notice = await ApplyMatchAsync(userId, observation, match, period, settings, cancellationToken);
        else await ExpireInactiveAsync(userId, DateTime.UtcNow, settings, cancellationToken);
        if (owned != null) await owned.CommitAsync(cancellationToken);
        return notice;
    }

    /// <summary>Rechecks membership and makes candidate, visit and capture-key effects one decision.</summary>
    private async Task<VisitSseEventDto?> ApplyMatchAsync(string userId, AutomaticVisitObservation observation,
        AutomaticVisitPeriod.Match match, AutomaticVisitPeriod period, ApplicationSettings settings, CancellationToken cancellationToken)
    {
        var tx = _dbContext.Database.CurrentTransaction ?? throw new InvalidOperationException("Missing visit transaction.");
        var place = await _dbContext.Places.AsNoTracking().Include(p => p.Region).ThenInclude(r => r.Trip)
            .SingleOrDefaultAsync(p => p.Id == match.PlaceId && p.UserId == userId && p.Region.UserId == userId
                && p.Region.Trip.UserId == userId && p.Region.Trip.Id == match.TripId
                && p.Region.Trip.TripInstanceId == match.InstanceId, cancellationToken);
        if (place == null) return null;
        var now = await _dbContext.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(cancellationToken);
        await tx.CreateSavepointAsync("period_visit", cancellationToken);
        VisitSseEventDto? notice = null;
        var openVisit = await FindOpenVisitAsync(userId, place.Id, match.Revision, cancellationToken);
        if (openVisit != null) await HandleOpenVisitAsync(openVisit, now, cancellationToken);
        else notice = await HandleCandidateConfirmationAsync(userId, place, match.Revision, now, settings, cancellationToken);
        if (observation.Filtered && observation.CaptureKey is { } filteredKey)
            await period.RememberAsync(filteredKey, cancellationToken);

        await ExpireInactiveAsync(userId, now, settings, cancellationToken);
        // A row/editor/cleanup lock may have consumed the remaining freshness window during SaveChanges.
        if (!await period.EligibleAsync(observation, match.StartedAt, settings.LocationTimeThresholdMinutes, cancellationToken))
        {
            await tx.RollbackToSavepointAsync("period_visit", cancellationToken);
            _dbContext.ChangeTracker.Clear();
            return null;
        }
        return notice;
    }

    /// <summary>
    /// Determines if a ping should be rejected based on GPS accuracy.
    /// </summary>
    private static bool ShouldRejectForAccuracy(double? accuracyMeters, ApplicationSettings settings)
    {
        if (settings.VisitedAccuracyRejectMeters == 0)
            return false; // Rejection disabled

        return accuracyMeters.HasValue && accuracyMeters.Value > settings.VisitedAccuracyRejectMeters;
    }

    /// <summary>
    /// Calculates the effective detection radius based on GPS accuracy.
    /// </summary>
    private static double CalculateEffectiveRadius(double? accuracyMeters, ApplicationSettings settings)
    {
        var baseRadius = Math.Max(
            settings.VisitedMinRadiusMeters,
            (accuracyMeters ?? 0) * settings.VisitedAccuracyMultiplier);

        return Math.Clamp(baseRadius, settings.VisitedMinRadiusMeters, settings.VisitedMaxRadiusMeters);
    }

    /// <summary>
    /// Finds an open automatic visit confirmed in this exact selection period.
    /// </summary>
    private async Task<PlaceVisitEvent?> FindOpenVisitAsync(
        string userId,
        Guid placeId,
        Guid selectionRevision,
        CancellationToken cancellationToken)
    {
        return await _dbContext.PlaceVisitEvents
            .Where(e => e.UserId == userId)
            .Where(e => e.PlaceId == placeId)
            .Where(e => e.EndedAtUtc == null && e.AutomaticSelectionRevision == selectionRevision)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Updates an existing open visit with the latest ping timestamp.
    /// </summary>
    private async Task HandleOpenVisitAsync(
        PlaceVisitEvent visit,
        DateTime now,
        CancellationToken cancellationToken)
    {
        visit.LastSeenAtUtc = now;
        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogDebug(
            "Updated open visit {VisitId} for place {PlaceId}", visit.Id, visit.PlaceId);
    }

    /// <summary>
    /// Confirms candidate hits and stamps new visits with the locked selection revision.
    /// </summary>
    private async Task<VisitSseEventDto?> HandleCandidateConfirmationAsync(
        string userId,
        Place place,
        Guid selectionRevision,
        DateTime now,
        ApplicationSettings settings,
        CancellationToken cancellationToken)
    {
        // Find or create candidate
        var candidate = await _dbContext.PlaceVisitCandidates
            .Where(c => c.UserId == userId && c.PlaceId == place.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (candidate == null)
        {
            // First hit - create candidate
            candidate = new PlaceVisitCandidate
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                PlaceId = place.Id,
                FirstHitUtc = now,
                LastHitUtc = now,
                ConsecutiveHits = 1
            };
            _dbContext.PlaceVisitCandidates.Add(candidate);
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogDebug(
                "Created visit candidate for user {UserId}, place {PlaceId} (hit 1)",
                userId, place.Id);
            return null;
        }

        // Check if within hit window
        var timeSinceLastHit = (now - candidate.LastHitUtc).TotalMinutes;
        if (timeSinceLastHit > settings.VisitedHitWindowMinutes)
        {
            // Window expired - reset candidate
            candidate.FirstHitUtc = now;
            candidate.LastHitUtc = now;
            candidate.ConsecutiveHits = 1;
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogDebug(
                "Reset visit candidate for user {UserId}, place {PlaceId} (window expired)",
                userId, place.Id);
            return null;
        }

        // Within window - increment hits
        candidate.ConsecutiveHits++;
        candidate.LastHitUtc = now;

        if (candidate.ConsecutiveHits >= settings.VisitedRequiredHits)
        {
            // Confirmed! Create visit event
            var notice = await CreateVisitEventAsync(candidate, place, selectionRevision, now, settings, cancellationToken);

            // Remove candidate
            _dbContext.PlaceVisitCandidates.Remove(candidate);
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogDebug(
                "Confirmed visit for user {UserId}, place {PlaceId} after {Hits} hits",
                userId, place.Id, candidate.ConsecutiveHits);
            return notice;
        }
        else
        {
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogDebug(
                "Updated visit candidate for user {UserId}, place {PlaceId} (hit {Hits}/{Required})",
                userId, place.Id, candidate.ConsecutiveHits, settings.VisitedRequiredHits);
            return null;
        }
    }

    /// <summary>
    /// Creates an automatic visit with its selection period and place snapshot.
    /// </summary>
    private async Task<VisitSseEventDto?> CreateVisitEventAsync(
        PlaceVisitCandidate candidate,
        Place place,
        Guid selectionRevision,
        DateTime now,
        ApplicationSettings settings,
        CancellationToken cancellationToken)
    {
        var region = place.Region;
        var trip = region.Trip;
        var visitEvent = new PlaceVisitEvent
        {
            Id = Guid.NewGuid(),
            UserId = candidate.UserId,
            PlaceId = place.Id,
            ArrivedAtUtc = candidate.FirstHitUtc,
            LastSeenAtUtc = now,
            EndedAtUtc = null,
            Source = "realtime",
            AutomaticSelectionRevision = selectionRevision,

            // Snapshots
            TripIdSnapshot = trip.Id,
            TripNameSnapshot = trip.Name,
            RegionNameSnapshot = region.Name,
            PlaceNameSnapshot = place.Name,
            PlaceLocationSnapshot = place.Location != null
                ? new Point(place.Location.X, place.Location.Y) { SRID = place.Location.SRID }
                : null,

            // Notes - truncate if needed
            NotesHtml = Wayfarer.Util.RichNotes.Normalize(TruncateNotes(place.Notes, settings.VisitedPlaceNotesSnapshotMaxHtmlChars)),

            // Optional UI snapshots
            IconNameSnapshot = place.IconName,
            MarkerColorSnapshot = place.MarkerColor
        };

        _dbContext.PlaceVisitEvents.Add(visitEvent);
        await _dbContext.SaveChangesAsync(cancellationToken);

        // Check notification cooldown before broadcasting SSE
        var shouldNotify = await ShouldBroadcastVisitNotificationAsync(
            candidate.UserId, place.Id, visitEvent.Id, settings, cancellationToken);

        return shouldNotify ? VisitSseEventDto.FromVisitEvent(visitEvent) : null;
    }

    /// <summary>
    /// Determines if a visit notification should be broadcast based on cooldown settings.
    /// Returns false if notifications are disabled (-1).
    /// Returns true if cooldown is disabled (0) or no recent visit to the same place exists within the cooldown window.
    /// </summary>
    /// <param name="userId">The user's ID.</param>
    /// <param name="placeId">The place being visited.</param>
    /// <param name="currentVisitId">The ID of the visit just created (to exclude from the query).</param>
    /// <param name="settings">Application settings containing cooldown configuration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if notification should be sent, false if disabled or within cooldown period.</returns>
    private async Task<bool> ShouldBroadcastVisitNotificationAsync(
        string userId,
        Guid placeId,
        Guid currentVisitId,
        ApplicationSettings settings,
        CancellationToken cancellationToken)
    {
        // Notifications completely disabled
        if (settings.VisitNotificationCooldownHours < 0)
        {
            return false;
        }

        // Cooldown disabled - always notify
        if (settings.VisitNotificationCooldownHours == 0)
        {
            return true;
        }

        var cooldownCutoff = DateTime.UtcNow.AddHours(-settings.VisitNotificationCooldownHours);

        // Check for any previous visit to the same place within the cooldown window
        // Use LastSeenAtUtc (last activity) rather than ArrivedAtUtc to properly handle
        // long-running visits - we want to throttle based on when user was last present
        var hasRecentVisit = await _dbContext.PlaceVisitEvents
            .Where(v => v.UserId == userId)
            .Where(v => v.PlaceId == placeId)
            .Where(v => v.Id != currentVisitId) // Exclude the visit we just created
            .Where(v => v.LastSeenAtUtc >= cooldownCutoff)
            .AnyAsync(cancellationToken);

        return !hasRecentVisit;
    }

    /// <summary>
    /// Truncates notes to the maximum allowed length.
    /// </summary>
    private static string? TruncateNotes(string? notes, int maxChars)
    {
        if (string.IsNullOrEmpty(notes) || notes.Length <= maxChars)
            return notes;

        return notes[..(maxChars - 1)] + "…";
    }

    /// <summary>Maintains inactive state independently of whether a ping has a spatial match.</summary>
    private async Task ExpireInactiveAsync(string userId, DateTime now, ApplicationSettings settings, CancellationToken token)
    {
        await CloseStaleVisitsAsync(userId, now, settings, token);
        await CleanupStaleCandidatesAsync(userId, now, settings, token);
    }

    /// <summary>
    /// Closes visits that have been inactive for longer than the configured timeout.
    /// </summary>
    private async Task CloseStaleVisitsAsync(
        string userId,
        DateTime now,
        ApplicationSettings settings,
        CancellationToken cancellationToken)
    {
        var cutoff = now.AddMinutes(-settings.VisitedEndVisitAfterMinutes);

        var staleVisits = await _dbContext.PlaceVisitEvents
            .Where(e => e.UserId == userId)
            .Where(e => e.EndedAtUtc == null)
            .Where(e => e.LastSeenAtUtc < cutoff)
            .ToListAsync(cancellationToken);

        foreach (var visit in staleVisits)
        {
            visit.EndedAtUtc = visit.LastSeenAtUtc;

            _logger.LogDebug(
                "Closed stale visit {VisitId} for place {PlaceId}", visit.Id, visit.PlaceId);
        }

        if (staleVisits.Count > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Removes candidate records that are older than the configured stale threshold.
    /// </summary>
    private async Task CleanupStaleCandidatesAsync(
        string userId,
        DateTime now,
        ApplicationSettings settings,
        CancellationToken cancellationToken)
    {
        var cutoff = now.AddMinutes(-settings.VisitedCandidateStaleMinutes);

        var staleCandidates = await _dbContext.PlaceVisitCandidates
            .Where(c => c.UserId == userId)
            .Where(c => c.LastHitUtc < cutoff)
            .ToListAsync(cancellationToken);

        if (staleCandidates.Count > 0)
        {
            _dbContext.PlaceVisitCandidates.RemoveRange(staleCandidates);
            await _dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogDebug(
                "Cleaned up {Count} stale candidates for user {UserId}",
                staleCandidates.Count, userId);
        }
    }

}
