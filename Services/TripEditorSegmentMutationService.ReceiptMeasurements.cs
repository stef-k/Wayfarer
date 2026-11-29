using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.ExternalRouting;
using Wayfarer.Services.TripMetadataReceipts;
using static Wayfarer.Services.TripMetadataReceipts.TripStructureBodies;

namespace Wayfarer.Services;

public sealed partial class TripEditorSegmentMutationService
{
    /// <summary>Compares the stored route and its resolved mode/profile without using the legacy estimate slots.</summary>
    private static bool HasSameSavedInputs(Segment current, SegmentRouteProposal route) =>
        SegmentRouteReconciler.SameRouteIdentity(current, route)
        && route.Measurement!.Mode == current.Mode && route.Measurement.TransportProfileId == current.TransportProfileId;

    /// <summary>Determines active duration for either the saved inputs or the route that will actually be persisted.</summary>
    private async Task<SegmentRouteProposal> PrepareProtectedMeasurementsAsync(Segment current, SegmentRouteProposal route,
        Dictionary<Guid, Place> anchors, ExternalRouteProposalBinding? binding, SegmentDurationChange? change,
        bool sameRoute, CancellationToken token)
    {
        var measurement = route.Measurement!;
        var duration = current.EstimatedDuration;
        var source = current.EstimatedDurationSource;
        if (sameRoute)
        {
            if (change != null) (duration, source) = SegmentDuration.Select(current, change);
            return route with { PreservedMeasurements = new(current.EstimatedDistanceKm, duration, source) };
        }

        var prospective = await ProjectProtectedRouteAsync(current, route, anchors, binding, token);
        if (change != null) (duration, source) = SegmentDuration.Select(prospective, change);
        else if (source == EstimatedDurationSource.Automatic) duration = SegmentDuration.Qualify(prospective).Automatic;

        if (binding != null || SegmentRouteReconciler.SameRouteIdentity(current, route))
        {
            var distance = binding == null ? current.EstimatedDistanceKm : binding.DistanceMetres / 1000d;
            return route with { PreservedMeasurements = new(distance, duration, source) };
        }

        // The normal reconciler calculates distance from the final line or fallback. Duration has already been qualified independently.
        return route with { Measurement = measurement with { DurationSource = source, AllowUnavailableAutomatic = true },
            AuthoredDuration = new(duration, source) };
    }

    /// <summary>Builds the final loaded route for the same eligibility check used by bearer and owner reads.</summary>
    private async Task<Segment> ProjectProtectedRouteAsync(Segment current, SegmentRouteProposal route,
        Dictionary<Guid, Place> anchors, ExternalRouteProposalBinding? binding, CancellationToken token)
    {
        var profile = route.Measurement!.TransportProfileId;
        var candidate = new Segment
        {
            Id = current.Id, TripId = current.TripId, UserId = current.UserId,
            FromPlaceId = route.FromPlaceId, FromPlace = route.FromPlaceId is { } from ? anchors[from] : null,
            ToPlaceId = route.ToPlaceId, ToPlace = route.ToPlaceId is { } to ? anchors[to] : null,
            RouteGeometry = route.RouteGeometry,
            Mode = route.Measurement.Mode, TransportProfileId = profile,
            TransportProfile = profile.HasValue ? await _dbContext.Set<TransportProfile>().AsNoTracking()
                .SingleOrDefaultAsync(row => row.Id == profile.Value, token) : null,
            EstimatedDuration = current.EstimatedDuration, EstimatedDurationSource = current.EstimatedDurationSource,
            Waypoints = route.Waypoints.Select(row => new SegmentWaypoint
            {
                SegmentId = current.Id, PlaceId = row.PlaceId, Place = anchors[row.PlaceId],
                Position = row.Position, RouteVertexIndex = row.RouteVertexIndex
            }).ToList()
        };
        if (binding != null)
        {
            ApplyProposalProvenance(candidate, binding);
            SegmentProviderDuration.Assign(candidate, binding.DurationSeconds is { } seconds ? SegmentProviderDuration.NormalizeTicks(seconds) : null);
            if (binding.DurationSeconds.HasValue && !candidate.ProviderAutomaticTicks.HasValue) throw Invalid();
        }
        else if (SegmentRouteReconciler.SameRouteIdentity(current, route))
        {
            SegmentRouteProvenance.Capture(current)?.ApplyTo(candidate);
        }
        return candidate;
    }

    /// <summary>Updates only selected scalars and active duration when the saved route is provably unchanged.</summary>
    private async Task ApplyUnchangedProtectedRouteAsync(SegmentReceiptSavePlan plan, CancellationToken token)
    {
        var segment = await _dbContext.Segments.SingleAsync(row => row.Id == plan.Original.Id, token);
        var selected = plan.Route.PreservedMeasurements!;
        segment.EstimatedDuration = selected.Duration;
        segment.EstimatedDurationSource = selected.Source;
        if (plan.Route.ApplyNotes) segment.Notes = plan.Route.NotesHtml ?? string.Empty;
        if (plan.Route.ApplyTitle) segment.Title = TripCreditCodec.Title(plan.Route.Title);
    }
}
