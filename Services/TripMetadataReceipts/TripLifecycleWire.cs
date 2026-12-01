using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Net.Http.Headers;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Exact lifecycle transport and length framing shared by all protected lifecycle writers.</summary>
internal static class TripLifecycleWire
{
    internal const string Contract = TripMetadataIdentity.LifecycleVersion;
    internal const int ConstructionLimit = 8192;
    internal const int ActionLimit = 10485760;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Validates JSON transport and reads at most the operation's accepted byte count.</summary>
    internal static async Task<byte[]> ReadJsonAsync(HttpRequest request, int limit, CancellationToken token)
    {
        if (request.QueryString.HasValue || request.Headers.ContainsKey("Content-Encoding")
            || !MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || type.Parameters.Any(p => !p.Name.Equals("charset", StringComparison.OrdinalIgnoreCase))
            || type.Parameters.Count > 1 || type.Charset.HasValue && !type.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            throw Invalid();
        return await ReadBytesAsync(request.Body, limit, token);
    }

    /// <summary>Reads exact bytes while enforcing a limit even for a streamed request with no Content-Length.</summary>
    internal static async Task<byte[]> ReadBytesAsync(Stream stream, long limit, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int size;
        while ((size = await stream.ReadAsync(chunk, token)) != 0)
        {
            if (buffer.Length + size > limit)
                throw new TripMetadataMutationRejected(413, "mutation-request-invalid", "The protected Trip request exceeds its size limit.");
            buffer.Write(chunk, 0, size);
        }
        return buffer.ToArray();
    }

    /// <summary>Parses one strict UTF-8 object with exact members and no duplicate names at any depth.</summary>
    internal static JsonElement ReadObject(byte[] body, params string[] members)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(body);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Any(p => !members.Contains(p.Name, StringComparer.Ordinal))
                || !UniqueNames(root))
                throw Invalid();
            return root.Clone();
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw Invalid();
        }
    }

    /// <summary>Checks every nested object, including those within arrays.</summary>
    private static bool UniqueNames(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count()
            == value.EnumerateObject().Count() && value.EnumerateObject().All(p => UniqueNames(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().All(UniqueNames),
        _ => true
    };

    /// <summary>Extracts a present string or a permitted explicit JSON null.</summary>
    internal static string ReadString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var member) ? DecodeString(member) : throw Invalid();

    /// <summary>Extracts nullable optional text while the digest still covers presence.</summary>
    internal static string? ReadOptionalString(JsonElement value, string name) =>
        !value.TryGetProperty(name, out var member) || member.ValueKind == JsonValueKind.Null ? null : DecodeString(member);

    /// <summary>Decodes a string, treating a malformed Unicode escape as invalid input.</summary>
    internal static string DecodeString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid();
        try { return value.GetString() ?? throw Invalid(); }
        catch (InvalidOperationException) { throw Invalid(); }
    }

    /// <summary>Reads only the published canonical nonempty UUID spelling.</summary>
    internal static Guid ScopeId(string? value) =>
        Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && id.ToString("D") == value ? id : throw Invalid();

    /// <summary>Reads a single nonempty permit header, rejecting combined or repeated credentials.</summary>
    internal static string ReadProof(HttpRequest request)
    {
        var values = request.Headers[TripMetadataIdentity.ProofHeader];
        return values.Count == 1 && values[0] is { Length: > 0 and <= 4096 } proof && !proof.Contains(',')
            ? proof : throw Invalid();
    }

    /// <summary>Allows only one canonical zero-based page parameter on effect lookup.</summary>
    internal static int? ReadPage(HttpRequest request)
    {
        if (!request.QueryString.HasValue) return null;
        if (request.Query["page"] is not { Count: 1 } query
            || !int.TryParse(query[0], NumberStyles.None, CultureInfo.InvariantCulture, out var page)
            || request.QueryString.Value != "?page=" + page.ToString(CultureInfo.InvariantCulture))
            throw Invalid();
        return page;
    }

    /// <summary>Frames the selected transport after the common scope prefix.</summary>
    internal static string Digest(string kind, string adapter, string subject, string shape, Guid?[] scope, params byte[][] input) =>
        TripMetadataIdentity.Hash([
            Text(Contract), Text(kind), Text(adapter), Text(subject), Text(shape), Count(scope.Length),
            .. scope.Select(id => Text(id?.ToString("D") ?? "")), .. input
        ]);

    /// <summary>Supplies one unsigned integer frame payload.</summary>
    internal static byte[] Count(int count)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)count);
        return bytes;
    }

    /// <summary>Encodes one literal without a BOM.</summary>
    internal static byte[] Text(string value) => TripMetadataIdentity.Utf8(value);

    /// <summary>Returns a bounded transport refusal without operation evidence.</summary>
    internal static TripMetadataMutationRejected Invalid() =>
        new(400, "mutation-request-invalid", "Supply the supported protected Trip request.");
}
