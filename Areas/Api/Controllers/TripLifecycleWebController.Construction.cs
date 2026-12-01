using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripLifecycleWebController
{
    private const string VersionKind = "version";
    private const string StartKind = "compose-start";
    private const string FinishKind = "compose-finish";
    private const string ApplyKind = "compose-apply";
    private const string CopyKind = "copy";

    /// <summary>Issues a cookie Version permit for the currently owned base.</summary>
    [HttpPost("version/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueVersion(CancellationToken token) => IssueAsync(VersionKind, token);

    /// <summary>Issues a cookie Start permit for the currently eligible ordered pair.</summary>
    [HttpPost("compose-start/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueStart(CancellationToken token) => IssueAsync(StartKind, token);

    /// <summary>Issues a cookie Finish permit for one open comparison with its owned destination.</summary>
    [HttpPost("compose-finish/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueFinish(CancellationToken token) => IssueAsync(FinishKind, token);

    /// <summary>Constructs or replays an independent owned Version from its frozen body.</summary>
    [HttpPost("version/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteVersion(CancellationToken token) => WriteConstructionAsync(VersionKind, token);

    /// <summary>Constructs or replays a private comparison and its owned C from the frozen pair.</summary>
    [HttpPost("compose-start/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteStart(CancellationToken token) => WriteConstructionAsync(StartKind, token);

    /// <summary>Closes or replays one explicitly confirmed comparison without requiring an old view.</summary>
    [HttpPost("compose-finish/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteFinish(CancellationToken token) => WriteConstructionAsync(FinishKind, token);

    /// <summary>Recovers the exact version result after it leaves its original page.</summary>
    [HttpGet("version/operations/{operationId:guid}")]
    public Task<IActionResult> LookupVersion(Guid operationId, CancellationToken token) => LookupAsync(VersionKind, operationId, token);

    /// <summary>Recovers the exact Start result even after the comparison is finished.</summary>
    [HttpGet("compose-start/operations/{operationId:guid}")]
    public Task<IActionResult> LookupStart(Guid operationId, CancellationToken token) => LookupAsync(StartKind, operationId, token);

    /// <summary>Recovers historical Finish after captured graph payload is purged.</summary>
    [HttpGet("compose-finish/operations/{operationId:guid}")]
    public Task<IActionResult> LookupFinish(Guid operationId, CancellationToken token) => LookupAsync(FinishKind, operationId, token);

    /// <summary>Issues a cookie Apply permit for an open owned comparison.</summary>
    [HttpPost("compose-apply/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueApply(CancellationToken token) => IssueAsync(ApplyKind, token);

    /// <summary>Issues a cookie Copy permit for the eligible frozen source and destination.</summary>
    [HttpPost("copy/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueCopy(CancellationToken token) => IssueAsync(CopyKind, token);

    /// <summary>Runs an explicitly reviewed cookie action under the shared Serializable owner.</summary>
    [HttpPost("compose-apply/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ActionLimit)]
    public Task<IActionResult> WriteApply(CancellationToken token) => WriteSelectionAsync(ApplyKind, token);

    /// <summary>Copies the reviewed live content under the shared Serializable owner.</summary>
    [HttpPost("copy/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ActionLimit)]
    public Task<IActionResult> WriteCopy(CancellationToken token) => WriteSelectionAsync(CopyKind, token);

    /// <summary>Looks up exact Apply history without reopening the comparison.</summary>
    [HttpGet("compose-apply/operations/{operationId:guid}")]
    public Task<IActionResult> LookupApply(Guid operationId, CancellationToken token) => LookupAsync(ApplyKind, operationId, token);

    /// <summary>Looks up exact Copy history despite subsequent source or destination changes.</summary>
    [HttpGet("copy/operations/{operationId:guid}")]
    public Task<IActionResult> LookupCopy(Guid operationId, CancellationToken token) => LookupAsync(CopyKind, operationId, token);

    /// <summary>Dispatches a protected action after current cookie and ingress admission.</summary>
    private Task<IActionResult> WriteSelectionAsync(string kind, CancellationToken token) => DispatchAsync(kind, true, (operations, owner) =>
        new TripLifecycleSelectionRoutes(db, HttpContext.RequestServices, owner, kind).DispatchAsync(Request, operations, token));

    /// <summary>Dispatches exactly one reviewed construction or close under current cookie authority.</summary>
    private Task<IActionResult> WriteConstructionAsync(string kind, CancellationToken token) => DispatchAsync(kind, true, async (operations, owner) =>
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        var (scope, apply, isolation) = TripLifecycleCompositionRoutes.Write(db, kind, body, owner, web: true, operations.RequireActiveAsync);
        operations.RequireInput(permit, scope, "json", body);
        var (evidence, _) = await operations.ExecuteAsync(permit, isolation, apply, token);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    });
}
