using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Strict selected-action input and shared dispatch for cookie and bearer Apply and Copy.</summary>
internal sealed class TripLifecycleSelectionRoutes(ApplicationDbContext db, IServiceProvider services, string owner, string kind)
{
    private bool Copy => kind == "copy";

    /// <summary>Runs a frozen action through the Serializable owner and sends cache effects after commit only.</summary>
    internal async Task<IActionResult> DispatchAsync(HttpRequest request, TripLifecycleOperations operations, CancellationToken token)
    {
        var permit = await operations.VerifyAsync(TripLifecycleWire.ReadProof(request), null, token);
        var body = await TripLifecycleWire.ReadJsonAsync(request, TripLifecycleWire.ActionLimit, token);
        var (scope, workspace, action, copy) = Read(body);
        operations.RequireInput(permit, scope, "json", body);
        TripCompositionApplied? saved = null;
        var (evidence, committed) = await operations.ExecuteAsync(permit, IsolationLevel.Serializable, async ct =>
        {
            var result = await ApplyAsync(workspace, action, copy, operations.RequireActiveAsync, ct);
            saved = result.Saved;
            return result.Evidence;
        }, token);
        if (committed) await PublishAsync(saved);
        return new ObjectResult(evidence.Envelope(permit.Identity)) { StatusCode = evidence.LifecycleStatus ?? 200 };
    }

    /// <summary>Requires both current Copy sides or the open owned workspace before effect-free issue.</summary>
    internal async Task EligibleAsync(Guid?[] scope, CancellationToken token)
    {
        if (!Copy)
        {
            await TripLifecycleCompositionRoutes.EligibleAsync(db, "compose-finish", scope, owner, token);
            return;
        }
        if (scope is not [Guid source, Guid destination]) throw TripLifecycleWire.Invalid();
        if (!await db.Trips.AnyAsync(t => t.Id == destination && t.UserId == owner, token)
            || !await db.Trips.AnyAsync(t => t.Id == source && t.User.IsActive
                && (t.UserId == owner || t.IsPublic && (t.ContributionPolicy == "CC-BY-4.0" || t.ContributionPolicy == "CC0-1.0")), token))
            throw TripMetadataMutationService.MissingTrip();
    }

    /// <summary>Preserves the owner's exact nested grammar after removing only the lifecycle transport members.</summary>
    private (Guid?[] Scope, Guid? Workspace, TripCompositionAction? Action, TripCopyRequest? Copy) Read(byte[] body)
    {
        var root = Copy
            ? TripLifecycleWire.ReadObject(body, "receiptContract", "replacementBase", "sourceTripId", "destinationTripId", "context", "originals", "items")
            : TripLifecycleWire.ReadObject(body, "receiptContract", "replacementBase", "compositionId", "source", "items");
        if (TripLifecycleWire.ReadString(root, "receiptContract") != TripLifecycleWire.Contract) throw TripLifecycleWire.Invalid();
        var original = JsonNode.Parse(root.GetRawText())!.AsObject();
        original.Remove("receiptContract");
        try
        {
            if (Copy)
            {
                var source = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(root, "sourceTripId"));
                var destination = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(root, "destinationTripId"));
                return ([source, destination], null, null, TripCompositionInput.ParseCopy(JsonSerializer.SerializeToElement(original)));
            }
            var workspace = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(root, "compositionId"));
            original.Remove("compositionId");
            return ([workspace], workspace, TripCompositionInput.Parse(JsonSerializer.SerializeToElement(original)), null);
        }
        catch (JsonException) { throw TripLifecycleWire.Invalid(); }
    }

    /// <summary>Stages the existing owner and projects its exact receipt and post-commit freshness data.</summary>
    private async Task<(TripLifecycleResult Evidence, TripCompositionApplied Saved)> ApplyAsync(
        Guid? workspace, TripCompositionAction? action, TripCopyRequest? copy, Func<CancellationToken, Task> authority,
        CancellationToken token)
    {
        var lifecycle = services.GetRequiredService<PlaceRegionLifecycleService>();
        var routes = services.GetRequiredService<SegmentAggregateTokenService>();
        var consent = services.GetRequiredService<SegmentRouteClearConfirmation>();
        var icons = TripCompositionInput.Icons(services.GetRequiredService<IWebHostEnvironment>());
        var colors = TripCompositionInput.Colors(services.GetRequiredService<IIconColorProvider>());
        var service = new TripCompositionService(db);
        var items = (copy?.Items ?? action?.Items) ?? throw TripLifecycleWire.Invalid();
        var evidence = new TripLifecycleSelection(db, copy?.SourceTripId, action?.Source ?? "b", items);

        async Task<bool> Credential(CancellationToken ct)
        {
            await authority(ct);
            return true;
        }

        try
        {
            var saved = copy != null
                ? await service.CopyProtectedAsync(owner, copy, lifecycle, routes, consent, icons, colors, Credential, evidence, token)
                : await service.ApplyProtectedAsync(owner, workspace!.Value, action!, lifecycle, routes, consent, icons, colors, Credential, evidence, token);
            return (evidence.Result ?? throw TripMetadataOperations.Unavailable(), saved);
        }
        catch (RegionDeletionRejectedException refusal) { throw new TripMetadataMutationRejected(refusal.Status, refusal.Code, refusal.Message); }
    }

    /// <summary>Applies owner cache effects only for an acknowledged fresh commit.</summary>
    private async Task PublishAsync(TripCompositionApplied? saved)
    {
        if (saved?.PublicChanged != true) return;
        try
        {
            services.GetRequiredService<ITripMapThumbnailGenerator>().InvalidateThumbnails(saved.TripId, saved.UpdatedAt);
            await services.GetRequiredService<ICacheWarmupScheduler>().ScheduleWarmupAsync(saved.TripId);
        }
        catch (Exception failure)
        {
            services.GetRequiredService<ILogger<TripLifecycleSelectionRoutes>>().LogError(failure,
                "Trip {TripId} committed but thumbnail or warm-up scheduling failed.", saved.TripId);
        }
    }
}
