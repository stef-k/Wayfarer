using System.Text.Json;
using Wayfarer.Models.Dtos;

namespace Wayfarer.Services;

/// <summary>Established overflow of the complete success body, distinct from timeouts and local failures.</summary>
internal sealed class PlanningCheckOverflowException : Exception;

/// <summary>Only the mobile representation replaces inline WB3 candidates with response-local references.</summary>
internal static class MobilePlanningCheck
{
    internal const int Limit = 4 * 1024 * 1024;

    /// <summary>Inventory interns each distinct ordered list. Assign indices in first-use order.</summary>
    internal static Task<byte[]> PrepareAsync(PlanningCheckResult result, JsonSerializerOptions options, CancellationToken token)
    {
        Dictionary<IReadOnlyList<string>, int> indices = new(ReferenceEqualityComparer.Instance);
        List<IReadOnlyList<string>> lists = [];
        var inventory = result.Inventory.Select(item =>
        {
            token.ThrowIfCancellationRequested();
            if (!indices.TryGetValue(item.ParentWindows, out var index))
            {
                index = lists.Count;
                indices.Add(item.ParentWindows, index);
                lists.Add(item.ParentWindows);
            }
            return new
            {
                item.Key, item.Kind, item.TargetId, item.ParentId, item.Name, item.Entry,
                item.Selected, parentWindowListIndex = index, item.Dependency
            };
        }).ToArray();
        return SerializeAsync(new
        {
            contract = "mobile-planning-check-1", result.OwnerId, result.TripId, result.ZoneRulesVersion,
            inventory, result.Findings, result.Setup, result.Reused, result.Invalidated, result.EstimateSources,
            result.MovementEvidence, parentWindowLists = lists
        }, options, token);
    }

    /// <summary>Count actual UTF-8 bytes before compression or HTTP disclosure, including JSON escaping.</summary>
    internal static async Task<byte[]> SerializeAsync(object body, JsonSerializerOptions options, CancellationToken token)
    {
        using var buffer = new AssessmentBuffer();
        await JsonSerializer.SerializeAsync(buffer, body, options, token);
        return buffer.ToArray();
    }

    /// <summary>Stop the async serializer at the first write that would exceed the inclusive ceiling.</summary>
    private sealed class AssessmentBuffer : MemoryStream
    {
        /// <inheritdoc/>
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.Length > Limit - Length) throw new PlanningCheckOverflowException();
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
