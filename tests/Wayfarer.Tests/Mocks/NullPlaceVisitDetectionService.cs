using NetTopologySuite.Geometries;
using Wayfarer.Services;

namespace Wayfarer.Tests.Mocks;

/// <summary>
/// A no-op implementation of IPlaceVisitDetectionService for testing.
/// </summary>
public class NullPlaceVisitDetectionService : IPlaceVisitDetectionService
{
    public Task<Wayfarer.Models.Dtos.VisitSseEventDto?> ProcessPingAsync(
        string userId,
        AutomaticVisitObservation observation,
        double? accuracyMeters,
        CancellationToken cancellationToken = default)
    {
        // No visit was confirmed.
        return Task.FromResult<Wayfarer.Models.Dtos.VisitSseEventDto?>(null);
    }
}
