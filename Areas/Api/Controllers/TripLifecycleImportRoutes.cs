using System.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Shares exact multipart input, issuance policy and post-commit publication across import adapters.</summary>
internal sealed class TripLifecycleImportRoutes(ApplicationDbContext db, HttpContext context, string owner, bool web)
{
    internal const string Kind = "kml-import";

    /// <summary>Requires enabled upload policy and any currently owned replacement target before issuing.</summary>
    internal async Task EligibleAsync(Guid?[] scope, CancellationToken token)
    {
        if (scope.Length != 1) throw TripLifecycleWire.Invalid();
        var settings = context.RequestServices.GetRequiredService<IApplicationSettingsService>().GetSettings();
        if (UploadRequestPolicy.EffectiveBytes(settings.UploadSizeLimitMB) == 0)
            throw new TripMetadataMutationRejected(403, "uploads-disabled", "File uploads are disabled.");
        if (scope[0] is Guid target && !await db.Trips.AnyAsync(t => t.Id == target && t.UserId == owner, token))
            throw TripMetadataMutationService.MissingTrip();
    }

    /// <summary>Verifies exact file and choice bytes before the import owner, and recovers before classifying a replay.</summary>
    internal async Task<IActionResult> WriteAsync(TripLifecycleOperations operations, CancellationToken token)
    {
        var request = context.Request;
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(request), null, token);
        var settings = context.RequestServices.GetRequiredService<IOptions<FormOptions>>().Value;
        var frozen = await TripLifecycleMultipart.ReadAsync(request, settings, token);
        operations.RequireInput(permit, [frozen.Target], "multipart", frozen.Frames);
        var service = context.RequestServices.GetRequiredService<ITripImportService>() as TripImportService
            ?? throw TripMetadataOperations.Unavailable();
        var (evidence, committed) = await operations.ExecuteAsync(permit, IsolationLevel.ReadCommitted, ct =>
            service.ImportProtectedAsync(frozen, owner, web, operations.RequireActiveAsync, ct), token);
        if (committed && !web && evidence.State == "applied" && evidence.Result is { } result)
            await PublishAsync(result.GetProperty("tripId").GetGuid(), result.GetProperty("updatedAtUtc").GetDateTime(), token);
        return new ObjectResult(evidence.Envelope(permit.Identity)) { StatusCode = evidence.LifecycleStatus ?? 200 };
    }

    /// <summary>Preserves the native import owner's current inspection and derived work after commit only.</summary>
    private async Task PublishAsync(Guid id, DateTime updated, CancellationToken token)
    {
        var services = context.RequestServices;
        var logger = services.GetRequiredService<ILogger<TripLifecycleImportRoutes>>();
        try
        {
            if (!await db.Trips.AnyAsync(t => t.Id == id && t.UserId == owner, token)) return;
        }
        catch (Exception error)
        {
            logger.LogWarning("Committed import {TripId}: current inspection failed with {ExceptionType}.", id, error.GetType().Name);
            return;
        }
        try { services.GetRequiredService<ITripMapThumbnailGenerator>().InvalidateThumbnails(id, updated); }
        catch (Exception error) { logger.LogWarning("Committed import {TripId}: thumbnail invalidation failed with {ExceptionType}.", id, error.GetType().Name); }
        try { await services.GetRequiredService<ICacheWarmupScheduler>().ScheduleWarmupAsync(id); }
        catch (Exception error) { logger.LogWarning("Committed import {TripId}: warm-up scheduling failed with {ExceptionType}.", id, error.GetType().Name); }
    }
}
