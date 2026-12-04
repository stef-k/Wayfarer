using System.Globalization;
using System.Text.Json;
using Wayfarer.Util;

namespace Wayfarer.Services.TripPhotos;

internal sealed partial class ImmichMediaProvider
{
    /// <summary>Reads one whole-library metadata page. Missing GPS never prevents manual selection.</summary>
    internal async Task<(ImmichAsset[] Matches, int Checked, bool More)> NearbyPageAsync(ImmichAccess access,
        PlanningPhotoTarget pin, int radius, int page, CancellationToken ct)
    {
        const int size = 100;
        var result = Property(await ReadJsonAsync(access, "search/metadata", ct,
            new { page, size, type = "IMAGE", withExif = true }), "assets");
        var items = Property(result, "items");
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > size)
            throw new PhotoProviderUnavailable();
        var next = Property(result, "nextPage");
        var more = int.TryParse(Text(result, "nextPage"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var parsed) && parsed == page + 1;
        if (!more && next.ValueKind != JsonValueKind.Null) throw new PhotoProviderUnavailable();
        var matches = Items(items).Where(item => WithinRadius(item, pin, radius))
            .Select(item => ReadOwnedImage(item, access.AccountId)).OfType<ImmichAsset>().ToArray();
        return (matches, items.GetArrayLength(), more);
    }

    /// <summary>Uses the shared globe distance calculation and rejects invalid EXIF coordinates.</summary>
    private static bool WithinRadius(JsonElement item, PlanningPhotoTarget pin, int radius)
    {
        var exif = Property(item, "exifInfo");
        var latitude = Property(exif, "latitude");
        var longitude = Property(exif, "longitude");
        return latitude.ValueKind == JsonValueKind.Number && latitude.TryGetDouble(out var lat) && lat is >= -90 and <= 90 &&
            longitude.ValueKind == JsonValueKind.Number && longitude.TryGetDouble(out var lon) && lon is >= -180 and <= 180 &&
            pin.Latitude is { } y && pin.Longitude is { } x && DistanceChecker.HaversineDistance(y, x, lat, lon) <= radius;
    }
}
