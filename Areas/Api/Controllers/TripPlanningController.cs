using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Models.Planning;
using System.Text.Json;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Middleware;
using Microsoft.AspNetCore.Http.Features;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    /// <summary>Explicit bearer owner snapshot, including private planning even on an owned public Trip.</summary>
    /// <response code="404">The verified bearer’s snapshot contains no Trip with the requested ID.</response>
    [HttpGet("{id:guid}/planning")]
    public async Task<IActionResult> GetPlanning(Guid id, [FromServices] IDbContextFactory<ApplicationDbContext> contexts,
        [FromServices] IOptions<JsonOptions> jsonOptions)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var comparisons = Request.Query["contract"] is { Count: 1 } contract && contract[0] == TripStructureOwnerSnapshot.Contract;
            if (!comparisons && Request.Headers.ContainsKey(MobilePhotoProtocol.Context))
                return await MobilePhotoProtocol.RunAsync(HttpContext, _dbContext, 30,
                    (subject, ct) => ReadTripSnapshotAsync(id, contexts, jsonOptions.Value, ct,
                        ownerPrivate: true, photoOwner: subject), planning: true);
            if (comparisons) Response.Headers.CacheControl = "private, no-store";
            var response = await ReadTripSnapshotAsync(id, contexts, jsonOptions.Value, budget.Token,
                ownerPrivate: true, ownerComparisons: comparisons);
            budget.Token.ThrowIfCancellationRequested();
            return response;
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { return FullReadFailure(); }
    }

    /// <summary>Bearer Set/Clear shares the existing credential revalidation and mutation row barriers.</summary>
    [HttpPatch("{tripId:guid}/planning/{kind}/{targetId:guid}")]
    [RequestSizeLimit(262144)]
    public async Task<IActionResult> PatchPlanning(Guid tripId, string kind, Guid targetId, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (Request.Headers.ContainsKey(TripMetadataIdentity.ProofHeader))
            return TripStructureBodies.Invalid().ToActionResult();
        var authority = IncomingApiTokenResolver.ForRequest(HttpContext, _dbContext);
        var user = await authority.ResolveAsync(HttpContext, cancellationToken);
        if (user == null) return Unauthorized();
        try
        {
            return Ok(await new PlanningMutationService(_dbContext).ApplyAsync(tripId, kind, targetId, user.Id, Request.Body,
                token => authority.RevalidateMutationAsync(HttpContext, user.Id, token), cancellationToken));
        }
        catch (TripMetadataMutationRejected error) { return error.ToActionResult(); }
    }

    /// <summary>Issues, executes or looks up a private Planning receipt with the incoming bearer.</summary>
    [HttpPatch("{tripId:guid}/planning/{kind}/{targetId:guid}/receipt")]
    [HttpPost("{tripId:guid}/planning/{kind}/{targetId:guid}/receipt/operations")]
    [HttpGet("{tripId:guid}/planning/{kind}/{targetId:guid}/receipt/operations/{operationId:guid}")]
    [RequestSizeLimit(262144)]
    public Task<IActionResult> ProtectedPlanning(Guid tripId, string kind, Guid targetId, Guid? operationId, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!PlanningReceiptPath.IsExact(Request, false, tripId, kind, targetId, operationId))
            return Task.FromResult(TripStructureBodies.Invalid().ToActionResult());
        return DispatchStructureAsync(tripId, new(kind, targetId), TripMetadataIdentity.PlanningKind, "PATCH", operationId,
            write => new PlanningMutationService(_dbContext).ApplyWithReceiptAsync(write, kind), token);
    }
}

public sealed partial class TripEditorController
{
    /// <summary>Advisory owner-only comparison against one fresh coherent snapshot; check setup is never persisted.</summary>
    [HttpPost("planning/check")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(262144)]
    public async Task<IActionResult> CheckPlanning(Guid tripId, CancellationToken cancellationToken)
    {
        var failure = RequireEditorUser(out var userId);
        if (failure != null) return failure;
        try
        {
            var setup = await JsonSerializer.DeserializeAsync<PlanningCheckSetup>(Request.Body, PlanningCodec.Json, cancellationToken)
                ?? throw new JsonException();
            // Reuse the existing repeatable-read owner graph; no second planning read or public fallback.
            var read = await GetEditorState(tripId, cancellationToken);
            if (read is not OkObjectResult { Value: EditorTripStateDto graph }) return read;
            return Ok(PlanningCheckService.Run(graph, userId!, setup, DateTimeOffset.UtcNow));
        }
        catch (JsonException) { return BadRequest(new { code = "planning-check-invalid", detail = "Supply a supported bounded check setup." }); }
        catch (PlanningValidationException error) { return BadRequest(new { code = "planning-check-invalid", detail = error.Message }); }
    }

    /// <summary>Refuses the retired cookie Planning action regardless of the old dispatch header.</summary>
    [HttpPatch("planning/{kind}/{targetId:guid}")]
    public IActionResult RefuseLegacyPlanning() => PlanningReceiptPath.UpgradeRequired(Response);

    /// <summary>Serves the protected cookie lane after trusted floor-5 admission for mutations.</summary>
    [HttpPatch("planning/{kind}/{targetId:guid}/receipt")]
    [HttpPost("planning/{kind}/{targetId:guid}/receipt/operations")]
    [HttpGet("planning/{kind}/{targetId:guid}/receipt/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    [RequestSizeLimit(262144)]
    public Task<IActionResult> ProtectedPlanning(Guid tripId, string kind, Guid targetId, Guid? operationId, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!HttpMethods.IsGet(Request.Method) && !TripDispatchIngressMiddleware.IsPlanningVerified(HttpContext))
            return Task.FromResult(PlanningReceiptPath.UpgradeRequired(Response));
        if (!PlanningReceiptPath.IsExact(Request, true, tripId, kind, targetId, operationId))
            return Task.FromResult(TripStructureBodies.Invalid().ToActionResult());
        return DispatchStructureAsync(tripId, new(kind, targetId), TripMetadataIdentity.PlanningKind, "PATCH", operationId,
            write => new PlanningMutationService(_dbContext).ApplyWithReceiptAsync(write, kind), token);
    }
}

/// <summary>Canonical Planning receipt routes and the fixed legacy lane refusal.</summary>
internal static class PlanningReceiptPath
{
    /// <summary>Binds the literal method, raw path and typed identity before dispatch.</summary>
    internal static bool IsExact(HttpRequest request, bool web, Guid trip, string kind, Guid target, Guid? operation)
    {
        if (kind is not ("trip" or "region" or "place" or "area" or "segment") || kind == "trip" && trip != target)
            return false;
        var path = $"/api/trips/{trip:D}/{(web ? "editor/" : "")}planning/{kind}/{target:D}/receipt";
        var suffix = request.Method switch
        {
            "GET" when operation.HasValue => $"/operations/{operation:D}",
            "POST" => "/operations",
            "PATCH" => "",
            _ => null
        };
        var raw = request.HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        return suffix != null && !request.QueryString.HasValue && request.Path.Value == path + suffix
            && (string.IsNullOrEmpty(raw) || raw == request.PathBase + path + suffix);
    }

    /// <summary>Uses the same private fixed problem as the retained ingress refusal.</summary>
    internal static IActionResult UpgradeRequired(HttpResponse response)
    {
        response.Headers.CacheControl = "private, no-store";
        return new ObjectResult(new { status = 409, code = "trip-write-upgrade-required" }) { StatusCode = 409 };
    }
}
