using System.Text;
using System.Text.Json;
using Microsoft.Net.Http.Headers;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Owns the bounded transport envelope, without binding or validating capture semantics.</summary>
internal static class LocationCheckInBatchBody
{
    private const int MaxBytes = 65_536;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    /// <summary>Accepts only the batch protocol's UTF-8 application/json and identity encoding.</summary>
    internal static bool Supports(HttpRequest request)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            return false;
        var charset = HeaderUtilities.RemoveQuotes(contentType.Charset);
        if (charset.HasValue && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return false;

        var encodings = request.Headers.ContentEncoding;
        return encodings.Count == 0 || encodings.Count == 1
            && string.Equals(encodings[0]?.Trim(), "identity", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads at most one byte over the cap regardless of Content-Length and validates the whole envelope.</summary>
    internal static async Task<IReadOnlyList<Item>> ReadAsync(Stream body, CancellationToken token)
    {
        var buffer = new byte[MaxBytes + 1];
        var length = await body.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        if (length > MaxBytes) throw new TooLargeException();
        try
        {
            // JsonDocument defers decoding string values. Validate even bytes inside ignored capture members.
            StrictUtf8.GetCharCount(buffer, 0, length);
            using var json = JsonDocument.Parse(buffer.AsMemory(0, length));
            RejectDuplicates(json.RootElement);
            return ReadItems(json.RootElement);
        }
        catch (Exception failure) when (failure is DecoderFallbackException or InvalidOperationException)
        {
            throw new JsonException("Invalid UTF-8 or JSON member.");
        }
    }

    /// <summary>Compares decoded names throughout the document before any item can be admitted.</summary>
    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in element.EnumerateArray()) RejectDuplicates(value);
        }
        if (element.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in element.EnumerateObject())
        {
            if (!names.Add(member.Name)) throw new JsonException("Duplicate JSON member.");
            RejectDuplicates(member.Value);
        }
    }

    /// <summary>Requires the exact envelope and wrapper names and distinct, nonempty portable UUIDs.</summary>
    private static List<Item> ReadItems(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1
            || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() is < 1 or > 8)
            throw new JsonException("Invalid check-in batch envelope.");

        var keys = new HashSet<Guid>();
        var result = new List<Item>(items.GetArrayLength());
        foreach (var wrapper in items.EnumerateArray())
        {
            if (wrapper.ValueKind != JsonValueKind.Object || wrapper.EnumerateObject().Count() != 2
                || !wrapper.TryGetProperty("key", out var keyElement) || keyElement.ValueKind != JsonValueKind.String
                || keyElement.GetString() is not { Length: 36 } text
                || !Guid.TryParseExact(text, "D", out var key) || key == Guid.Empty || !keys.Add(key)
                || !wrapper.TryGetProperty("capture", out var capture) || capture.ValueKind != JsonValueKind.Object)
                throw new JsonException("Invalid check-in batch item.");
            result.Add(new(key, capture.Clone()));
        }
        return result;
    }

    /// <summary>A portable key and its original, not yet bound capture object.</summary>
    internal sealed record Item(Guid Key, JsonElement Capture);

    /// <summary>Distinguishes the body-byte refusal from malformed bounded JSON.</summary>
    internal sealed class TooLargeException : Exception;
}
