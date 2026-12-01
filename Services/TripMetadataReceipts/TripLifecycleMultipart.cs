using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Wayfarer.Models;
using Wayfarer.Parsers;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Frozen KML input. Transport metadata never participates in the permit or file classification.</summary>
internal sealed record TripLifecycleMultipart(TripImportMode Mode, Guid? Target, NativeImportApproval? Approval, byte[] Bytes, byte[][] Frames)
{
    private static readonly string[] Fields = ["receiptContract", "mode", "targetTripId", "reviewToken", "choices", "file"];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Reads exact text and file section bytes under the existing upload and multipart budgets.</summary>
    internal static async Task<TripLifecycleMultipart> ReadAsync(HttpRequest request, FormOptions limits, CancellationToken token)
    {
        if (request.QueryString.HasValue || request.Headers.ContainsKey("Content-Encoding")
            || !MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            throw TripLifecycleWire.Invalid();
        var boundary = HeaderUtilities.RemoveQuotes(type.Boundary).Value;
        if (boundary == null || boundary.Length == 0 || boundary.Length > limits.MultipartBoundaryLengthLimit
            || type.Parameters.Count(parameter => parameter.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase)) != 1)
            throw TripLifecycleWire.Invalid();
        var reader = new MultipartReader(boundary, request.Body)
        {
            HeadersCountLimit = limits.MultipartHeadersCountLimit,
            HeadersLengthLimit = limits.MultipartHeadersLengthLimit,
            BodyLengthLimit = WayfarerKmlParser.MaximumEncodedDocumentBytes
        };
        var parts = new Dictionary<string, List<byte[]>>(StringComparer.Ordinal);
        try { await ReadPartsAsync(reader, limits, parts, token); }
        catch (Exception error) when (error is InvalidDataException or DecoderFallbackException)
        {
            throw TripLifecycleWire.Invalid();
        }
        return Parse(parts);
    }

    /// <summary>Rejects contradictory disposition, duplicated scalars, unknown names and invalid UTF-8.</summary>
    private static async Task ReadPartsAsync(MultipartReader reader, FormOptions limits, Dictionary<string, List<byte[]>> parts,
        CancellationToken token)
    {
        var count = 0;
        while (await reader.ReadNextSectionAsync(token) is { } section)
        {
            if (++count > limits.ValueCountLimit
                || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase)
                || disposition.Parameters.Count(p => p.Name.Equals("name", StringComparison.OrdinalIgnoreCase)) != 1)
                throw TripLifecycleWire.Invalid();
            var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
            var file = disposition.FileName.HasValue || disposition.FileNameStar.HasValue;
            if (name == null || !Fields.Contains(name, StringComparer.Ordinal) || file != (name == "file")
                || parts.ContainsKey(name) && name != "choices") throw TripLifecycleWire.Invalid();
            var bytes = await TripLifecycleWire.ReadBytesAsync(section.Body,
                file ? WayfarerKmlParser.MaximumEncodedDocumentBytes : limits.ValueLengthLimit, token);
            if (!file && StrictUtf8.GetString(bytes).Contains('\0')) throw TripLifecycleWire.Invalid();
            if (!parts.TryGetValue(name, out var values)) parts.Add(name, values = []);
            values.Add(bytes);
        }
    }

    /// <summary>Distinguishes omitted mode from explicit Auto in the digest and validates Upsert controls.</summary>
    private static TripLifecycleMultipart Parse(Dictionary<string, List<byte[]>> parts)
    {
        string? Scalar(string name) => parts.TryGetValue(name, out var values) ? StrictUtf8.GetString(values[0]) : null;
        if (Scalar("receiptContract") != TripLifecycleWire.Contract
            || parts.GetValueOrDefault("file") is not [{ Length: > 0 } bytes]) throw TripLifecycleWire.Invalid();
        var mode = Scalar("mode") switch
        {
            null or "Auto" => TripImportMode.Auto,
            "CreateNew" => TripImportMode.CreateNew,
            "Upsert" => TripImportMode.Upsert,
            _ => throw TripLifecycleWire.Invalid()
        };
        var target = Scalar("targetTripId");
        var review = Scalar("reviewToken");
        var choices = parts.GetValueOrDefault("choices")?.Select(value => StrictUtf8.GetString(value)).ToArray() ?? [];
        if (mode != TripImportMode.Upsert && (target != null || review != null || choices.Length != 0)
            || mode == TripImportMode.Upsert && (target == null || string.IsNullOrEmpty(review) || choices.Any(string.IsNullOrEmpty)))
            throw TripLifecycleWire.Invalid();
        var frames = Fields.SelectMany(name =>
        {
            var values = parts.GetValueOrDefault(name) ?? [];
            return new[] { TripLifecycleWire.Text(name), TripLifecycleWire.Count(values.Count) }.Concat(values);
        }).ToArray();
        return new(mode, target == null ? null : TripLifecycleWire.ScopeId(target),
            review == null ? null : new NativeImportApproval(review, choices), bytes, frames);
    }
}
