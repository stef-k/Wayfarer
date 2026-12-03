namespace Wayfarer.Services.TripPhotos;

/// <summary>Identifies one independent use of photo media. Null scope denotes the existing Trip gallery.</summary>
public sealed record PlanningPhotoScope(string Kind, Guid Id)
{
    /// <summary>Only these closed route types are accepted.</summary>
    internal bool IsValid => Id != Guid.Empty && Kind is "region" or "place" or "area" or "region-cover" or "trip-cover";

    /// <summary>Covers use one independent slot, not the gallery.</summary>
    internal bool IsCover => Kind is "region-cover" or "trip-cover";

    /// <summary>Relative HTTP boundary for this exact use.</summary>
    internal string Route => $"planning/{Kind}/{Id:D}/";
}

/// <summary>One persisted entity incarnation, with a separate saved-pin generation for Nearby.</summary>
internal sealed record PlanningPhotoTarget(Guid Instance, Guid TripId, string Owner, double? Latitude, double? Longitude,
    Guid? PinVersion, string? CoverUrl, Guid? CoverVersion);
