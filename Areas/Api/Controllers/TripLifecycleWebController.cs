using Microsoft.AspNetCore.DataProtection;
using Wayfarer.Services.TripPhotos;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Wayfarer.Middleware;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Cookie lifecycle shell writes and exact-proof lookup with independent current account authority.</summary>
[ApiController, Area("Api"), Authorize(AuthenticationSchemes = "Identity.Application"), Route("api/trip-lifecycle/web")]
public sealed partial class TripLifecycleWebController(ApplicationDbContext db, IDbContextFactory<ApplicationDbContext> contexts,
    IOptions<FormOptions> formOptions, ILogger<TripLifecycleWebController> logger) : ControllerBase
{
    private const string Create = "trip-create";
    private const string Delete = "trip-delete";
    private const string Clone = "clone";
    private static readonly string[] CreateFields =
        ["receiptContract", "Id", "Name", "Notes", "IsPublic", "ShareProgressEnabled", "CenterLat", "CenterLon", "Zoom", "CoverImageUrl", "submitAction"];
    private static readonly string[] DeleteFields = ["receiptContract", "id", "tripInstanceId", "returnMode"];
    private static readonly string[] DeleteReviewFields = [.. DeleteFields, "photoLossToken"];
    private static readonly string[] CloneFields = ["receiptContract", "id"];

    /// <summary>Returns the current owned Trip's instance for an explicit confirmation.</summary>
    [HttpGet("~/User/Trip/DeleteConfirmation/{id:guid}"), Authorize(Roles = "User")]
    public async Task<IActionResult> DeleteConfirmation(Guid id, CancellationToken token)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (owner == null) return Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var credential = TripMetadataReceiptRoutes.CookieCredential(HttpContext);
        try { await TripMetadataOperations.RequireActiveAsync(db, owner, credential, token); }
        catch (TripMetadataMutationRejected refusal) { return refusal.ToActionResult(); }
        var match = await db.Trips.Where(trip => trip.Id == id && trip.UserId == owner)
            .Select(trip => new { trip.Id, trip.TripInstanceId, trip.Name }).SingleOrDefaultAsync(token);
        if (match == null) return NotFound();
        var photos = await PlanningPhotoLoss.ReadAsync(db, id, token, rootGallery: true);
        return Ok(new { match.Id, match.TripInstanceId, match.Name, PhotoLoss = PlanningPhotoLoss.Describe(photos),
            PhotoLossToken = PhotoDeleteApproval().Issue(owner, id, match.TripInstanceId, photos) });
    }

    /// <summary>Separate proof purpose from the recoverable operation permit.</summary>
    private TripDeletePhotoApproval PhotoDeleteApproval() =>
        new(HttpContext.RequestServices.GetRequiredService<IDataProtectionProvider>());

    /// <summary>Issues a Web shell permit without allocating a destination ID.</summary>
    [HttpPost("trip-create/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueCreate(CancellationToken token) => IssueAsync(Create, token);

    /// <summary>Issues a Delete permit for the currently confirmed instance of an owned Trip.</summary>
    [HttpPost("trip-delete/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueDelete(CancellationToken token) => IssueAsync(Delete, token);

    /// <summary>Writes the frozen form and produces one receipt for the resulting shell.</summary>
    [HttpPost("trip-create/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    public Task<IActionResult> WriteCreate() => DispatchAsync(Create, true, async (operations, owner) =>
    {
        // Model binding must not consume the form before its exact wire values are checked.
        var token = HttpContext.RequestAborted;
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var form = await ReadFormAsync(CreateFields, token);
        operations.RequireInput(permit, [], "form", form.Frames(CreateFields));
        var (trip, continuation) = ReadShell(form);
        var (evidence, committed) = await operations.ExecuteAsync(permit, IsolationLevel.ReadCommitted, async ct =>
        {
            await LocationDeletionFence.AcquireAsync(db, owner, ct);
            await operations.RequireActiveAsync(ct);
            if (trip.Id != Guid.Empty && await db.Trips.AnyAsync(t => t.Id == trip.Id, ct))
                throw new TripMetadataMutationRejected(409, "mutation-base-stale", "The requested Trip identifier is unavailable.");
            try { await TripShellCreation.SaveAsync(db, trip, owner, ct); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, TableName: "Trips", ConstraintName: "PK_Trips" })
            {
                throw new TripMetadataMutationRejected(409, "mutation-base-stale", "The requested Trip identifier is unavailable.");
            }
            return await TripShellCreation.ProjectAsync(db, trip.Id, continuation, ct);
        }, token);
        if (committed) await RunMaintenanceAsync(() => WarmupAsync(trip), trip.Id);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    });

    /// <summary>Deletes the frozen confirmed Trip instance and its tested cascades once.</summary>
    [HttpPost("trip-delete/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteDelete() => DispatchAsync(Delete, true, async (operations, owner) =>
    {
        // Use the raw form; MVC value providers can collapse names and consume the stream.
        var token = HttpContext.RequestAborted;
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var form = await ReadFormAsync(DeleteReviewFields, token);
        var photoToken = form.Scalar("photoLossToken", optional: true);
        var id = TripLifecycleWire.ScopeId(form.Scalar("id"));
        var instance = TripLifecycleWire.ScopeId(form.Scalar("tripInstanceId"));
        var continuation = form.Scalar("returnMode");
        if (continuation is not ("list" or "index")) throw TripLifecycleWire.Invalid();
        operations.RequireInput(permit, [id, instance], "form", form.Frames(photoToken == null ? DeleteFields : DeleteReviewFields));
        var (evidence, committed) = await operations.ExecuteAsync(permit, IsolationLevel.ReadCommitted, ct =>
            new TripLifecycleDelete(db).ApplyAsync(owner, id, instance, continuation, operations.RequireActiveAsync, ct,
                PhotoDeleteApproval(), photoToken), token);
        if (committed)
        {
            var services = HttpContext.RequestServices;
            await RunMaintenanceAsync(() => services.GetRequiredService<ITripTagService>().RemoveOrphanTagsAsync(), id);
            await RunMaintenanceAsync(() =>
            {
                services.GetRequiredService<ITripMapThumbnailGenerator>().DeleteThumbnails(id);
                return Task.CompletedTask;
            }, id);
        }
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    });

    /// <summary>Recovers an exact Web shell creation under any current role for the same account.</summary>
    [HttpGet("trip-create/operations/{operationId:guid}")]
    public Task<IActionResult> LookupCreate(Guid operationId, CancellationToken token) => LookupAsync(Create, operationId, token);

    /// <summary>Recovers a Delete even after its Trip and workspace have disappeared.</summary>
    [HttpGet("trip-delete/operations/{operationId:guid}")]
    public Task<IActionResult> LookupDelete(Guid operationId, CancellationToken token) => LookupAsync(Delete, operationId, token);

    /// <summary>Issues for the frozen eligible public source, including the already-owned continuation.</summary>
    [HttpPost("clone/operations"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> IssueClone(CancellationToken token) => IssueAsync(Clone, token);

    /// <summary>Creates or replays a private copy and allows a checked already-owned outcome.</summary>
    [HttpPost("clone/write"), Authorize(Roles = "User"), ValidateAntiForgeryToken]
    [RequestSizeLimit(TripLifecycleWire.ConstructionLimit)]
    public Task<IActionResult> WriteClone() => DispatchAsync(Clone, true, async (operations, owner) =>
    {
        var token = HttpContext.RequestAborted;
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), null, token);
        var form = await ReadFormAsync(CloneFields, token);
        var id = TripLifecycleWire.ScopeId(form.Scalar("id"));
        operations.RequireInput(permit, [id], "form", form.Frames(CloneFields));
        TripCloneResult? clone = null;
        var (evidence, committed) = await operations.ExecuteAsync(permit, IsolationLevel.RepeatableRead, ct =>
            new TripCloneCoordinator(db).CloneProtectedAsync(id, owner, true, operations.RequireActiveAsync, result => clone = result, ct), token);
        if (committed && clone is { ClonedTripId: Guid created, RequiresImageWarmup: true })
            await RunMaintenanceAsync(() => HttpContext.RequestServices.GetRequiredService<ICacheWarmupScheduler>()
                .ScheduleWarmupAsync(created, immediate: true), created);
        return StatusCode(evidence.LifecycleStatus ?? 200, evidence.Envelope(permit.Identity));
    });

    /// <summary>Recovers the owned destination even while the original public source is unavailable.</summary>
    [HttpGet("clone/operations/{operationId:guid}")]
    public Task<IActionResult> LookupClone(Guid operationId, CancellationToken token) => LookupAsync(Clone, operationId, token);

    /// <summary>Checks exact current ownership and instance before effect-free Delete issuance.</summary>
    private async Task RequireScopeAsync(string kind, Guid?[] scope, string owner, CancellationToken token)
    {
        if (kind == Create && scope.Length == 0) return;
        if (kind == TripLifecycleImportRoutes.Kind)
        {
            await new TripLifecycleImportRoutes(db, HttpContext, owner, web: true).EligibleAsync(scope, token);
            return;
        }
        if (kind is ApplyKind or CopyKind)
        {
            await new TripLifecycleSelectionRoutes(db, HttpContext.RequestServices, owner, kind).EligibleAsync(scope, token);
            return;
        }
        if (kind is VersionKind or StartKind or FinishKind)
        {
            await TripLifecycleCompositionRoutes.EligibleAsync(db, kind, scope, owner, token);
            return;
        }
        if (kind == Clone)
        {
            await TripLifecycleCloneEligibility.RequireAsync(db, scope, owner, token);
            return;
        }
        if (kind != Delete || scope is not [Guid id, Guid instance]) throw TripLifecycleWire.Invalid();
        if (!await db.Trips.AnyAsync(trip => trip.Id == id && trip.UserId == owner && trip.TripInstanceId == instance, token))
            throw TripMetadataMutationService.MissingTrip();
    }

    /// <summary>Uses the shared permit contract and exact JSON transport for either form writer.</summary>
    private Task<IActionResult> IssueAsync(string kind, CancellationToken token) => DispatchAsync(kind, true, async (operations, owner) =>
    {
        var body = await TripLifecycleWire.ReadJsonAsync(Request, TripLifecycleWire.ConstructionLimit, token);
        return Ok(await operations.IssueAsync(body, (scope, ct) => RequireScopeAsync(kind, scope, owner, ct), token));
    });

    /// <summary>Looks up historical evidence under a current locked cookie stamp, independent of write permission.</summary>
    private Task<IActionResult> LookupAsync(string kind, Guid operation, CancellationToken token) => DispatchAsync(kind, false, async (operations, _) =>
    {
        if (TripLifecycleWire.ScopeId(RouteData.Values["operationId"]?.ToString()) != operation)
            throw TripLifecycleWire.Invalid();
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(Request), operation, token);
        if (TripLifecycleWire.ReadPage(Request) is int page)
            return File(await operations.ReadPageAsync(permit, page, token), "application/json");
        return Ok((await operations.ObserveAsync(permit, token)).Envelope(permit.Identity));
    });

    /// <summary>Checks the active ingress and account before authorizing a protected form writer or lookup.</summary>
    private async Task<IActionResult> DispatchAsync(string kind, bool mutation, Func<TripLifecycleOperations, string, Task<IActionResult>> work)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (owner == null) return Unauthorized();
        if (mutation && !TripDispatchIngressMiddleware.IsLifecycleVerified(HttpContext))
            return PlanningReceiptPath.UpgradeRequired(Response);
        if (mutation && Request.Headers["RequestVerificationToken"].Count != 1)
            return TripLifecycleWire.Invalid().ToActionResult();
        var operations = new TripLifecycleOperations(db, HttpContext.RequestServices.GetRequiredService<TripMetadataProofs>(),
            owner, "web", kind, TripMetadataReceiptRoutes.CookieCredential(HttpContext), contexts);
        try { return await work(operations, owner); }
        catch (TripMetadataMutationRejected refusal) { return refusal.ToActionResult(); }
    }

    /// <summary>Freezes the marker, validates the effect-bearing form fields and leaves antiforgery out of the digest.</summary>
    private async Task<TripLifecycleForm> ReadFormAsync(string[] fields, CancellationToken token)
    {
        var form = await TripLifecycleForm.ReadAsync(Request, formOptions.Value, fields, token);
        return form.Scalar("receiptContract") == TripLifecycleWire.Contract ? form : throw TripLifecycleWire.Invalid();
    }

    /// <summary>Applies shell validation to decoded input after matching the frozen digest.</summary>
    private static (Trip Trip, string Continuation) ReadShell(TripLifecycleForm form)
    {
        var name = form.Scalar("Name");
        var id = form.Scalar("Id", optional: true);
        var cover = form.Scalar("CoverImageUrl", optional: true);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || cover?.Length > 0 && !new UrlAttribute().IsValid(cover))
            throw TripLifecycleWire.Invalid();
        var continuation = form.Scalar("submitAction", optional: true) switch
        {
            null or "save" => "index",
            "save-edit" => "edit",
            _ => throw TripLifecycleWire.Invalid()
        };
        var zoom = form.Scalar("Zoom", optional: true);
        return (new Trip
        {
            Name = name, Id = id == null ? Guid.Empty : ParseId(id), Notes = RichNotes.Normalize(form.Scalar("Notes", optional: true)),
            IsPublic = form.Checkbox("IsPublic"), ShareProgressEnabled = form.Checkbox("ShareProgressEnabled"),
            CenterLat = ParseCoordinate(form.Scalar("CenterLat", optional: true)), CenterLon = ParseCoordinate(form.Scalar("CenterLon", optional: true)),
            Zoom = string.IsNullOrWhiteSpace(zoom) ? null : int.TryParse(zoom, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
                ? level : throw TripLifecycleWire.Invalid(),
            CoverImageUrl = string.IsNullOrWhiteSpace(cover) ? null : cover
        }, continuation);
    }

    /// <summary>Accepts a valid explicitly supplied legacy root ID, including the empty allocation sentinel.</summary>
    private static Guid ParseId(string text) => Guid.TryParse(text, out var id) ? id : throw TripLifecycleWire.Invalid();

    /// <summary>Parses an optional viewport coordinate without any ambient culture.</summary>
    private static double? ParseCoordinate(string? text) => string.IsNullOrWhiteSpace(text) ? null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value : throw TripLifecycleWire.Invalid();

    /// <summary>Reuses the shell's derived image warm-up condition after the first commit.</summary>
    private Task WarmupAsync(Trip trip) =>
        !string.IsNullOrWhiteSpace(trip.CoverImageUrl) || HtmlHelpers.ExtractExternalImageUrls(trip.Notes).Any()
            ? HttpContext.RequestServices.GetRequiredService<ICacheWarmupScheduler>().ScheduleWarmupAsync(trip.Id, immediate: true)
            : Task.CompletedTask;

    /// <summary>Post-commit work can be retried by maintenance without replacing authoritative receipt evidence.</summary>
    private async Task RunMaintenanceAsync(Func<Task> work, Guid id)
    {
        try { await work(); }
        catch (Exception failure) { logger.LogError(failure, "Trip {TripId} committed but post-commit maintenance failed.", id); }
    }
}
