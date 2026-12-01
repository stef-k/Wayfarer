using Microsoft.AspNetCore.Mvc;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripLifecycleController
{
    private const string VersionKind = "version";
    private const string StartKind = "compose-start";
    private const string FinishKind = "compose-finish";
    private const string ApplyKind = "compose-apply";
    private const string CopyKind = "copy";

    /// <summary>Issues a Version permit after checking the active caller owns A.</summary>
    [HttpPost("version/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueVersion(CancellationToken token) => IssueConstructionAsync(VersionKind, token);

    /// <summary>Issues a Start permit after checking current eligibility of the frozen pair.</summary>
    [HttpPost("compose-start/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueStart(CancellationToken token) => IssueConstructionAsync(StartKind, token);

    /// <summary>Constructs or replays an independent private version and its origin.</summary>
    [HttpPost("version/write"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteVersion(CancellationToken token) => WriteConstructionAsync(VersionKind, token);

    /// <summary>Constructs or replays an independent private Trip with a comparison workspace.</summary>
    [HttpPost("compose-start/write"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteStart(CancellationToken token) => WriteConstructionAsync(StartKind, token);

    /// <summary>Observes the original version independently of the current source or destination.</summary>
    [HttpGet("version/operations/{operationId:guid}")]
    public Task<IActionResult> LookupVersion(Guid operationId, CancellationToken token) =>
        LookupBearerAsync(VersionKind, operationId, token);

    /// <summary>Observes the original construction independently of the current comparison.</summary>
    [HttpGet("compose-start/operations/{operationId:guid}")]
    public Task<IActionResult> LookupStart(Guid operationId, CancellationToken token) =>
        LookupBearerAsync(StartKind, operationId, token);

    /// <summary>Issues a close permit only for an open comparison with its current owned destination.</summary>
    [HttpPost("compose-finish/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueFinish(CancellationToken token) => IssueConstructionAsync(FinishKind, token);

    /// <summary>Finishes or replays the exact confirmed workspace close under the receipt transaction.</summary>
    [HttpPost("compose-finish/write"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteFinish(CancellationToken token) => WriteConstructionAsync(FinishKind, token);

    /// <summary>Recovers the committed Finish after its captured payload has been purged.</summary>
    [HttpGet("compose-finish/operations/{operationId:guid}")]
    public Task<IActionResult> LookupFinish(Guid operationId, CancellationToken token) =>
        LookupBearerAsync(FinishKind, operationId, token);

    /// <summary>Issues a bearer operation for one open comparison.</summary>
    [HttpPost("compose-apply/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueApply(CancellationToken token) => IssueConstructionAsync(ApplyKind, token);

    /// <summary>Issues a bearer operation for the exact eligible Copy pair.</summary>
    [HttpPost("copy/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueCopy(CancellationToken token) => IssueConstructionAsync(CopyKind, token);

    /// <summary>Stages one protected comparison action and its persisted mapping changes.</summary>
    [HttpPost("compose-apply/write"), RequestSizeLimit(TripLifecycleWire.ActionLimit)]
    public Task<IActionResult> WriteApply(CancellationToken token) => WriteSelectionAsync(ApplyKind, token);

    /// <summary>Stages one protected live Copy and its transient typed outcomes.</summary>
    [HttpPost("copy/write"), RequestSizeLimit(TripLifecycleWire.ActionLimit)]
    public Task<IActionResult> WriteCopy(CancellationToken token) => WriteSelectionAsync(CopyKind, token);

    /// <summary>Recovers Apply receipt or page bytes even after Finish.</summary>
    [HttpGet("compose-apply/operations/{operationId:guid}")]
    public Task<IActionResult> LookupApply(Guid operationId, CancellationToken token) => LookupBearerAsync(ApplyKind, operationId, token);

    /// <summary>Recovers Copy receipt or page bytes independently of either Trip.</summary>
    [HttpGet("copy/operations/{operationId:guid}")]
    public Task<IActionResult> LookupCopy(Guid operationId, CancellationToken token) => LookupBearerAsync(CopyKind, operationId, token);

    /// <summary>Uses the currently eligible ordered scope for effect-free issuance.</summary>
    private Task<IActionResult> IssueConstructionAsync(string kind, CancellationToken token) => WithBearerAsync(kind, async (operations, owner) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        return Ok(await operations.IssueAsync(body, (scope, ct) => kind is ApplyKind or CopyKind
            ? new TripLifecycleSelectionRoutes(db, HttpContext.RequestServices, owner, kind).EligibleAsync(scope, ct)
            : TripLifecycleCompositionRoutes.EligibleAsync(db, kind, scope, owner, ct), token));
    }, token);

    /// <summary>Uses Retry-safe operation ownership before the version/comparison owner starts its domain work.</summary>
    private Task<IActionResult> WriteConstructionAsync(string kind, CancellationToken token) => WithBearerAsync(kind, async (operations, owner) =>
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        var (scope, apply, isolation) = TripLifecycleCompositionRoutes.Write(db, kind, body, owner, web: false, operations.RequireActiveAsync);
        operations.RequireInput(permit, scope, "json", body);
        var (evidence, _) = await operations.ExecuteAsync(permit, isolation, apply, token);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    }, token);

    /// <summary>Runs a frozen action through the existing Serializable owner and post-commit freshness boundary.</summary>
    private Task<IActionResult> WriteSelectionAsync(string kind, CancellationToken token) => WithBearerAsync(kind, (operations, owner) =>
        new TripLifecycleSelectionRoutes(db, HttpContext.RequestServices, owner, kind).DispatchAsync(Request, operations, token), token);
}
