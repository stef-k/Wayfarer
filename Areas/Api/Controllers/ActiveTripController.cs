using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Account-wide Active Trip and independent, proof-qualified historical lookup.</summary>
[ApiController, Area("Api"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ActiveTripController(ApplicationDbContext db, IDbContextFactory<ApplicationDbContext> contexts,
    ILogger<ActiveTripController> logger) : ControllerBase
{
    /// <summary>Only the strict incoming bearer credential can authorize this adapter.</summary>
    [HttpGet("/api/trips/active"), HttpGet("/api/trips/active/operations/{operationId:guid}")]
    [HttpPost("/api/trips/active/operations"), HttpPut("/api/trips/active")]
    public Task<IActionResult> Bearer([FromRoute] Guid? operationId, CancellationToken token) => DispatchAsync(false, operationId, token);

    /// <summary>The authenticated owner cookie and its antiforgery pair protect Web changes.</summary>
    [Authorize(AuthenticationSchemes = "Identity.Application", Roles = "User"), AutoValidateAntiforgeryToken]
    [HttpGet("/api/web/trips/active"), HttpGet("/api/web/trips/active/operations/{operationId:guid}")]
    [HttpPost("/api/web/trips/active/operations"), HttpPut("/api/web/trips/active")]
    public Task<IActionResult> Web([FromRoute] Guid? operationId, CancellationToken token) => DispatchAsync(true, operationId, token);

    /// <summary>Resolves current authority and preserves exact bytes throughout both adapters.</summary>
    private async Task<IActionResult> DispatchAsync(bool web, Guid? operationId, CancellationToken token)
    {
        try
        {
            var owner = web ? User.FindFirstValue(ClaimTypes.NameIdentifier)
                : (await MobileBearer.ResolveAsync(HttpContext, db, token))?.Id;
            if (owner == null) return Unauthorized(new { code = "mutation-authority-unavailable" });
            var adapter = web ? "web" : "bearer";
            Func<ApplicationUser, CancellationToken, Task<bool>> credential = web
                ? TripMetadataReceiptRoutes.CookieCredential(HttpContext)
                : (_, ct) => IncomingApiTokenResolver.ForRequest(HttpContext, db).RevalidateMutationAsync(HttpContext, owner, ct);
            var proofs = HttpContext.RequestServices.GetRequiredService<TripMetadataProofs>();
            var operations = new TripLifecycleOperations(db, proofs, owner, adapter, ActiveTripChange.Kind, credential, contexts);
            var selection = new ActiveTripSelection(db, owner);
            if (HttpMethods.IsGet(Request.Method) && operationId == null)
            {
                await using var tx = await db.Database.BeginTransactionAsync(token);
                await operations.RequireActiveAsync(token);
                var snapshot = await selection.ReadAsync(token);
                await tx.CommitAsync(token);
                Response.Headers["X-Wayfarer-Account"] = owner;
                return Ok(snapshot);
            }
            var store = new TripMetadataReceiptStore(db);
            if (HttpMethods.IsPost(Request.Method))
            {
                var body = await ReadBodyAsync(token);
                ActiveTripChange.Parse(body);
                await using var tx = await db.Database.BeginTransactionAsync(token);
                await operations.RequireActiveAsync(token);
                var admission = await store.AdmissionAsync(token);
                if (admission.Now < admission.Cutoff) throw TripMetadataOperations.Unavailable();
                var identity = new TripMetadataIdentity(ActiveTripChange.Contract, owner, adapter, ActiveTripChange.Kind,
                    Guid.Empty, ActiveTripChange.Digest(owner, adapter, body), Guid.NewGuid(), admission.Now.AddMinutes(15));
                var proof = proofs.Protect(identity, admission.Authority);
                await tx.CommitAsync(token);
                return Ok(new { identity.OperationId, proof, identity.RequestDigest, identity.ExecuteBeforeUtc });
            }

            var permit = await VerifyAsync(owner, adapter, operationId, proofs, store, token);
            TripMetadataEvidence evidence;
            if (HttpMethods.IsGet(Request.Method)) evidence = await operations.ObserveAsync(permit, token);
            else
            {
                var bytes = await ReadBodyAsync(token);
                if (ActiveTripChange.Digest(owner, adapter, bytes) != permit.Identity.RequestDigest)
                    return Conflict(new { code = "trip-attempt-digest-mismatch" });
                var change = ActiveTripChange.Parse(bytes);
                (evidence, _) = await operations.ExecuteAsync(permit, IsolationLevel.ReadCommitted,
                    ct => selection.ApplyAsync(change, operations.RequireActiveAsync, ct), token);
            }
            var status = HttpMethods.IsGet(Request.Method) ? 200 : evidence.LifecycleStatus ?? 200;
            return StatusCode(status, new { permit.Identity.OperationId, permit.Identity.RequestDigest,
                evidence.State, evidence.Code, selectionAtCommit = evidence.Result });
        }
        catch (TripMetadataMutationRejected error) { return StatusCode(error.Status, new { code = error.Code }); }
        catch (Exception error) when (error is NpgsqlException or DbUpdateException or TimeoutException or IOException)
        {
            logger.LogWarning("Active Trip operation unavailable ({ErrorType}).", error.GetType().Name);
            return StatusCode(503, new { code = "trip-attempt-unavailable" });
        }
    }

    /// <summary>Verifies the proof purpose, actor, adapter and lookup identity before accessing the ledger.</summary>
    private async Task<TripMetadataPermit> VerifyAsync(string owner, string adapter, Guid? operationId,
        TripMetadataProofs proofs, TripMetadataReceiptStore store, CancellationToken token)
    {
        var header = Request.Headers[TripMetadataIdentity.ProofHeader];
        if (header.Count == 0) throw new TripMetadataMutationRejected(400, "active-trip-proof-required", "Missing proof.");
        if (header.Count != 1 || header[0] is not { Length: > 0 and <= 4096 } proof)
            throw new TripMetadataMutationRejected(409, "trip-attempt-unverifiable", "Invalid proof.");
        var sample = await store.AdmissionAsync(token);
        var identity = proofs.Verify(proof, sample.Authority);
        if (identity.Contract != ActiveTripChange.Contract || identity.Kind != ActiveTripChange.Kind
            || identity.SubjectId != owner || identity.Adapter != adapter || operationId.HasValue && identity.OperationId != operationId)
            throw new TripMetadataMutationRejected(409, "trip-attempt-mismatch", "The permit belongs to a different request.");
        return new(identity, sample.Authority);
    }

    /// <summary>Consumes the exact unencoded UTF-8 input to the permit digest.</summary>
    private async Task<byte[]> ReadBodyAsync(CancellationToken token)
    {
        if (!Request.HasJsonContentType() || Request.Headers.ContainsKey("Content-Encoding")) throw ActiveTripChange.Invalid();
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, token);
        return buffer.ToArray();
    }
}
