using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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

    /// <summary>Reads the complete, coherent Segment originals for the current bearer and Trip owner.</summary>
    [HttpGet("{tripId:guid}/conditional/segments/originals")]
    public async Task<IActionResult> GetSegmentOriginals(Guid tripId, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (tripId == Guid.Empty || Request.RouteValues["tripId"] as string != tripId.ToString("D")
            || Request.QueryString.HasValue || Request.ContentLength is > 0
            || Request.Headers.ContainsKey("Transfer-Encoding")) return BadRequest();

        var authority = IncomingApiTokenResolver.ForRequest(HttpContext, _dbContext);
        var user = await authority.ResolveAsync(HttpContext, token);
        if (user == null) return Unauthorized();
        await using var snapshot = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var root = await _dbContext.Trips.Where(row => row.Id == tripId && row.UserId == user.Id)
            .Select(row => new { row.TripInstanceId, row.ReplacementId }).SingleOrDefaultAsync(token);
        if (root == null) return NotFound();
        var segments = await SegmentReceiptEffects.WithRoute(_dbContext.Segments)
            .Where(row => row.TripId == tripId).ToArrayAsync(token);
        if (segments.Any(row => row.UserId != user.Id || !SegmentReceiptEffects.OwnsAnchors(row))) return NotFound();
        try
        {
            await TripMetadataOperations.RequireActiveAsync(_dbContext, user.Id,
                (_, ct) => authority.RevalidateMutationAsync(HttpContext, user.Id, ct), token);
            var replacementBase = await TripReplacement.ReadAsync(_dbContext, tripId, root.TripInstanceId,
                root.ReplacementId, TripReplacement.Requested(Request), token);
            return Ok(SegmentOwnerOriginals.Bearer(user.Id, tripId, segments, SegmentTokens(), replacementBase));
        }
        catch (TripMetadataMutationRejected error) { return error.ToActionResult(); }
    }

    /// <summary>Issues, executes or recovers a protected bearer duration operation.</summary>
    [HttpPatch("{tripId:guid}/conditional/segments/{targetId:guid}/duration/receipt")]
    [HttpPost("{tripId:guid}/conditional/segments/{targetId:guid}/duration/receipt/operations")]
    [HttpGet("{tripId:guid}/conditional/segments/{targetId:guid}/duration/receipt/operations/{operationId:guid}")]
    public Task<IActionResult> ProtectedSegmentDuration(Guid tripId, Guid targetId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("segment", targetId), "segment-duration", "PATCH", operationId,
            ProtectedSegments().DurationAsync, token);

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
