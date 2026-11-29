using System.Text.Json;
using Wayfarer.Models.Dtos.Editor;
using static Wayfarer.Services.TripMetadataReceipts.TripStructureBodies;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Parses exact protected Segment shapes before reusing the editor's domain grammar.</summary>
internal static class SegmentReceiptBodies
{
    private static readonly string[] RouteFields = ["fromPlaceId", "toPlaceId", "waypointPlaceIds",
        "waypointRouteVertexIndices", "mode", "estimatedDistanceKm", "estimatedDurationMinutes", "estimatedDurationSource", "route"];

    /// <summary>Reads a complete draft and its additional locked anchor and creation-order originals.</summary>
    internal static SegmentReceiptDraft Draft(JsonElement payload, bool create)
    {
        Require(payload, ["expected", "value"]);
        var expected = payload.GetProperty("expected");
        Require(expected, create ? ["anchors", "segmentOrder"] : ["anchors"], create ? null : ["durationToken"]);
        var value = payload.GetProperty("value");
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        if (value.TryGetProperty("contract", out _))
        {
            if (create) throw Invalid();
            Require(value, [.. RouteFields, "contract", "originalRouteToken"], ["expected", "changes", "proposal", "durationChange"]);
            CheckScalars(value);
        }
        else Require(value, [.. RouteFields, "aggregateConcurrencyToken", "notesHtml"], ["title", "proposal", "durationChange"]);

        if (value.GetProperty("estimatedDurationSource").ValueKind != JsonValueKind.String
            || value.GetProperty("estimatedDurationSource").GetString() is not ("Automatic" or "Manual")) throw Invalid();
        foreach (var key in new[] { "fromPlaceId", "toPlaceId" })
            if (value.GetProperty(key).ValueKind != JsonValueKind.Null) _ = Id(value.GetProperty(key));
        _ = Array(value.GetProperty("waypointPlaceIds")).Select(Id).ToArray();
        if (value.TryGetProperty("proposal", out var proposal) && proposal.ValueKind != JsonValueKind.Null)
        {
            Require(proposal, ["proposalId", "protectedContext"], ["manualDurationOverride"]);
            _ = Id(proposal.GetProperty("proposalId"));
        }
        var line = value.GetProperty("route");
        if (line.ValueKind != JsonValueKind.Null) Require(line, ["type", "coordinates"]);

        CheckLegacyEstimate(value.GetProperty("estimatedDistanceKm"));
        CheckLegacyEstimate(value.GetProperty("estimatedDurationMinutes"));
        var duration = value.TryGetProperty("durationChange", out var rawChange) ? SegmentDuration.Parse(rawChange) : null;
        var durationToken = expected.TryGetProperty("durationToken", out var rawToken) ? Opaque(rawToken) : null;
        if (create ? duration is { Minutes: null } : (duration == null) != (durationToken == null)) throw Invalid();
        var incumbent = JsonSerializer.SerializeToElement(value.EnumerateObject().Where(field => field.Name != "durationChange")
            .ToDictionary(field => field.Name, field => field.Name == "estimatedDurationSource"
                ? JsonSerializer.SerializeToElement("Automatic") : field.Value));
        if (!EditorSegmentRequestParser.TryParseSave(incumbent, out var draft, out _)
            || create && (draft.AggregateConcurrencyToken != null || draft.Proposal != null)
            || !create && !draft.IndependentRoute && string.IsNullOrWhiteSpace(draft.AggregateConcurrencyToken))
            throw Invalid();

        var anchors = Array(expected.GetProperty("anchors")).Select(Anchor).ToArray();
        if (!StrictlyAscending(anchors.Select(item => item.PlaceId))) throw Invalid();
        return new(draft, anchors, create ? Order(expected.GetProperty("segmentOrder")) : null, duration, durationToken);
    }

    /// <summary>Checks historical slots for shape only. The explicit intent owns measurement authority.</summary>
    private static void CheckLegacyEstimate(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Null && (value.ValueKind != JsonValueKind.Number
            || !value.TryGetDouble(out var number) || !double.IsFinite(number))) throw Invalid();
    }

    /// <summary>Reads complete, canonically sorted stored positions.</summary>
    internal static SegmentReceiptPosition[] Order(JsonElement value)
    {
        var positions = Array(value).Select(item =>
        {
            Require(item, ["id", "displayOrder"]);
            var order = item.GetProperty("displayOrder");
            if (order.ValueKind != JsonValueKind.Number || !order.TryGetInt32(out var number)) throw Invalid();
            return new SegmentReceiptPosition(Id(item.GetProperty("id")), number);
        }).ToArray();
        if (positions.DistinctBy(item => item.Id).Count() != positions.Length
            || !positions.SequenceEqual(positions.OrderBy(item => item.DisplayOrder).ThenBy(item => item.Id))) throw Invalid();
        return positions;
    }

    /// <summary>Requires closed, case-sensitive object keys.</summary>
    internal static void Require(JsonElement value, string[] required, string[]? optional = null)
    {
        if (value.ValueKind != JsonValueKind.Object || required.Any(key => !value.TryGetProperty(key, out _))
            || value.EnumerateObject().Any(field => !required.Contains(field.Name) && optional?.Contains(field.Name) != true))
            throw Invalid();
    }

    /// <summary>Reads bounded nonempty opaque inputs.</summary>
    internal static string Opaque(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : throw Invalid();

    /// <summary>Reads a nonzero UUID in canonical form.</summary>
    internal static Guid Id(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty
        && value.GetString() == id.ToString("D") ? id : throw Invalid();

    /// <summary>Enumerates one strict array.</summary>
    internal static JsonElement.ArrayEnumerator Array(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw Invalid();

    /// <summary>Reads paired scalar maps with identical selected keys.</summary>
    private static void CheckScalars(JsonElement value)
    {
        var hasExpected = value.TryGetProperty("expected", out var expected);
        var hasChanges = value.TryGetProperty("changes", out var changes);
        if (hasExpected != hasChanges) throw Invalid();
        if (!hasExpected) return;
        Require(expected, [], ["title", "notesHtml"]);
        Require(changes, [], ["title", "notesHtml"]);
        var originals = expected.EnumerateObject().ToArray();
        var desired = changes.EnumerateObject().ToArray();
        if (originals.Length != desired.Length || originals.Any(item => !changes.TryGetProperty(item.Name, out _))
            || originals.Concat(desired).Any(item => item.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
            throw Invalid();
    }

    /// <summary>Reads an exact canonical comparison, including a digested unusable Point.</summary>
    private static SegmentReceiptAnchor Anchor(JsonElement row)
    {
        Require(row, ["placeId", "regionId", "location"]);
        var location = row.GetProperty("location");
        if (location.ValueKind == JsonValueKind.Object)
        {
            Require(location, ["kind", "digest"]);
            if (Opaque(location.GetProperty("kind")) != "unusable"
                || !TripMetadataIdentity.IsDigest(Opaque(location.GetProperty("digest")))) throw Invalid();
        }
        else if (location.ValueKind != JsonValueKind.Null)
        {
            var coordinates = Array(location).ToArray();
            if (coordinates.Length != 2 || !ValidNumber(coordinates[0], -180, 180)
                || !ValidNumber(coordinates[1], -90, 90)) throw Invalid();
        }
        return new(Id(row.GetProperty("placeId")), Id(row.GetProperty("regionId")), location);
    }

    /// <summary>Verifies a finite coordinate in the named axis bounds.</summary>
    private static bool ValidNumber(JsonElement value, double min, double max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && number >= min && number <= max;

    /// <summary>Rejects duplicate or noncanonical comparison rows.</summary>
    private static bool StrictlyAscending(IEnumerable<Guid> ids)
    {
        var vector = ids.ToArray();
        return vector.SequenceEqual(vector.Distinct().Order());
    }
}

/// <summary>Parsed draft and additional anchor/order originals.</summary>
internal sealed record SegmentReceiptDraft(EditorSegmentSaveRequest Value, SegmentReceiptAnchor[] Anchors,
    SegmentReceiptPosition[]? Order, SegmentDurationChange? Duration, string? DurationToken);

/// <summary>Exact stored Segment position before or after a transaction.</summary>
internal sealed record SegmentReceiptPosition(Guid Id, int DisplayOrder);

/// <summary>Exact owned anchor original, independent of the display coordinate.</summary>
internal sealed record SegmentReceiptAnchor(Guid PlaceId, Guid RegionId, JsonElement Location);
