using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Effect-free lifecycle permit issuance, guarded writing, and historical recovery.</summary>
[ApiController, Area("Api"), AllowAnonymous, Route("api/trip-lifecycle/bearer")]
public sealed partial class TripLifecycleController(ApplicationDbContext db, IDbContextFactory<ApplicationDbContext> contexts,
    ICacheWarmupScheduler warmup, ILogger<TripLifecycleController> logger) : ControllerBase
{
    private const string PrivateCreate = "private-create";

    /// <summary>Issues a private-shell permit before a destination ID exists.</summary>
    [HttpPost("private-create/operations"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssuePrivateCreate(CancellationToken token) => WithBearerAsync(PrivateCreate, async (operations, _) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        return Ok(await operations.IssueAsync(body, RequireEmptyScope, token));
    }, token);

    /// <summary>Creates or replays one private owned shell containing only Name and optional Notes.</summary>
    [HttpPost("private-create/write"), RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WritePrivateCreate(CancellationToken token) => WithBearerAsync(PrivateCreate, async (operations, owner) =>
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        operations.RequireInput(permit, [], "json", body);
        var payload = TripLifecycleWire.ReadObject(body, "receiptContract", "name", "notes");
        if (TripLifecycleWire.ReadString(payload, "receiptContract") != TripLifecycleWire.Contract)
            throw TripLifecycleWire.Invalid();
        var name = TripLifecycleWire.ReadString(payload, "name");
        var notes = TripLifecycleWire.ReadOptionalString(payload, "notes");
        var trip = new Trip { Name = name };
        var (evidence, committed) = await operations.ExecuteAsync(permit, IsolationLevel.ReadCommitted, async ct =>
        {
            await LocationDeletionFence.AcquireAsync(db, owner, ct);
            await operations.RequireActiveAsync(ct);
            if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Contains('\0') || notes?.Contains('\0') == true)
                throw TripLifecycleWire.Invalid();
            trip.Notes = RichNotes.Normalize(notes);
            await TripShellCreation.SaveAsync(db, trip, owner, ct);
            return await TripShellCreation.ProjectAsync(db, trip.Id, "none", ct);
        }, token);
        if (committed) await ScheduleShellWarmupAsync(trip);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    }, token);

    /// <summary>Recovers the creation outcome before or after subsequent changes to the Trip.</summary>
    [HttpGet("private-create/operations/{operationId:guid}")]
    public Task<IActionResult> LookupPrivateCreate(Guid operationId, CancellationToken token) =>
        LookupBearerAsync(PrivateCreate, operationId, token);

    /// <summary>Routes both terminal evidence and verified immutable effect pages through the same proof.</summary>
    private Task<IActionResult> LookupBearerAsync(string kind, Guid operationId, CancellationToken token) => WithBearerAsync(kind, async (operations, _) =>
    {
        if (TripLifecycleWire.ScopeId(RouteData.Values["operationId"]?.ToString()) != operationId)
            throw TripLifecycleWire.Invalid();
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), operationId, token);
        if (Request.QueryString.HasValue)
        {
            if (kind == PrivateCreate || Request.Query["page"] is not { Count: 1 } query
                || !int.TryParse(query[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var page)
                || Request.QueryString.Value != "?page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw TripLifecycleWire.Invalid();
            return File(await operations.ReadPageAsync(permit, page, token), "application/json");
        }
        return Ok((await operations.ObserveAsync(permit, token)).Envelope(permit.Identity));
    }, token);

    /// <summary>Requires the actual bearer header and uses the existing locked credential resolver for settlement.</summary>
    private async Task<IActionResult> WithBearerAsync(string kind,
        Func<TripLifecycleOperations, string, Task<IActionResult>> dispatch, CancellationToken token)
    {
        var header = Request.Headers.Authorization;
        if (header.Count != 1 || header[0] is not { } authorization
            || !System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(authorization, out var value)
            || !value.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || value.Parameter is not { Length: > 0 } key || key.Any(ch => char.IsWhiteSpace(ch) || ch == ','))
            return Unauthorized();
        var authority = IncomingApiTokenResolver.ForRequest(HttpContext, db);
        var account = await authority.ResolveTokenAsync(key, RateLimitHelper.GetClientIpAddress(HttpContext), token);
        if (account == null) return Unauthorized();
        var proofs = HttpContext.RequestServices.GetRequiredService<TripMetadataProofs>();
        var operations = new TripLifecycleOperations(db, proofs, account.Id, "bearer", kind,
            (_, ct) => authority.RevalidateMutationAsync(HttpContext, account.Id, ct), contexts);
        try { return await dispatch(operations, account.Id); }
        catch (TripMetadataMutationRejected refusal) { return refusal.ToActionResult(); }
    }

    /// <summary>Checks that issuance binds only the account and frozen request digest.</summary>
    private static Task RequireEmptyScope(Guid?[] scope, CancellationToken _) =>
        scope.Length == 0 ? Task.CompletedTask : throw TripLifecycleWire.Invalid();

    /// <summary>Schedules images only for the committing executor and preserves the committed reply on failure.</summary>
    private async Task ScheduleShellWarmupAsync(Trip trip)
    {
        try
        {
            if (HtmlHelpers.ExtractExternalImageUrls(trip.Notes).Any())
                await warmup.ScheduleWarmupAsync(trip.Id, immediate: true);
        }
        catch (Exception failure)
        {
            logger.LogError(failure, "Trip {TripId} was created but image cache warm-up scheduling failed.", trip.Id);
        }
    }
}
