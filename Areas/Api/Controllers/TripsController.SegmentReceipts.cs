using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    /// <summary>Issues, executes or recovers a protected Segment fields operation.</summary>
    [HttpPatch("{tripId:guid}/conditional/segments/{targetId:guid}/receipt")]
    [HttpPost("{tripId:guid}/conditional/segments/{targetId:guid}/receipt/operations")]
    [HttpGet("{tripId:guid}/conditional/segments/{targetId:guid}/receipt/operations/{operationId:guid}")]
    public Task<IActionResult> ProtectedSegmentFields(Guid tripId, Guid targetId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("segment", targetId), "segment-fields", "PATCH", operationId,
            ProtectedSegments().FieldsAsync, token);

    /// <summary>Issues, executes or recovers a protected Segment order operation.</summary>
    [HttpPut("{tripId:guid}/conditional/segments/order/receipt")]
    [HttpPost("{tripId:guid}/conditional/segments/order/receipt/operations")]
    [HttpGet("{tripId:guid}/conditional/segments/order/receipt/operations/{operationId:guid}")]
    public Task<IActionResult> ProtectedSegmentOrder(Guid tripId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("trip", tripId), "segment-order", "PUT", operationId,
            ProtectedSegments().OrderAsync, token);

    /// <summary>Issues, executes or recovers a protected Segment deletion operation.</summary>
    [HttpDelete("{tripId:guid}/conditional/segments/{targetId:guid}/deletion/receipt")]
    [HttpPost("{tripId:guid}/conditional/segments/{targetId:guid}/deletion/receipt/operations")]
    [HttpGet("{tripId:guid}/conditional/segments/{targetId:guid}/deletion/receipt/operations/{operationId:guid}")]
    public Task<IActionResult> ProtectedSegmentDeletion(Guid tripId, Guid targetId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("segment", targetId), "segment-delete", "DELETE", operationId,
            ProtectedSegments().DeleteAsync, token);

    /// <summary>Previews the material and complete sibling effect before issuing deletion consent.</summary>
    [HttpPost("{tripId:guid}/conditional/segments/{targetId:guid}/deletion-preview")]
    public async Task<IActionResult> PreviewProtectedSegmentDeletion(Guid tripId, Guid targetId, CancellationToken token)
    {
        var authority = IncomingApiTokenResolver.ForRequest(HttpContext, _dbContext);
        var user = await authority.ResolveAsync(HttpContext, token);
        if (user == null) return Unauthorized();
        var routes = new TripStructureReceiptRoutes(Request, _dbContext, user.Id, false,
            (_, ct) => authority.RevalidateMutationAsync(HttpContext, user.Id, ct));
        return await routes.PreviewAsync(tripId, targetId, ProtectedSegments().PreviewDeletionAsync, token, segment: true);
    }

    /// <summary>Uses the deployment key ring and server clock for Segment comparisons and consent.</summary>
    private SegmentReceiptTokens SegmentTokens() => new(
        HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
        HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System);

    /// <summary>Uses the request transaction context for Segment receipt effects.</summary>
    private SegmentReceiptMutations ProtectedSegments() => new(_dbContext, SegmentTokens());
}
