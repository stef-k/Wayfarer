using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using Wayfarer.Util;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Decodes a protected form without collapsing presence, duplicate values or input order.</summary>
internal sealed class TripLifecycleForm(Dictionary<string, List<string>> fields)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Reads urlencoded values under the current form limits and exact field registry.</summary>
    internal static async Task<TripLifecycleForm> ReadAsync(HttpRequest request, FormOptions limits,
        string[] names, CancellationToken token)
    {
        if (request.QueryString.HasValue || request.Headers.ContainsKey("Content-Encoding")
            || !MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
            || type.Parameters.Any(p => !p.Name.Equals("charset", StringComparison.OrdinalIgnoreCase))
            || type.Parameters.Count > 1 || type.Charset.HasValue && !type.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            throw TripLifecycleWire.Invalid();
        var maximum = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize
            ?? UploadRequestPolicy.MaximumRequestBytes;
        var data = await TripLifecycleWire.ReadBytesAsync(request.Body, maximum, token);
        var fields = Decode(data, limits, names);
        return new(fields);
    }

    /// <summary>Frames each registered key and its ordered exact decoded values.</summary>
    internal byte[][] Frames(string[] names) =>
        names.SelectMany(name =>
        {
            var values = fields.GetValueOrDefault(name) ?? [];
            return new[] { TripLifecycleWire.Text(name), TripLifecycleWire.Count(values.Count) }
                .Concat(values.Select(TripLifecycleWire.Text));
        }).ToArray();

    /// <summary>Requires a unique value unless omission is explicitly supported.</summary>
    internal string? Scalar(string name, bool optional = false)
    {
        if (!fields.TryGetValue(name, out var values))
            return optional ? null : throw TripLifecycleWire.Invalid();
        return values.Count == 1 ? values[0] : throw TripLifecycleWire.Invalid();
    }

    /// <summary>Matches the first Razor checkbox value and refuses all other duplicate forms.</summary>
    internal bool Checkbox(string name) =>
        fields.GetValueOrDefault(name) switch
        {
            null or ["false"] => false,
            ["true"] or ["true", "false"] => true,
            _ => throw TripLifecycleWire.Invalid()
        };

    /// <summary>Enumerates raw pairs before decoding each component as strict UTF-8 bytes.</summary>
    private static Dictionary<string, List<string>> Decode(byte[] data, FormOptions limits, string[] names)
    {
        var fields = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var offset = 0;
        var count = 0;
        while (offset < data.Length)
        {
            var end = Array.IndexOf(data, (byte)'&', offset);
            if (end < 0) end = data.Length;
            var separator = Array.IndexOf(data, (byte)'=', offset, end - offset);
            if (separator <= offset || ++count > limits.ValueCountLimit)
                throw TripLifecycleWire.Invalid();
            var key = DecodePart(data.AsSpan(offset, separator - offset), limits.KeyLengthLimit);
            var value = DecodePart(data.AsSpan(separator + 1, end - separator - 1), limits.ValueLengthLimit);
            if (!names.Contains(key, StringComparer.Ordinal)) throw TripLifecycleWire.Invalid();
            if (!fields.TryGetValue(key, out var values)) fields.Add(key, values = []);
            values.Add(value);
            offset = end + 1;
            if (offset == data.Length) throw TripLifecycleWire.Invalid();
        }
        return fields;
    }

    /// <summary>Decodes percent escapes and the standard plus spelling of an ASCII space.</summary>
    private static string DecodePart(ReadOnlySpan<byte> raw, int limit)
    {
        var decoded = new byte[raw.Length];
        var length = 0;
        for (var index = 0; index < raw.Length; index++)
        {
            var value = raw[index];
            if (value == '%')
            {
                if (index + 2 >= raw.Length || Hex(raw[index + 1]) is < 0 || Hex(raw[index + 2]) is < 0)
                    throw TripLifecycleWire.Invalid();
                value = (byte)(Hex(raw[index + 1]) * 16 + Hex(raw[index + 2]));
                index += 2;
            }
            else if (value == '+') value = (byte)' ';
            decoded[length++] = value;
        }
        try
        {
            var result = StrictUtf8.GetString(decoded, 0, length);
            return result.Length <= limit && !result.Contains('\0') ? result : throw TripLifecycleWire.Invalid();
        }
        catch (DecoderFallbackException) { throw TripLifecycleWire.Invalid(); }
    }

    /// <summary>Returns the value of one ASCII hex nibble or the invalid sentinel.</summary>
    private static int Hex(byte value) => (char)value switch
    {
        var c when c is >= '0' and <= '9' => c - '0',
        var c when c is >= 'a' and <= 'f' => c - 'a' + 10,
        var c when c is >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };
}
