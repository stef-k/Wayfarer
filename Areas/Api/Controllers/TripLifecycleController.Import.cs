using Microsoft.AspNetCore.Mvc;
using Wayfarer.Middleware;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripLifecycleController
{
    /// <summary>Issues for an enabled native upload and the exact owned target, when replacing.</summary>
    [HttpPost("kml-import/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueImport(CancellationToken token) => WithBearerAsync(TripLifecycleImportRoutes.Kind, async (operations, owner) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        var routes = new TripLifecycleImportRoutes(db, HttpContext, owner, web: false);
        return Ok(await operations.IssueAsync(body, routes.EligibleAsync, token));
    }, token);

    /// <summary>Creates, recognizes a duplicate or replaces an owned native Trip under the original permit.</summary>
    [HttpPost("kml-import/write"), UserFileUpload]
    public Task<IActionResult> WriteImport() => WithBearerAsync(TripLifecycleImportRoutes.Kind, (operations, owner) =>
        new TripLifecycleImportRoutes(db, HttpContext, owner, web: false).WriteAsync(operations, HttpContext.RequestAborted), HttpContext.RequestAborted);

    /// <summary>Recovers the native upload effect without requiring the original file or review permit.</summary>
    [HttpGet("kml-import/operations/{operationId:guid}")]
    public Task<IActionResult> LookupImport(Guid operationId, CancellationToken token) =>
        LookupBearerAsync(TripLifecycleImportRoutes.Kind, operationId, token);
}

public sealed partial class TripLifecycleWebController
{
    /// <summary>Issues for an enabled Web upload and any current owned replacement target.</summary>
    [HttpPost("kml-import/operations"), ValidateAntiForgeryToken, RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueImport(CancellationToken token) => IssueAsync(TripLifecycleImportRoutes.Kind, token);

    /// <summary>Creates or reconciles native and generic uploads through the existing Web upload admission.</summary>
    [HttpPost("kml-import/write"), ValidateAntiForgeryToken, UserFileUpload]
    public Task<IActionResult> WriteImport() => DispatchAsync(TripLifecycleImportRoutes.Kind, true, (operations, owner) =>
        new TripLifecycleImportRoutes(db, HttpContext, owner, web: true).WriteAsync(operations, HttpContext.RequestAborted));

    /// <summary>Recovers the original Web upload from the current same-account cookie.</summary>
    [HttpGet("kml-import/operations/{operationId:guid}")]
    public Task<IActionResult> LookupImport(Guid operationId, CancellationToken token) =>
        LookupAsync(TripLifecycleImportRoutes.Kind, operationId, token);
}
