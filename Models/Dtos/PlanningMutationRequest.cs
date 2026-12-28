using Wayfarer.Services.TripMetadataReceipts;
using System.Text.Json;
using Wayfarer.Models.Planning;
using Wayfarer.Services;

namespace Wayfarer.Models.Dtos;

/// <summary>One explicit Set/Clear against the complete original aggregate and original direct parent.</summary>
internal sealed record PlanningMutationRequest(Guid ParentId, PlanningAggregate? Original, PlanningAggregate? Value)
{
    /// <summary>Original owner comparison, independent of selected fields and their originals.</summary>
    internal string? ReplacementBase { get; init; }

    /// <summary>Parses exact originals, including explicit absence; null input never acts as Clear.</summary>
    internal static async Task<PlanningMutationRequest> ReadAsync(Stream body, CancellationToken token)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(body, new JsonDocumentOptions { MaxDepth = 16 }, token);
            return Parse(document.RootElement) with { ReplacementBase = TripReplacement.Parse(document.RootElement) };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        { throw Invalid(); }
    }

    /// <summary>Applies the Planning parser, depth limit and typed refusal to the body after removal of the receipt marker.</summary>
    internal static PlanningMutationRequest Read(JsonElement payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload.GetRawText(), new JsonDocumentOptions { MaxDepth = 16 });
            return Parse(document.RootElement) with { ReplacementBase = TripReplacement.Parse(document.RootElement) };
        }
        catch (TripMetadataMutationRejected error) when (error.Code == "mutation-request-invalid")
        { throw Invalid(); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        { throw Invalid(); }
    }

    /// <summary>Binds the original and desired values consistently for both Planning routes.</summary>
    private static PlanningMutationRequest Parse(JsonElement payload)
    {
        var fields = PlaceStructuralRequest.Fields(payload, "expected", "operation", "value", "replacementBase");
        var expected = PlaceStructuralRequest.Fields(fields.GetValueOrDefault("expected"), "parentId", "planning");
        if (expected.Count != 2 || !expected["parentId"].TryGetGuid(out var parent) || parent == Guid.Empty) throw Invalid();
        var original = expected["planning"].ValueKind == JsonValueKind.Null ? null : PlanningCodec.Read(expected["planning"].GetRawText());
        var operation = fields.GetValueOrDefault("operation").GetString();
        if (operation == "clear" && !fields.ContainsKey("value")) return new(parent, original, null);
        if (operation != "set" || !fields.TryGetValue("value", out var value) || value.ValueKind != JsonValueKind.Object) throw Invalid();
        return new(parent, original, PlanningCodec.Read(value.GetRawText()));
    }

    /// <summary>Safe known-unapplied error, without submitted or current private content.</summary>
    private static TripMetadataMutationRejected Invalid() => new(400, "planning-request-invalid", "Provide Set or Clear and complete planning originals.",
        new() { ["planning"] = ["A valid operation, original parent and complete original planning (or explicit null) are required."] });
}
