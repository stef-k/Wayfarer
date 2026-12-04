using System.Text.Json;

namespace Wayfarer.Services.TripPhotos;

internal sealed partial class ImmichMediaProvider
{
    /// <summary>One v3.4.2 search page, ordered and filtered by the indexed file creation instant.</summary>
    internal async Task<(ImmichAsset[] Matches, int Checked, string? Next)> TimelinePageAsync(ImmichAccess access,
        DateTime after, DateTime before, string? cursor, CancellationToken ct)
    {
        const int size = 100;
        var body = new Dictionary<string, object> { ["size"] = size, ["withExif"] = true, ["filter"] = new
        {
            type = new { @in = new[] { "IMAGE" } },
            takenAt = new { gte = after, lte = before }
        }};
        if (cursor != null) body["cursor"] = cursor;
        var result = Property(await ReadJsonAsync(access, "search/metadata", ct, body), "assets");
        var items = Property(result, "items");
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > size)
            throw new PhotoProviderUnavailable();
        var next = Text(result, "nextCursor");
        if (next is { Length: 0 or > 2048 } || next != null && next == cursor ||
            next == null && Property(result, "nextCursor").ValueKind != JsonValueKind.Null)
            throw new PhotoProviderUnavailable();
        return (Items(items).Select(item => ReadOwnedImage(item, access.AccountId))
            .OfType<ImmichAsset>().Where(asset => asset.Facts != null).ToArray(), items.GetArrayLength(), next);
    }
}
