using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services.LocationProviders;

namespace Wayfarer.Services;

/// <summary>Qualifies the full public DTO for permanent retention without modifying any tracked content.</summary>
internal static class OfflineTripProjection
{
    /// <summary>Keep the current author's grant separate from the complete codec-validated inherited list.</summary>
    internal static (ApiTripDto Trip, bool MediaOmitted) Project(Trip graph, ApplicationDbContext db, CancellationToken token)
    {
        foreach (var segment in graph.Segments)
        {
            token.ThrowIfCancellationRequested();
            try { SegmentMeasurementState.Validate(segment, offline: true); }
            catch (InvalidOperationException failure)
            {
                throw new InvalidDataException("Saved route cannot transfer.", failure);
            }
        }

        // TripCreditsConfiguration has already checked canonical capacity and the complete stored record.
        if (graph.Credits.Any(c => TripCopyMedia.RestrictedLink(c.SourceUrl) || TripCopyMedia.RestrictedLink(c.LicenceUrl)))
            throw new InvalidDataException("Required credit link cannot transfer.");
        var trip = graph.ToFullApiDto(db, token);
        var omitted = TripCopyMedia.AuthoredCover(trip.CoverImageUrl);
        trip.CoverImageUrl = null;
        trip.Notes = TripCopyMedia.OfflineNotes(trip.Notes, ref omitted);
        // The shared full reader requires and eagerly materializes all four collections, including empty ones.
        foreach (var region in trip.Regions!)
        {
            token.ThrowIfCancellationRequested();
            omitted |= TripCopyMedia.AuthoredCover(region.CoverImageUrl);
            region.CoverImageUrl = null;
            region.Notes = TripCopyMedia.OfflineNotes(region.Notes, ref omitted);
            foreach (var place in region.Places!)
            {
                token.ThrowIfCancellationRequested();
                place.Notes = TripCopyMedia.OfflineNotes(place.Notes, ref omitted);
                QualifyAddress(place);
            }
            foreach (var area in region.Areas!)
            {
                token.ThrowIfCancellationRequested();
                area.Notes = TripCopyMedia.OfflineNotes(area.Notes, ref omitted);
            }
        }
        foreach (var segment in trip.Segments!)
        {
            token.ThrowIfCancellationRequested();
            segment.Notes = TripCopyMedia.OfflineNotes(segment.Notes, ref omitted);
        }
        return (trip, omitted);
    }

    /// <summary>Only a completely absent provenance tuple denotes an ordinary authored address.</summary>
    private static void QualifyAddress(ApiTripPlaceDto place)
    {
        if (place is { ResolvedFeatureName: null, ResolvedFeatureType: null, AddressEnrichmentProvider: null,
            AddressEnrichmentStorageMode: null, AddressEnrichedAt: null }) return;
        var tuple = ResolvedFeatureMetadata.NormalizePersisted(place.ResolvedFeatureName, place.ResolvedFeatureType,
            place.AddressEnrichmentProvider, place.AddressEnrichmentStorageMode, place.AddressEnrichedAt);
        if (tuple.Provider == null) place.Address = null;
        place.ResolvedFeatureName = tuple.Name;
        place.ResolvedFeatureType = tuple.Type;
        place.AddressEnrichmentProvider = tuple.Provider;
        place.AddressEnrichmentStorageMode = tuple.StorageMode;
        place.AddressEnrichedAt = tuple.EnrichedAt;
    }
}
