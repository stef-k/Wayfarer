using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Models;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripLifecycleController
{
    private const string VersionKind = "version";
    private const string StartKind = "compose-start";
    private const string FinishKind = "compose-finish";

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
    public Task<IActionResult> IssueFinish(CancellationToken token) => WithBearerAsync(FinishKind, async (operations, owner) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        return Ok(await operations.IssueAsync(body, (scope, ct) => RequireOpenWorkspaceAsync(scope, owner, ct), token));
    }, token);

    /// <summary>Finishes or replays the exact confirmed workspace close under the receipt transaction.</summary>
    [HttpPost("compose-finish/write"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteFinish(CancellationToken token) => WithBearerAsync(FinishKind, async (operations, owner) =>
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        var input = TripLifecycleWire.ReadObject(body, "receiptContract", "compositionId");
        if (TripLifecycleWire.ReadString(input, "receiptContract") != TripLifecycleWire.Contract) throw TripLifecycleWire.Invalid();
        var id = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(input, "compositionId"));
        operations.RequireInput(permit, [id], "json", body);
        var (evidence, _) = await operations.ExecuteAsync(permit, IsolationLevel.ReadCommitted, ct =>
            new TripCompositionService(db).FinishProtectedAsync(owner, id, operations.RequireActiveAsync, ct), token);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    }, token);

    /// <summary>Recovers the committed Finish after its captured payload has been purged.</summary>
    [HttpGet("compose-finish/operations/{operationId:guid}")]
    public Task<IActionResult> LookupFinish(Guid operationId, CancellationToken token) =>
        LookupBearerAsync(FinishKind, operationId, token);

    /// <summary>Uses the currently eligible ordered scope for effect-free issuance.</summary>
    private Task<IActionResult> IssueConstructionAsync(string kind, CancellationToken token) => WithBearerAsync(kind, async (operations, owner) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        return Ok(await operations.IssueAsync(body, (scope, ct) => RequireSourcesAsync(scope, owner, kind == StartKind, ct), token));
    }, token);

    /// <summary>Uses Retry-safe operation ownership before the version/comparison owner starts its domain work.</summary>
    private Task<IActionResult> WriteConstructionAsync(string kind, CancellationToken token) => WithBearerAsync(kind, async (operations, owner) =>
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        var input = TripLifecycleConstruction.Read(body, kind == StartKind);
        Guid?[] scope = input.SourceB.HasValue ? [input.SourceA, input.SourceB] : [input.SourceA];
        operations.RequireInput(permit, scope, "json", body);
        var (evidence, _) = await operations.ExecuteAsync(permit, IsolationLevel.RepeatableRead, ct =>
            new TripCompositionService(db).CreateProtectedAsync(owner, input.SourceA, input.SourceB,
                input.Name, input.ChangeNote, input.KeepPlanning, operations.RequireActiveAsync, false, ct), token);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    }, token);

    /// <summary>Checks active ownership of A and an active owned or reusable B.</summary>
    private async Task RequireSourcesAsync(Guid?[] scope, string owner, bool start, CancellationToken token)
    {
        if (scope.Length != (start ? 2 : 1) || scope.Any(id => !id.HasValue)) throw TripLifecycleWire.Invalid();
        var sourceA = scope[0];
        var sourceB = start ? scope[1] : null;
        if (!await db.Trips.AnyAsync(t => t.Id == sourceA && t.UserId == owner && t.User.IsActive, token)
            || sourceB.HasValue && !await db.Trips.AnyAsync(t => t.Id == sourceB && t.User.IsActive
                && (t.UserId == owner || t.IsPublic && (t.ContributionPolicy == "CC-BY-4.0" || t.ContributionPolicy == "CC0-1.0")), token))
            throw new TripMetadataMutationRejected(404, "composition-unavailable", "The requested Trip or composition is unavailable.");
    }

    /// <summary>Conceals closed, missing or foreign comparison scope at issuance.</summary>
    private async Task RequireOpenWorkspaceAsync(Guid?[] scope, string owner, CancellationToken token)
    {
        if (scope is not [Guid id]) throw TripLifecycleWire.Invalid();
        var exists = await (from workspace in db.Set<TripComposition>()
            join trip in db.Trips on workspace.TripId equals trip.Id
            where workspace.Id == id && workspace.UserId == owner && trip.UserId == owner && workspace.FinishedAt == null
            select workspace.Id).AnyAsync(token);
        if (!exists) throw new TripMetadataMutationRejected(404, "composition-unavailable", "The requested Trip or composition is unavailable.");
    }
}
