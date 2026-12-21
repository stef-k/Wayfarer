using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Wayfarer.Util;
using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Private metadata retained only for current ownership and publication evaluation.</summary>
internal sealed record ImmichAsset(Guid Id, string? Path, string Name, TimelinePhotoFacts? Facts = null);

/// <summary>Rendered derivative and digest of the exact fixed provider representation it came from.</summary>
internal sealed record ImmichPreview(string Digest, byte[] Bytes);

/// <summary>One bounded catalog page; provider IDs never leave the server without an owner-bound token.</summary>
internal sealed record ImmichPage<T>(T[] Items, bool More);

/// <summary>Immich v3.4.2 wire adapter. Only generated previews, read-only identity and discovery are supported.</summary>
internal sealed partial class ImmichMediaProvider(ImmichTransport transport) : IDisposable
{
    internal const int PageSize = 12;
    internal const int MaximumPreviewBytes = 8 * 1024 * 1024;
    private static readonly string[] RequiredPermissions = ["user.read", "asset.read", "album.read", "asset.view"];
    private readonly MemoryCache derivatives = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });

    /// <summary>Uses the account endpoint, then proves all four explicit grants on the candidate key.</summary>
    internal async Task<Guid> VerifyAsync(ImmichAccess access, CancellationToken ct)
    {
        var user = await ReadJsonAsync(access, "users/me", ct);
        var key = await ReadJsonAsync(access, "api-keys/me", ct);
        var permissions = Property(key, "permissions");
        if (!Id(user, "id", out var account) || permissions.ValueKind != JsonValueKind.Array ||
            !RequiredPermissions.All(scope => permissions.EnumerateArray().Any(item =>
                item.ValueKind == JsonValueKind.String && item.GetString() == scope)))
            throw new PhotoProviderUnavailable();
        return account;
    }

    /// <summary>Paginates the owned album projection. Immich's album index is not itself paged.</summary>
    internal async Task<ImmichPage<(Guid Id, string Name)>> AlbumsAsync(ImmichAccess access, int page, CancellationToken ct)
    {
        var albums = await ReadJsonAsync(access, "albums", ct);
        var entries = Items(albums).Where(album => OwnedAlbum(album, access))
            .Select(album => (Id: Guid.Parse(Text(album, "id") ?? ""), Name: Name(album, "albumName", "Album")))
            .OrderBy(album => album.Name, StringComparer.Ordinal).ThenBy(album => album.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToArray();
        return new(entries.Take(PageSize).ToArray(), entries.Length > PageSize);
    }

    /// <summary>Verifies current album ownership before using its ID in the paged metadata search.</summary>
    internal async Task<ImmichPage<ImmichAsset>> PhotosAsync(ImmichAccess access, Guid? album, int page, CancellationToken ct)
    {
        if (album is Guid id)
        {
            // The v3.4.2 single-album response includes its assets. Use the index for ownership,
            // then use the paged search so a large album does not become an unbounded asset read.
            var index = await ReadJsonAsync(access, "albums", ct);
            if (!Items(index).Any(item => OwnedAlbum(item, access) && Id(item, "id", out var found) && found == id))
                throw new PhotoProviderUnavailable();
        }
        var body = new Dictionary<string, object> { ["page"] = page, ["size"] = PageSize, ["type"] = "IMAGE" };
        if (album.HasValue) body["albumIds"] = new[] { album.Value };
        var result = Property(await ReadJsonAsync(access, "search/metadata", ct, body), "assets");
        var items = Items(Property(result, "items")).Take(PageSize)
            .Select(item => ReadOwnedImage(item, access.AccountId)).OfType<ImmichAsset>().ToArray();
        var more = int.TryParse(Text(result, "nextPage"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var next) && next == page + 1;
        return new(items, more);
    }

    /// <summary>Missing required flags are not equivalent to false. Unknown or private visibility is withheld.</summary>
    internal static ImmichAsset? ReadOwnedImage(JsonElement item, Guid account)
    {
        if (!Id(item, "id", out var id) || !Id(item, "ownerId", out var owner) || owner != account ||
            Text(item, "type") != "IMAGE" || Text(item, "visibility") is not ("timeline" or "archive") ||
            Property(item, "isTrashed").ValueKind != JsonValueKind.False ||
            Property(item, "isOffline").ValueKind != JsonValueKind.False)
            return null;
        return new(id, Text(item, "originalPath"), Name(item, "originalFileName", "Photo"),
            TimelinePhotoFacts.Read(Property(item, "exifInfo"), Text(item, "fileCreatedAt")));
    }

    /// <summary>Requires current full metadata for every selected or attached image.</summary>
    internal async Task<ImmichAsset> AssetAsync(ImmichAccess access, Guid id, CancellationToken ct, bool mobile = false)
    {
        var asset = ReadOwnedImage(await ReadJsonAsync(access, $"assets/{id:D}", ct, mobile: mobile), access.AccountId);
        return asset?.Id == id ? asset : throw new PhotoProviderUnavailable();
    }

    /// <summary>Recipe 1 fixes size, edit mode and Accept. No provider checksum or cached digest substitutes for these bytes.</summary>
    internal async Task<(string Digest, byte[] Raw)> RepresentationAsync(ImmichAccess access, Guid id, CancellationToken ct, bool mobile = false)
    {
        var raw = await transport.ReadAsync(access, $"assets/{id:D}/thumbnail?size=preview&edited=false",
            "image/*", MaximumPreviewBytes, ct, requireComplete: mobile);
        return ("v1:" + Convert.ToHexStringLower(SHA256.HashData(raw)), raw);
    }

    /// <summary>Cache only normalized output, addressed by the digest of freshly checked bytes.</summary>
    internal async Task<ImmichPreview> NormalizeAsync(string digest, byte[] raw, CancellationToken ct,
        string variant = "web")
    {
        var (box, quality) = variant switch
        {
            "thumbnail" => (320, 75),
            "preview" => (800, 82),
            "detail" or "web" => (1280, 86),
            _ => throw new ArgumentOutOfRangeException(nameof(variant))
        };
        var key = (digest, variant, box, quality);
        if (derivatives.TryGetValue<byte[]>(key, out var cached) && cached != null) return new(digest, cached);
        var result = await ImageProxyHelper.Supervisor.TransformAsync(raw,
            new ImageTransform(box, box, quality, "jpeg", MaximumPreviewBytes, 2 * 1024 * 1024),
            TimeSpan.FromSeconds(8), ct);
        if (result is not { Status: ImageTransformStatus.Success, Bytes: { } bytes, MimeType: "image/jpeg" })
            throw new PhotoProviderUnavailable();
        derivatives.Set(key, bytes, new MemoryCacheEntryOptions().SetSize(bytes.Length)
            .SetAbsoluteExpiration(TimeSpan.FromMinutes(20)));
        return new(digest, bytes);
    }

    /// <summary>Retires private normalized bytes with the application service.</summary>
    public void Dispose() => derivatives.Dispose();

    /// <summary>Parses bounded provider JSON without relaying or logging provider text.</summary>
    private async Task<JsonElement> ReadJsonAsync(ImmichAccess access, string route, CancellationToken ct, object? body = null, bool mobile = false)
    {
        var raw = await transport.ReadAsync(access, route, "application/json", 2 * 1024 * 1024, ct, body, requireComplete: mobile);
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.Clone();
        }
        catch (JsonException) { throw new PhotoProviderUnavailable(); }
    }

    /// <summary>Album access alone is insufficient, including when a public/shared album is returned.</summary>
    private static bool OwnedAlbum(JsonElement album, ImmichAccess access)
    {
        if (!Id(album, "id", out _) || Property(album, "albumUsers") is not { ValueKind: JsonValueKind.Array } users ||
            users.GetArrayLength() == 0) return false;
        var owner = users[0]; // v3.4.2 places the owner first and includes the explicit role.
        return Text(owner, "role") == "owner" && Id(Property(owner, "user"), "id", out var id) && id == access.AccountId;
    }

    /// <summary>Provider arrays are schema-checked before iteration.</summary>
    private static JsonElement.ArrayEnumerator Items(JsonElement value) => value.ValueKind == JsonValueKind.Array
        ? value.EnumerateArray() : throw new PhotoProviderUnavailable();

    /// <summary>Missing and malformed fields have no authority.</summary>
    private static JsonElement Property(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value : default;

    /// <summary>Reads strings without applying lossy coercion.</summary>
    private static string? Text(JsonElement item, string key) => Property(item, key) is { ValueKind: JsonValueKind.String } value
        ? value.GetString() : null;

    /// <summary>Only bounded labels are shown, solely to the owner.</summary>
    private static string Name(JsonElement item, string key, string fallback) =>
        Text(item, key) is { Length: > 0 and <= 256 } label ? label : fallback;

    /// <summary>Never interpolates an unverified provider-supplied path or resource identifier into a request.</summary>
    private static bool Id(JsonElement item, string key, out Guid id) =>
        Guid.TryParseExact(Text(item, key), "D", out id) && id != Guid.Empty;
}
