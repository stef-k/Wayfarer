using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NodaTime;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Exact approved Immich-indexed values, not a claim about their EXIF provenance.</summary>
internal sealed partial record TimelinePhotoFacts(double Latitude, double Longitude, DateTime Instant, string Zone)
{
    /// <summary>Requires both provider clocks to agree and retains the indexed time zone separately.</summary>
    internal static TimelinePhotoFacts? Read(JsonElement exif, string? indexed) =>
        exif.ValueKind == JsonValueKind.Object && Coordinate(exif, "latitude", 90, out var lat)
        && Coordinate(exif, "longitude", 180, out var lon) && (lat != 0 || lon != 0)
        && InstantValue(String(exif, "dateTimeOriginal"), out var instant)
        && InstantValue(indexed, out var created) && instant == created
        && String(exif, "timeZone") is { } zone && Recognized(zone)
            ? new(lat, lon, instant.UtcDateTime, zone) : null;

    /// <summary>Requires an explicit wire offset rather than allowing .NET to infer a local zone.</summary>
    private static bool InstantValue(string? text, out DateTimeOffset value)
    {
        value = default;
        return text != null && IndexedInstant().IsMatch(text) && DateTimeOffset.TryParse(text,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    /// <summary>Uses the shared IANA database or a real fixed UTC offset without accepting arbitrary names.</summary>
    private static bool Recognized(string zone) => zone.Length is > 0 and <= 128 &&
        (DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone) != null || FixedZone().IsMatch(zone));

    /// <summary>Does not coerce strings, missing values or non-finite numbers into coordinates.</summary>
    private static bool Coordinate(JsonElement exif, string key, int limit, out double value)
    {
        value = default;
        return exif.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetDouble(out value) && double.IsFinite(value) && value >= -limit && value <= limit;
    }

    /// <summary>Reads provider strings only.</summary>
    private static string? String(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|[+-]\d\d:\d\d)\z", RegexOptions.CultureInvariant)]
    private static partial Regex IndexedInstant();

    [GeneratedRegex(@"\A(?:UTC)?[+-](?:(?:0?\d|1[0-3])(?::[0-5]\d)?|14(?::00)?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex FixedZone();
}
