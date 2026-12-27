using System.Net;
using System.Security.Cryptography;
using System.Text;
using Wayfarer.Services;

namespace Wayfarer.Util;

/// <summary>
/// Shared utility methods for image proxy operations: SSRF validation, cache key
/// computation, and supervised image processing. Used by both TripViewerController
/// (HTTP pipeline) and ImageProxyService (background warm-up).
/// </summary>
public static class ImageProxyHelper
{
    /// <summary>The immutable application payload supplies the helper; requests cannot select executables.</summary>
    internal static ImageHelperSupervisor Supervisor { get; } = new(
        Path.Combine(AppContext.BaseDirectory, "image-helper", "wayfarer-image"));

    /// <summary>
    /// Browser-like User-Agent sent by image proxy HttpClients to avoid 403 rejections
    /// from servers (e.g. Wikipedia/Wikimedia) that block requests without a User-Agent.
    /// </summary>
    public const string ProxyUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>
    /// Validates that a proxy URL is safe to fetch: must use http/https scheme
    /// and must not target private/loopback IP addresses (SSRF prevention).
    /// Inspects the hostname literal; DNS-level validation is performed separately
    /// via the <see cref="System.Net.Sockets.SocketsHttpHandler.ConnectCallback"/> registered in Program.cs.
    /// </summary>
    public static bool IsUrlAllowed(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        if (IsLiveTripPhoto(uri))
            return false;

        var host = uri.Host;

        // Block localhost hostnames
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return false;

        // Block private/loopback IP address literals (including IPv6)
        if (IPAddress.TryParse(host, out var ip) && RateLimitHelper.IsPrivateOrLoopback(ip))
            return false;

        return true;
    }

    /// <summary>Wayfarer live photo routes must never be treated as ordinary cached imagery.</summary>
    internal static bool IsLiveTripPhoto(Uri uri)
    {
        // Route literals match case-insensitively in MVC, so the exclusion must do the same.
        var segments = Uri.UnescapeDataString(uri.AbsolutePath).ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return IsLiveTripPhotoPath(segments);
    }

    /// <summary>Match one complete, lowercased image route after the caller has resolved its deployment prefix.</summary>
    internal static bool IsLiveTripPhotoPath(ReadOnlySpan<string> segments)
    {
        return segments is ["api", "mobile", "photos", "v1", "preview"] ||
            segments is ["timeline-photos", "owner", "preview"] ||
            segments is ["visit-photos", "visitor", var journalTrip, "image", var journalPhoto] &&
                Guid.TryParse(journalTrip, out _) && Guid.TryParse(journalPhoto, out _) ||
            segments is ["timeline-photos", "visitor", var location, "image", var publication] &&
                int.TryParse(location, out _) && Guid.TryParse(publication, out _) ||
            segments is ["trip-photos", var trip, "image" or "owner-image", var photo] &&
                Guid.TryParse(trip, out _) && Guid.TryParse(photo, out _) ||
            segments is ["trip-photos", var parent, "planning", _, var target, "image" or "owner-image", var use] &&
                Guid.TryParse(parent, out _) && Guid.TryParse(target, out _) && Guid.TryParse(use, out _);
    }

    /// <summary>Native cover interchange omits live photo routes, including relative preview paths.</summary>
    internal static string? PortableCover(string? value) => IsLiveTripPhoto(value) ? null : value;

    /// <summary>Recognizes live photo routes in stored cover strings without rewriting ordinary URLs.</summary>
    internal static bool IsLiveTripPhoto(string? value) =>
        Uri.TryCreate(new Uri("https://wayfarer.invalid"), value, out var uri) && IsLiveTripPhoto(uri);

    /// <summary>
    /// Computes a deterministic SHA-256 cache key from the proxy request parameters.
    /// Normalizes quality so that quality=null with optimize=true produces the same key
    /// as quality=90 with optimize=true (both resolve to the same output).
    /// </summary>
    public static string ComputeImageCacheKey(
        string url, int? maxWidth, int? maxHeight, int? quality, bool optimize)
    {
        var effectiveQuality = optimize ? (quality ?? 90) : quality;
        var raw = $"{url}|{maxWidth}|{maxHeight}|{effectiveQuality}|{optimize}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Builds a relative proxy endpoint URL for an external image URL.
    /// Returns the original value for blank, relative, data, or already-proxied URLs.
    /// </summary>
    public static string? ToProxyUrl(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl) ||
            imageUrl.StartsWith("/Public/ProxyImage", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return imageUrl;
        }

        return $"/Public/ProxyImage?url={System.Net.WebUtility.UrlEncode(imageUrl)}";
    }

    /// <summary>Compatibility entry point; asynchronous production callers retain cancellation through reap.</summary>
    public static byte[] OptimizeImage(byte[] imageBytes, int? maxWidth, int? maxHeight, int quality, out bool isPng)
    {
        var result = OptimizeImageAsync(imageBytes, maxWidth, maxHeight, quality).GetAwaiter().GetResult();
        isPng = result.IsPng;
        return result.Bytes;
    }

    /// <summary>Normalize one bounded source to verified JPEG/PNG using the selected Rust runtime.</summary>
    public static async Task<(byte[] Bytes, bool IsPng)> OptimizeImageAsync(byte[] imageBytes,
        int? maxWidth, int? maxHeight, int quality, int maximumInputBytes = 50 * 1024 * 1024,
        CancellationToken ct = default)
    {
        RejectPreflight(imageBytes);
        // Invalid caller recipes follow the established source-failure HTTP path, not infrastructure 503.
        if (maxWidth is <= 0 || maxHeight is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxWidth), "Image bounds must be positive.");
        if (quality is < 1 or > 100)
        {
            // The established lossless PNG/GIF route ignores JPEG quality altogether.
            var bytes = imageBytes.AsSpan();
            if (!bytes.StartsWith(PngFrameAuthority.PngSignature)
                && !bytes.StartsWith("GIF87a"u8) && !bytes.StartsWith("GIF89a"u8))
                throw new ArgumentOutOfRangeException(nameof(quality));
            quality = 90;
        }
        var result = await Supervisor.TransformAsync(imageBytes,
            new ImageTransform(maxWidth, maxHeight, quality, MaximumInputBytes: maximumInputBytes),
            TimeSpan.FromSeconds(30), ct);
        RequireSuccess(result);
        return (result.Bytes!, result.MimeType == "image/png");
    }

    /// <summary>Compatibility entry point for full byte validation without changing safe originals.</summary>
    public static string ValidateRaster(byte[] imageBytes) => ValidateRasterAsync(imageBytes).GetAwaiter().GetResult();

    /// <summary>Full decode for every untrusted cache hit and optimize=false source; no MIME/provenance shortcut.</summary>
    public static async Task<string> ValidateRasterAsync(byte[] imageBytes,
        int maximumInputBytes = 50 * 1024 * 1024, CancellationToken ct = default)
        => await ValidateRasterAsync(imageBytes, maximumInputBytes, ct, null);

    /// <summary>Keep the disk reader's admission active through preflight, decoding and process cleanup.</summary>
    internal static async Task<string> ValidateRasterAsync(byte[] imageBytes, int maximumInputBytes,
        CancellationToken ct, System.Threading.RateLimiting.RateLimitLease? admission)
    {
        RejectPreflight(imageBytes);
        var result = admission == null
            ? await Supervisor.ValidateAsync(imageBytes, maximumInputBytes, ct)
            : await Supervisor.ValidateAdmittedAsync(imageBytes, maximumInputBytes, admission, ct);
        RequireSuccess(result);
        return result.MimeType!;
    }

    /// <summary>Keep existing positive PNG/WebP frame/dimension evidence and bounded structured logging.</summary>
    private static void RejectPreflight(byte[] bytes)
    {
        var result = PreflightDecodedResources(bytes);
        if (result.Decision == DecodedImageResourceDecision.TooLarge)
            throw new DecodedImageResourceRejectedException(result);
        if (result.Decision == DecodedImageResourceDecision.Failed)
            throw new InvalidDataException("Unsupported or malformed image.");
    }

    /// <summary>Child infrastructure failures remain 503; only positive source policy evidence is TooLarge.</summary>
    private static void RequireSuccess(ImageTransformResult result)
    {
        if (result.Status == ImageTransformStatus.Success) return;
        if (result.Status == ImageTransformStatus.TooLarge)
            throw new DecodedImageResourceRejectedException(
                DecodedImageResourceResult.TooLarge("helper-resource-limit", 0, 0));
        if (result.Status == ImageTransformStatus.Failed)
            throw new InvalidDataException("Unsupported or malformed image.");
        throw new ImageHelperUnavailableException();
    }

    /// <summary>Cheap container authority only. Success always requires subsequent full contained decoding.</summary>
    internal static DecodedImageResourceResult PreflightDecodedResources(ReadOnlySpan<byte> bytes)
    {
        var png = PngFrameAuthority.Inspect(bytes);
        if (png.Decision == PngAuthorityDecision.Failed) return DecodedImageResourceResult.Failed();
        if (png.Decision == PngAuthorityDecision.TooManyFrames)
            return DecodedImageResourceResult.TooLarge("frame-count", png.FrameCount, 1);
        if (png.Decision == PngAuthorityDecision.StillPng)
            return DecodedImageResourceLimits.Evaluate(
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4)),
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4)), 1);
        var webp = WebpFrameAuthority.Inspect(bytes);
        if (webp.Decision == WebpAuthorityDecision.Failed) return DecodedImageResourceResult.Failed();
        if (webp.Decision == WebpAuthorityDecision.TooManyFrames)
            return DecodedImageResourceResult.TooLarge("frame-count", webp.FrameCount, 1);
        if (webp.Decision == WebpAuthorityDecision.Webp || bytes.StartsWith("GIF87a"u8)
            || bytes.StartsWith("GIF89a"u8) || bytes.StartsWith(new byte[] { 255, 216, 255 }))
            return DecodedImageResourceResult.Accepted();
        return DecodedImageResourceResult.Failed();
    }
}

/// <summary>Scans bounded PNG chunks only far enough to reject declared animation before decode.</summary>
internal static class PngFrameAuthority
{
    internal static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static PngAuthorityResult Inspect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < PngSignature.Length || !bytes[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            return PngAuthorityResult.NotPng();
        }

        var offset = PngSignature.Length;
        var sawHeader = false;
        var sawImageData = false;
        var sawAnimationControl = false;

        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 12)
            {
                return PngAuthorityResult.Failed();
            }

            var length = ReadUInt32BigEndian(bytes.Slice(offset, 4));
            long chunkEnd;
            try
            {
                chunkEnd = checked((long)offset + 12L + length);
            }
            catch (OverflowException)
            {
                return PngAuthorityResult.Failed();
            }

            if (chunkEnd > bytes.Length)
            {
                return PngAuthorityResult.Failed();
            }

            var type = bytes.Slice(offset + 4, 4);
            var data = bytes.Slice(offset + 8, checked((int)length));
            if (!sawHeader)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                {
                    return PngAuthorityResult.Failed();
                }

                sawHeader = true;
            }
            else if (type.SequenceEqual("IHDR"u8))
            {
                return PngAuthorityResult.Failed();
            }

            if (type.SequenceEqual("acTL"u8))
            {
                if (length != 8 || sawAnimationControl || sawImageData ||
                    !HasValidAnimationControlCrc(type, data, bytes.Slice(offset + 16, 4)))
                {
                    return PngAuthorityResult.Failed();
                }

                sawAnimationControl = true;
                var declaredFrames = ReadUInt32BigEndian(data[..4]);
                if (declaredFrames == 0)
                {
                    return PngAuthorityResult.Failed();
                }

                if (declaredFrames > DecodedImageResourceLimits.MaximumFrameCount)
                {
                    return PngAuthorityResult.TooManyFrames(declaredFrames);
                }
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                sawImageData = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || chunkEnd != bytes.Length)
                {
                    return PngAuthorityResult.Failed();
                }

                return PngAuthorityResult.StillPng();
            }

            offset = checked((int)chunkEnd);
        }

        return PngAuthorityResult.Failed();
    }

    /// <summary>Validates only the CRC-protected acTL type and data that drive frame policy.</summary>
    private static bool HasValidAnimationControlCrc(
        ReadOnlySpan<byte> type,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> expectedBytes)
    {
        var crc = uint.MaxValue;
        UpdateCrc(ref crc, type);
        UpdateCrc(ref crc, data);
        return ~crc == ReadUInt32BigEndian(expectedBytes);
    }

    private static void UpdateCrc(ref uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : 0xEDB88320u ^ (crc >> 1);
            }
        }
    }

    private static uint ReadUInt32BigEndian(ReadOnlySpan<byte> value) =>
        ((uint)value[0] << 24) | ((uint)value[1] << 16) | ((uint)value[2] << 8) | value[3];
}

/// <summary>Classifies the narrow PNG animation-control scan.</summary>
internal enum PngAuthorityDecision
{
    NotPng,
    StillPng,
    TooManyFrames,
    Failed
}

/// <summary>Contains a CRC-trusted excessive APNG frame declaration when present.</summary>
internal readonly record struct PngAuthorityResult(PngAuthorityDecision Decision, long FrameCount)
{
    public static PngAuthorityResult NotPng() => new(PngAuthorityDecision.NotPng, 0);
    public static PngAuthorityResult StillPng() => new(PngAuthorityDecision.StillPng, 1);
    public static PngAuthorityResult TooManyFrames(long frameCount) =>
        new(PngAuthorityDecision.TooManyFrames, frameCount);
    public static PngAuthorityResult Failed() => new(PngAuthorityDecision.Failed, 0);
}
