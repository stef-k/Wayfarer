using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wayfarer.Services;

/// <summary>Closed, case-sensitive request shapes. An optional value may be absent but never explicitly null.</summary>
internal abstract record OwnerVisitRequest
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>Reject syntax and shape errors before constructing any queries.</summary>
    internal static T? Parse<T>(ReadOnlyMemory<byte> bytes) where T : OwnerVisitRequest
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.Null))
                return null;
            var input = root.Deserialize<T>(Strict);
            return input is { Valid: true } ? input : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Each operation owns its allowed combinations.</summary>
    protected abstract bool Valid { get; }
}

/// <summary>Exact journal selection, optionally bound to a previously observed lifetime.</summary>
internal sealed record VisitSelection(Guid VisitId, Guid? PhotoInstanceId = null) : OwnerVisitRequest
{
    /// <inheritdoc/>
    protected override bool Valid => VisitId != Guid.Empty && PhotoInstanceId != Guid.Empty;
}

/// <summary>Inclusive UTC dates and one-based page numbers, independent of recent polling.</summary>
internal sealed record VisitHistory(int Page = 1, int PageSize = 20, DateOnly? FromDate = null, DateOnly? ToDate = null,
    Guid? TripId = null, Guid? TripInstanceId = null, string? Status = null, string? PlaceName = null,
    string? RegionName = null) : OwnerVisitRequest
{
    /// <inheritdoc/>
    protected override bool Valid => Page > 0 && PageSize is > 0 and <= 50 && (long)(Page - 1) * PageSize <= int.MaxValue
        && !(FromDate > ToDate) && TripId != Guid.Empty && TripInstanceId != Guid.Empty
        && (TripInstanceId == null || TripId != null) && Status is null or "open" or "closed"
        && Label(PlaceName) && Label(RegionName);

    /// <summary>PostgreSQL text cannot represent embedded NUL.</summary>
    private static bool Label(string? value) => value == null || !string.IsNullOrWhiteSpace(value) && !value.Contains('\0');
}

/// <summary>Current credit always requires a specific Trip lifetime.</summary>
internal sealed record VisitProgress(Guid TripId, Guid TripInstanceId) : OwnerVisitRequest
{
    /// <inheritdoc/>
    protected override bool Valid => TripId != Guid.Empty && TripInstanceId != Guid.Empty;
}
