using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripEditorController
{
    /// <summary>Issues, executes or recovers a protected Segment fields operation.</summary>
    [HttpPatch("segments/{targetId:guid}/conditional/receipt")]
    [HttpPost("segments/{targetId:guid}/conditional/receipt/operations")]
    [HttpGet("segments/{targetId:guid}/conditional/receipt/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> ProtectedSegmentFields(Guid tripId, Guid targetId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("segment", targetId), "segment-fields", "PATCH", operationId,
            ProtectedSegments().FieldsAsync, token);

    /// <summary>Issues, executes or recovers a protected Segment creation operation.</summary>
    [HttpPost("segments/receipt")]
    [HttpPost("segments/receipt/operations")]
    [HttpGet("segments/receipt/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> ProtectedSegmentCreation(Guid tripId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("trip", tripId), "segment-create", "POST", operationId,
            _segmentMutations.CreateWithReceiptAsync, token, serializable: true);

    /// <summary>Issues, executes or recovers a protected Segment save operation.</summary>
    [HttpPut("segments/{targetId:guid}/receipt")]
    [HttpPost("segments/{targetId:guid}/receipt/operations")]
    [HttpGet("segments/{targetId:guid}/receipt/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> ProtectedSegmentSave(Guid tripId, Guid targetId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("segment", targetId), "segment-save", "PUT", operationId,
            write => _segmentMutations.SaveWithReceiptAsync(write, SegmentTokens()), token, serializable: true);

    /// <summary>Issues, executes or recovers a protected Segment order operation.</summary>
    [HttpPut("segments/order/receipt")]
    [HttpPost("segments/order/receipt/operations")]
    [HttpGet("segments/order/receipt/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> ProtectedSegmentOrder(Guid tripId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("trip", tripId), "segment-order", "PUT", operationId,
            ProtectedSegments().OrderAsync, token);

    /// <summary>Issues, executes or recovers a protected Segment deletion operation.</summary>
    [HttpDelete("segments/{targetId:guid}/deletion/receipt")]
    [HttpPost("segments/{targetId:guid}/deletion/receipt/operations")]
    [HttpGet("segments/{targetId:guid}/deletion/receipt/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> ProtectedSegmentDeletion(Guid tripId, Guid targetId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("segment", targetId), "segment-delete", "DELETE", operationId,
            ProtectedSegments().DeleteAsync, token);

    /// <summary>Previews the material and complete sibling effect before issuing deletion consent.</summary>
    [HttpPost("segments/{targetId:guid}/deletion-preview")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> PreviewProtectedSegmentDeletion(Guid tripId, Guid targetId, CancellationToken token) =>
        PreviewSegmentAsync(tripId, targetId, ProtectedSegments().PreviewDeletionAsync, token);

    /// <summary>Validates the final route consequence before asking for route-clear consent.</summary>
    [HttpPost("segments/{targetId:guid}/route-clear-preview")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> PreviewProtectedSegmentRouteClear(Guid tripId, Guid targetId, CancellationToken token) =>
        PreviewSegmentAsync(tripId, targetId, write => _segmentMutations.PreviewRouteClearAsync(write, SegmentTokens()), token);

    /// <summary>Checks current cookie authority for one coherent preview.</summary>
    private Task<IActionResult> PreviewSegmentAsync(Guid tripId, Guid targetId, Func<TripStructureWrite, Task<object>> preview,
        CancellationToken token)
    {
        var failure = RequireEditorUser(out var subject);
        if (failure != null) return Task.FromResult(failure);
        var routes = new TripStructureReceiptRoutes(Request, _dbContext, subject!, true, TripMetadataReceiptRoutes.CookieCredential(HttpContext));
        return routes.PreviewAsync(tripId, targetId, preview, token, segment: true);
    }

    /// <summary>Uses the deployment key ring and server clock for Segment comparisons and consent.</summary>
    private SegmentReceiptTokens SegmentTokens() => new(
        HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
        HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System);

    /// <summary>Uses the request transaction context for Segment receipt effects.</summary>
    private SegmentReceiptMutations ProtectedSegments() => new(_dbContext, SegmentTokens());
}
