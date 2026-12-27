using System.Text.Json;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Models.Dtos;

/// <summary>Strict per-field originals and dirty intent for the paired Trip metadata operation.</summary>
internal sealed record TripMetadataConditionalRequest(Dictionary<string, object?> Expected, Dictionary<string, object?> Changes)
{
    /// <summary>Original owner comparison, independent of selected fields and their originals.</summary>
    internal string? ReplacementBase { get; init; }

    /// <summary>Parses only the selected fields, preserving explicit null originals and rejecting ambiguous input.</summary>
    internal static async Task<TripMetadataConditionalRequest> ReadAsync(Stream body, bool web, CancellationToken token, string? contract = null)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: token);
            var root = Fields(document.RootElement, contract != null ? ["expected", "changes", "receiptContract", "replacementBase"] : ["expected", "changes", "replacementBase"]);
            if (contract != null && (!root.TryGetValue("receiptContract", out var marker) || marker.ValueKind != JsonValueKind.String
                || marker.GetString() != contract))
                throw Invalid("receiptContract", "A matching supported receipt contract is required.");
            if (!root.TryGetValue("expected", out var expected) || !root.TryGetValue("changes", out var changes))
                throw Invalid("request", "Both expected and changes objects are required.");
            string[] allowed = web ? ["name", "notesHtml", "isPublic", "coverImage", "center", "zoom", "contributionPolicy", "credits"] : ["name", "notes", "contributionPolicy", "credits"];
            var originals = Fields(expected, allowed);
            var desired = Fields(changes, allowed);
            var parsed = new TripMetadataConditionalRequest([], []);
            foreach (var (key, value) in desired)
            {
                var canonicalKey = key == "notesHtml" ? "notes" : key;
                var next = ReadValue(key, value, true);
                // Bearer null Notes means Unchanged. Web Clear must also be an explicit empty string.
                if (canonicalKey == "notes" && next == null)
                {
                    if (originals.TryGetValue(key, out var ignored))
                    {
                        if (contract == TripMetadataIdentity.Version2)
                            throw Invalid(key, "Omit the original for unchanged Notes.");
                        ReadValue(key, ignored, false);
                    }
                    continue;
                }
                if (!originals.TryGetValue(key, out var original)) throw Invalid(key, "An original value is required for each changed field.");
                parsed.Expected[canonicalKey] = ReadValue(key, original, false);
                parsed.Changes[canonicalKey] = next;
            }
            ReadDependencies(parsed, originals, desired, contract);
            if (parsed.Changes.Count == 0) throw Invalid("changes", "At least one effective field change is required.");
            if (contract == TripMetadataIdentity.Version && parsed.Changes.Keys.Any(field => field is not ("name" or "notes")))
                throw Invalid("changes", "Trip save receipts support Name and Notes only.");
            return parsed with { ReplacementBase = TripReplacement.Parse(document.RootElement) };
        }
        catch (FormatException) { throw Invalid("credits", "Check the contribution policy and complete readable credits."); }
        catch (JsonException) { throw Invalid("request", "The request must be valid JSON."); }
    }

    /// <summary>Publication compares the reviewed policy even when it is outside the write set.</summary>
    private static void ReadDependencies(TripMetadataConditionalRequest request, Dictionary<string, JsonElement> originals,
        Dictionary<string, JsonElement> desired, string? contract)
    {
        var publication = contract == TripMetadataIdentity.Version2 && request.Changes.GetValueOrDefault("isPublic") is true;
        if (originals.Keys.Except(desired.Keys).Any(key => !publication || key != "contributionPolicy"))
            throw Invalid("expected", "Originals must correspond to requested fields.");
        if (!publication || desired.ContainsKey("contributionPolicy")) return;
        if (!originals.TryGetValue("contributionPolicy", out var policy))
            throw Invalid("contributionPolicy", "The reviewed contribution policy is required.");
        request.Expected.Add("contributionPolicy", ReadValue("contributionPolicy", policy, false));
    }

    /// <summary>Checks each object once so duplicate, unknown, and wrongly cased properties fail closed.</summary>
    internal static Dictionary<string, JsonElement> Fields(JsonElement value, string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid("request", "An object is required.");
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
        {
            if (!allowed.Contains(field.Name) || !result.TryAdd(field.Name, field.Value))
                throw Invalid("request", "Unknown or duplicate fields are not supported.");
        }
        return result;
    }

    /// <summary>Canonicalizes authored Notes only; expected values retain null and original scalar identity.</summary>
    private static object? ReadValue(string key, JsonElement value, bool desired) => key switch
    {
        "name" => ReadName(value, desired),
        "contributionPolicy" => TripCreditCodec.Policy(NullableString(key, value)),
        "credits" => TripCreditCodec.Write(TripCreditCodec.Read(value.GetRawText())),
        "notes" or "notesHtml" => ReadNotes(key, value, desired),
        "isPublic" when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        "coverImage" => ReadCover(value, desired),
        "center" => ReadCenter(value, desired),
        "zoom" => ReadZoom(value, desired),
        _ => throw Invalid(key, "The field has an invalid value.")
    };

    /// <summary>Validates new names while retaining the exact original identity of legacy stored names.</summary>
    private static string ReadName(JsonElement value, bool desired)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid("name", "Name must be a string.");
        var name = value.GetString()!;
        if (!desired) return name;
        name = name.Trim();
        if (name.Length is < 1 or > 200) throw Invalid("name", "Name must contain 1 through 200 characters.");
        return name;
    }

    /// <summary>Applies the shared published HTML policy without conflating null and explicit Clear.</summary>
    private static string? ReadNotes(string key, JsonElement value, bool desired)
    {
        var notes = NullableString(key, value);
        if (desired && RichNotes.ContainsDataImageSource(notes))
            throw Invalid(key, "Notes images must use external image URLs, not data:image sources.");
        // Submitted originals are frozen proof values; only authored replacements use current normalization.
        return desired ? RichNotes.Normalize(notes) : notes;
    }

    /// <summary>Retains exact original URLs; desired URLs use the existing trim/HTTP policy.</summary>
    private static string? ReadCover(JsonElement value, bool desired)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        var fields = Fields(value, ["rawUrl"]);
        if (!fields.TryGetValue("rawUrl", out var raw)) throw Invalid("coverImage.rawUrl", "The field is required.");
        var url = NullableString("coverImage.rawUrl", raw);
        if (!desired) return url;
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || ImageProxyHelper.IsLiveTripPhoto(uri))
            throw Invalid("coverImage.rawUrl", "Cover image URL must be an absolute HTTP or HTTPS URL.");
        return url;
    }

    /// <summary>Desired centers are finite pairs or Clear; originals also admit partial legacy pairs.</summary>
    internal static TripMetadataCenter ReadCenter(JsonElement value, bool desired)
    {
        if (value.ValueKind == JsonValueKind.Null) return new(null, null);
        var fields = Fields(value, ["latitude", "longitude"]);
        if (!fields.TryGetValue("latitude", out var lat) || !fields.TryGetValue("longitude", out var lon))
            throw Invalid("center", "Both coordinates are required.");
        return new(Coordinate(lat, "center.latitude", 90, desired), Coordinate(lon, "center.longitude", 180, desired));
    }

    /// <summary>Validates finite WGS84 input, preserving original nullable coordinates.</summary>
    private static double? Coordinate(JsonElement value, string key, int limit, bool desired)
    {
        if (!desired && value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number)
            || (desired && (number < -limit || number > limit)))
            throw Invalid(key, $"The coordinate must be finite and between {-limit} and {limit}.");
        return number;
    }

    /// <summary>Uses the existing view zoom limits without rejecting an originally published legacy integer.</summary>
    internal static int? ReadZoom(JsonElement value, bool desired)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var zoom) || (desired && (zoom < 0 || zoom > 19)))
            throw Invalid("zoom", "Zoom must be an integer from 0 through 19.");
        return zoom;
    }

    /// <summary>Distinguishes explicit null from invalid or omitted original strings.</summary>
    internal static string? NullableString(string key, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => throw Invalid(key, "The field must be a string or null.")
    };

    /// <summary>Returns field-keyed validation guidance without echoing private supplied values.</summary>
    internal static TripMetadataMutationRejected Invalid(string field, string message) =>
        new(400, "mutation-request-invalid", "Check the requested Trip fields.", new() { [field] = [message] });
}

/// <summary>Preserves both original nullable coordinates, including partially populated legacy values.</summary>
internal sealed record TripMetadataCenter(double? Latitude, double? Longitude);
