using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Services.ExternalRouting;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;
using static Wayfarer.Services.TripMetadataReceipts.SegmentReceiptMutations;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;
using static Wayfarer.Services.TripMetadataReceipts.TripStructureBodies;

namespace Wayfarer.Services;

/// <summary>Applies the existing editor aggregate rules inside a protected operation's transaction.</summary>
public sealed partial class TripEditorSegmentMutationService
{
    /// <summary>Appends one generated Segment against the final locked anchor and sibling originals.</summary>
    internal async Task<TripStructureResult> CreateWithReceiptAsync(TripStructureWrite write)
    {
        var draft = SegmentReceiptBodies.Draft(write.Payload, create: true);
        var request = draft.Value;
        var mode = await ResolveModeAsync(request.Mode, null, write.Token) ?? throw Invalid();
        if (mode.ProfileId is { } profile) await SegmentRouteReconciler.LockProfilesAsync(_dbContext, [profile], write.Token);
        var anchors = AnchorIds(request);
        await SegmentRouteReconciler.LockPlacesAndRegionsAsync(_dbContext, anchors, write.Token);
        var trip = await LockTripAsync(_dbContext, write);
        var order = await ReadOrderAsync(_dbContext, trip.Id, write.Token);
        if (!order.SequenceEqual(draft.Order!)) throw Stale();
        await CompareAnchorsAsync(write, anchors, draft.Anchors);
        var id = _segmentIdFactory();
        var prior = order.LastOrDefault()?.DisplayOrder ?? 0;
        if (prior == int.MaxValue) throw Invalid();
        var route = BuildProposal(id, request, mode) with
        {
            Measurement = new(mode.Key, mode.ProfileId, EstimatedDurationSource.Automatic, null, AllowUnavailableAutomatic: true)
        };
        await RequireUsableInputsAsync(route, write.Token);
        var creation = new SegmentCreation(id, write.Subject, trip.Id, prior + 1);
        var result = await SegmentRouteReconciler.ReconcileNewLockedAsync(_dbContext, creation, route, write.Token);
        if (!result.Succeeded) throw Invalid();
        await _dbContext.SaveChangesAsync(write.Token);
        var saved = await SegmentReceiptEffects.ReadAsync(_dbContext, id, write.Token);
        if (draft.Duration is { } change)
        {
            var (duration, source) = SegmentDuration.Select(saved, change);
            var tracked = _dbContext.Segments.Local.Single(row => row.Id == id);
            tracked.EstimatedDuration = duration;
            tracked.EstimatedDurationSource = source;
            await _dbContext.SaveChangesAsync(write.Token);
            saved = await SegmentReceiptEffects.ReadAsync(_dbContext, id, write.Token);
        }
        await StampAsync(_dbContext, trip, write.Token);
        return new(true, new
        {
            segment = SegmentReceiptEffects.Project(saved), fieldDigests = SegmentReceiptEffects.Fields(saved, true, true),
            segmentOrder = await ReadOrderAsync(_dbContext, trip.Id, write.Token)
        });
    }

    /// <summary>Prepares and validates the actual clear consequence without changing domain rows.</summary>
    internal async Task<object> PreviewRouteClearAsync(TripStructureWrite incoming, SegmentReceiptTokens tokens)
    {
        var input = ReadWrite(incoming.FrozenBody!, SegmentVersion, "segment-save");
        var write = incoming with { Payload = input.Payload, ReplacementBase = input.ReplacementBase };
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, write.Token);
        var plan = await PrepareSaveAsync(write, tokens);
        await ValidateOrApplyAsync(plan, validateOnly: true, write.Token);
        var confirmation = plan.ClearRequired ? tokens.Issue("clear", ClearFingerprint(write, plan)) : null;
        return new { contract = SegmentVersion, write.TripId, segmentId = write.TargetId, requiresConfirmation = plan.ClearRequired, confirmation };
    }

    /// <summary>Checks consent, saves the selected aggregate effects and captures exact committed material.</summary>
    internal async Task<TripStructureResult> SaveWithReceiptAsync(TripStructureWrite write, SegmentReceiptTokens tokens)
    {
        var plan = await PrepareSaveAsync(write, tokens);
        var fingerprint = plan.ClearRequired ? ClearFingerprint(write, plan) : null;
        if (plan.ClearRequired && write.ClearHeader == null) throw Stale("mutation-review-required");
        if (write.ClearHeader != null && (fingerprint == null || !tokens.Matches("clear", write.ClearHeader, fingerprint)))
            throw Stale("segment-route-clear-confirmation-stale");

        await ValidateOrApplyAsync(plan, validateOnly: false, write.Token);
        var applied = !SegmentRouteReconciler.SameRouteIdentity(plan.Original, plan.Route) || _dbContext.ChangeTracker.HasChanges();
        if (applied)
        {
            await _dbContext.SaveChangesAsync(write.Token);
            await StampAsync(_dbContext, plan.Trip, write.Token);
        }
        if (plan.Binding != null && !_proposalValidator!.IsCurrent(plan.Binding, plan.Request.Proposal!.ProtectedContext))
            throw Stale("route-proposal-invalid-or-expired");
        if (fingerprint != null && !tokens.Matches("clear", write.ClearHeader, fingerprint))
            throw Stale("segment-route-clear-confirmation-stale");
        var saved = await SegmentReceiptEffects.ReadAsync(_dbContext, write.TargetId, write.Token);
        var surviving = saved.Waypoints.Select(row => row.PlaceId).ToHashSet();
        return new(applied, new
        {
            segment = SegmentReceiptEffects.Project(saved),
            fieldDigests = SegmentReceiptEffects.Fields(saved, plan.Route.ApplyTitle, plan.Route.ApplyNotes),
            removedWaypoints = plan.Original.Waypoints.Where(row => !surviving.Contains(row.PlaceId))
                .OrderBy(row => row.PlaceId).Select(Association).ToArray(),
            routeApplication = new
            {
                kind = plan.Binding != null ? "hostedProposal" : plan.ClearRequired ? "confirmedClear" : "submitted",
                proposalId = plan.Binding?.ProposalId
            }
        });
    }

    /// <summary>Samples and locks authority, profiles, target, anchors and Trip before comparing exact originals.</summary>
    private async Task<SegmentReceiptSavePlan> PrepareSaveAsync(TripStructureWrite write, SegmentReceiptTokens tokens)
    {
        var draft = SegmentReceiptBodies.Draft(write.Payload, create: false);
        var request = draft.Value;
        var original = await OwnedRouteAsync(_dbContext, write);
        ExternalRouteProposalBinding? binding = null;
        if (request.Proposal != null)
        {
            if (write.ClearHeader != null || _proposalValidator == null) throw Invalid();
            var authority = await _proposalValidator.LockAuthorityAsync(write.Subject, write.TripId, write.TargetId, request, write.Token);
            if (authority.Error != null) throw ProposalRejection(authority.Error);
            binding = authority.Binding;
        }
        var mode = await ResolveModeAsync(request.Mode, original, write.Token) ?? throw Invalid();
        var profiles = new[] { original.TransportProfileId, mode.ProfileId }.OfType<Guid>().Distinct().ToArray();
        await SegmentRouteReconciler.LockProfilesAsync(_dbContext, profiles, write.Token);
        await SegmentRouteReconciler.LockSegmentAsync(_dbContext, write.TargetId, write.Token);
        var current = await OwnedRouteAsync(_dbContext, write);
        var anchors = AnchorIds(request).Concat(SegmentReceiptEffects.Anchors(current).Select(place => place.Id)).Distinct().Order().ToArray();
        await SegmentRouteReconciler.LockPlacesAndRegionsAsync(_dbContext, anchors, write.Token);
        var trip = await LockTripAsync(_dbContext, write);
        current = await OwnedRouteAsync(_dbContext, write);
        if (!request.IndependentRoute || request.NotesIntent != null)
            await TripReplacement.RequireAsync(_dbContext, trip, write.ReplacementBase, true, write.Token);
        var places = await CompareAnchorsAsync(write, anchors, draft.Anchors);
        RequireOriginal(write, request, current);
        if (current.TransportProfileId != original.TransportProfileId
            || (await ResolveModeAsync(request.Mode, current, write.Token)) != mode) throw Stale();

        var clear = RequiresRouteClearConfirmation(current, request);
        if (binding != null)
        {
            if (clear) throw Invalid();
            if (await _proposalValidator!.ValidateFinalAsync(binding, current, request, mode.ProfileId, write.Token) is { } error)
                throw ProposalRejection(error);
        }
        var final = clear ? request with
        {
            Route = null, WaypointRouteVertexIndices = request.WaypointRouteVertexIndices.Select(_ => (int?)null).ToArray()
        } : request;
        if (draft.DurationToken is { } durationToken) SegmentDuration.RequireOriginal(durationToken, current, tokens);

        var route = BuildProposal(current.Id, final, mode);
        var sameRoute = !clear && binding == null && HasSameSavedInputs(current, route);
        route = await PrepareProtectedMeasurementsAsync(current, route, places, binding, draft.Duration, sameRoute, write.Token);
        return new(trip, current, request, route, clear, binding, sameRoute);
    }

    /// <summary>Validates the dialect's scoped token before comparing it and the selected scalar originals to locked storage.</summary>
    private void RequireOriginal(TripStructureWrite write, EditorSegmentSaveRequest request, Segment current)
    {
        bool matches;
        if (request.IndependentRoute)
        {
            if (!_aggregateTokens.TryReadRoute(request.OriginalRouteToken, write.Subject, write.TripId, current.Id, out var fingerprint))
                throw Invalid();
            matches = fingerprint == SegmentAggregateTokenService.RouteFingerprint(current);
        }
        else
        {
            if (!_aggregateTokens.TryRead(request.AggregateConcurrencyToken, write.Subject, write.TripId, current.Id, out var version))
                throw Invalid();
            matches = version == current.RowVersion;
        }
        if (!matches || request.NotesIntent is { } notes && notes.Expected != RichNotes.Normalize(current.Notes)
            || request.IndependentRoute && request.TitleIntent is { } title && title.Expected != current.Title)
            throw Stale();
    }

    /// <summary>Uses the same locked reconciliation for preview and Save without rewriting identical waypoint rows.</summary>
    private async Task ValidateOrApplyAsync(SegmentReceiptSavePlan plan, bool validateOnly, CancellationToken token)
    {
        if (plan.UseSavedInputs)
        {
            if (!validateOnly) await ApplyUnchangedProtectedRouteAsync(plan, token);
            return;
        }
        await RequireUsableInputsAsync(plan.Route, token);
        var result = await SegmentRouteReconciler.ReconcileLockedAsync(_dbContext, plan.Route,
            refreshCanonicalState: false, token, validateOnly, keepIdenticalRoute: true);
        if (!result.Succeeded) throw Invalid();
        if (!validateOnly && plan.Binding is { } binding)
        {
            var tracked = _dbContext.Segments.Local.Single(row => row.Id == plan.Original.Id);
            ApplyProposalProvenance(tracked, binding);
            var ticks = binding.DurationSeconds is { } seconds ? SegmentProviderDuration.NormalizeTicks(seconds) : (long?)null;
            SegmentProviderDuration.Assign(tracked, ticks);
        }
    }

    /// <summary>Compares the required exact anchor union against the currently locked owned chains.</summary>
    private async Task<Dictionary<Guid, Place>> CompareAnchorsAsync(TripStructureWrite write, Guid[] ids, SegmentReceiptAnchor[] original)
    {
        var current = await _dbContext.Places.AsNoTracking()
            .Include(row => row.Region).Where(row => ids.Contains(row.Id) && row.UserId == write.Subject && row.Region.UserId == write.Subject && row.Region.TripId == write.TripId)
            .OrderBy(row => row.Id).ToArrayAsync(write.Token);
        if (ids.Length != current.Length || current.Length != original.Length)
            throw Stale("mutation-dependency-stale");
        if (current.Select(SegmentReceiptEffects.Anchor).Zip(original).Any(pair => pair.First.PlaceId != pair.Second.PlaceId
            || pair.First.RegionId != pair.Second.RegionId || !JsonElement.DeepEquals(pair.First.Location, pair.Second.Location)))
            throw Stale("mutation-dependency-stale");
        return current.ToDictionary(place => place.Id);
    }

    /// <summary>Refuses unusable geography only when the final route or its recalculation depends on it.</summary>
    private async Task RequireUsableInputsAsync(SegmentRouteProposal route, CancellationToken token)
    {
        var needsFallback = route.RouteGeometry == null && route.FromPlaceId.HasValue && route.ToPlaceId.HasValue
            && route.PreservedMeasurements is not { RecalculateAutomaticDuration: false };
        if (route.Waypoints.Count == 0 && !needsFallback) return;
        var ids = route.Waypoints.Select(row => (Guid?)row.PlaceId).Append(route.FromPlaceId).Append(route.ToPlaceId).ToArray();
        var locations = await _dbContext.Places.AsNoTracking().Where(row => ids.Contains(row.Id)).Select(row => row.Location).ToArrayAsync(token);
        if (locations.Any(point => point != null && !SegmentReceiptEffects.IsUsable(point))) throw Invalid();
    }

    /// <summary>Lists each proposed nonnull anchor ID once.</summary>
    private static Guid[] AnchorIds(EditorSegmentSaveRequest request) => request.WaypointPlaceIds
        .Concat(new[] { request.FromPlaceId, request.ToPlaceId }.OfType<Guid>()).Distinct().Order().ToArray();

    /// <summary>Binds exact preview bytes, current consent fingerprint and checked anchor originals.</summary>
    private static string ClearFingerprint(TripStructureWrite write, SegmentReceiptSavePlan plan)
    {
        var identity = new TripMetadataIdentity(SegmentVersion, write.Subject, "web", "segment-save", write.TripId, "", default, default)
        {
            Target = new("segment", write.TargetId)
        };
        var route = SegmentRouteClearConfirmation.Fingerprint(write.Subject, write.TripId, plan.Original, plan.Request, plan.Route.Measurement!.TransportProfileId);
        return Hash(Utf8(route), Utf8(identity.StructureDigest(write.FrozenBody!)));
    }

    /// <summary>Maps provider evidence without permitting a provider call or returning the protected payload.</summary>
    private static TripMetadataMutationRejected ProposalRejection(string error) =>
        error is "route-proposal-stale" or "route-proposal-invalid-or-expired" ? Stale(error) : Invalid();

    /// <summary>Canonical Save and its chosen final route consequence after all locks and comparisons.</summary>
    private sealed record SegmentReceiptSavePlan(Trip Trip, Segment Original, EditorSegmentSaveRequest Request,
        SegmentRouteProposal Route, bool ClearRequired, ExternalRouteProposalBinding? Binding, bool UseSavedInputs);
}
