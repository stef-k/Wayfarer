using System.Text.Json;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Best-effort automatic visit effects and post-commit notification.</summary>
public partial class LocationController
{
    /// <summary>Evaluates an eligible automatic ping while preserving best-effort visit failure handling.</summary>
    private async Task<VisitSseEventDto?> ProcessAutomaticVisitAsync(string userId, AutomaticVisitObservation observation, double? accuracy,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null)
    {
        // A provider/database visit failure must not abort the durable presence decision or history acknowledgement.
        if (transaction != null) await transaction.CreateSavepointAsync("arrival_visit", HttpContext.RequestAborted);
        try
        {
            return await _placeVisitDetectionService.ProcessPingAsync(userId, observation, accuracy, HttpContext.RequestAborted);
        }
        catch (Exception ex)
        {
            if (transaction != null)
            {
                try { await transaction.RollbackToSavepointAsync("arrival_visit", CancellationToken.None); }
                catch (Exception cleanup)
                {
                    ex.Data["VisitRollbackFailure"] = cleanup.GetType().Name;
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
                }
            }
            // Failed automatic visit entries must not be retried by the subsequent presence/history save.
            _dbContext.ChangeTracker.Clear();
            _logger.LogWarning("Visit detection failed for user {UserId} Failure type: {ExceptionType}", userId, ex.GetType().Name);
            return null;
        }
    }


    /// <summary>The caller has committed all visit effects before publishing their notification.</summary>
    private async Task NotifyVisitAsync(string userId, VisitSseEventDto? notice)
    {
        if (notice == null) return;
        try { await _sse.BroadcastAsync($"user-visits-{userId}", JsonSerializer.Serialize(notice)); }
        catch (Exception error)
        {
            _logger.LogWarning("Visit notification failed for user {UserId} ({ErrorType}).", userId, error.GetType().Name);
        }
    }
}
