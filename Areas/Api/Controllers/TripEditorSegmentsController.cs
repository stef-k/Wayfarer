using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripEditorController
{
    /// <summary>
    /// Creates a trip-level segment in an owned trip.
    /// </summary>
    [HttpPost("segments")]
    [RequireTripStructureDispatch(replaced: true)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSegment(Guid tripId, CancellationToken cancellationToken)
    {
        var authFailure = RequireEditorUser(out var userId);
        if (authFailure != null)
        {
            return authFailure;
        }

        var outcome = await _segmentMutations.CreateSegmentAsync(tripId, userId!, Request.Body, cancellationToken);
        return ToActionResult(outcome);
    }

    /// <summary>
    /// Updates complete editable fields for one owned segment.
    /// </summary>
    [HttpPut("segments/{segmentId:guid}")]
    [RequireTripStructureDispatch(replaced: true)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSegment(Guid tripId, Guid segmentId, CancellationToken cancellationToken)
    {
        var authFailure = RequireEditorUser(out var userId);
        if (authFailure != null)
        {
            return authFailure;
        }

        try
        {
            var outcome = await _segmentMutations.UpdateSegmentAsync(
                tripId, segmentId, userId!, Request.Body,
                Request.Headers["X-Wayfarer-Clear-Route-Confirmation"].FirstOrDefault(), cancellationToken);
            return ToActionResult(outcome);
        }
        catch (Wayfarer.Services.TripMetadataMutationRejected rejection) { return rejection.ToActionResult(); }
    }

    /// <summary>
    /// Deletes one owned segment.
    /// </summary>
    [HttpDelete("segments/{segmentId:guid}")]
    [RequireTripStructureDispatch(replaced: true)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSegment(Guid tripId, Guid segmentId, CancellationToken cancellationToken)
    {
        var authFailure = RequireEditorUser(out var userId);
        if (authFailure != null)
        {
            return authFailure;
        }

        return await new PlanningDeletionGuard(_dbContext).DeleteAsync(tripId, segmentId, userId!, "segment", Request.Body,
            async () => ToActionResult(await _segmentMutations.DeleteSegmentAsync(tripId, segmentId, userId!, cancellationToken)), cancellationToken);
    }

    /// <summary>
    /// Persists the complete desired trip-level segment order.
    /// </summary>
    [HttpPut("segments/order")]
    [RequireTripStructureDispatch(replaced: true)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> OrderSegments(Guid tripId, CancellationToken cancellationToken)
    {
        var authFailure = RequireEditorUser(out var userId);
        if (authFailure != null)
        {
            return authFailure;
        }

        var outcome = await _segmentMutations.OrderSegmentsAsync(tripId, userId!, Request.Body, cancellationToken);
        return ToActionResult(outcome);
    }
}
