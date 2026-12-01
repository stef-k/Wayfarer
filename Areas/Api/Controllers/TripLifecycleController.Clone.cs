using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripLifecycleController
{
    private const string CloneKind = "clone";

    /// <summary>Issues a bearer clone permit for a currently eligible public source.</summary>
    [HttpPost("clone/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueClone(CancellationToken token) => WithBearerAsync(CloneKind, async (operations, owner) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        return Ok(await operations.IssueAsync(body, (scope, ct) => TripLifecycleCloneEligibility.RequireAsync(db, scope, owner, ct), token));
    }, token);

    /// <summary>Commits or replays only the bound public-source clone.</summary>
    [HttpPost("clone/write"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteClone(CancellationToken token) => WithBearerAsync(CloneKind, async (operations, owner) =>
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        var payload = TripLifecycleWire.ReadObject(body, "receiptContract", "sourceTripId");
        if (TripLifecycleWire.ReadString(payload, "receiptContract") != TripLifecycleWire.Contract)
            throw TripLifecycleWire.Invalid();
        var source = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(payload, "sourceTripId"));
        operations.RequireInput(permit, [source], "json", body);
        var (evidence, _) = await operations.ExecuteAsync(permit, IsolationLevel.RepeatableRead, ct =>
            new TripCloneCoordinator(db).CloneProtectedAsync(source, owner, false, operations.RequireActiveAsync, null, ct), token);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    }, token);

    /// <summary>Recovers the exact cloned identity even if the source is no longer public.</summary>
    [HttpGet("clone/operations/{operationId:guid}")]
    public Task<IActionResult> LookupClone(Guid operationId, CancellationToken token) => LookupBearerAsync(CloneKind, operationId, token);
}

/// <summary>Effect-free clone issuance shared by cookie and bearer adapters.</summary>
internal static class TripLifecycleCloneEligibility
{
    /// <summary>Requires an active public source and its reuse grant unless already owned by the caller.</summary>
    internal static async Task RequireAsync(ApplicationDbContext db, Guid?[] scope, string owner, CancellationToken token)
    {
        if (scope is not [Guid source]) throw TripLifecycleWire.Invalid();
        if (!await db.Trips.AnyAsync(t => t.Id == source && t.IsPublic && t.User.IsActive
            && (t.UserId == owner || t.ContributionPolicy == "CC-BY-4.0" || t.ContributionPolicy == "CC0-1.0"), token))
            throw TripMetadataMutationService.MissingTrip();
    }
}
