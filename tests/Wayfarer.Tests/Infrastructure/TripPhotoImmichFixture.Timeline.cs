using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Wayfarer.Tests.Infrastructure;

internal sealed partial class TripPhotoImmichFixture
{
    internal ConcurrentQueue<(string? Cursor, DateTimeOffset Start, DateTimeOffset End)> TimelineSearches { get; } = new();
    internal Func<string?, Task<bool>>? TimelineRequest { get; set; }
    internal int TimelinePages { get; set; } = 1;

    /// <summary>Exercises the structured v3.4.2 search with controlled continuation, bounds and interruption.</summary>
    private async Task SearchTimelineAsync(HttpContext context, JsonElement body, JsonElement filter)
    {
        Assert.Equal("IMAGE", filter.GetProperty("type").GetProperty("in")[0].GetString());
        Assert.Equal(100, body.GetProperty("size").GetInt32());
        Assert.True(body.GetProperty("withExif").GetBoolean());
        var range = filter.GetProperty("takenAt");
        var from = range.GetProperty("gte").GetDateTimeOffset();
        var to = range.GetProperty("lte").GetDateTimeOffset();
        var cursor = body.TryGetProperty("cursor", out var current) ? current.GetString() : null;
        TimelineSearches.Enqueue((cursor, from, to));
        if (TimelineRequest != null && !await TimelineRequest(cursor))
        {
            context.Response.StatusCode = 503;
            return;
        }
        var page = cursor == null ? 1 : int.Parse(cursor.AsSpan("fixture-".Length), System.Globalization.CultureInfo.InvariantCulture);
        var items = Assets.Where(item => item.Value.IndexedInstant >= from && item.Value.IndexedInstant <= to)
            .Select(item => AssetBody(item.Key, item.Value)).ToArray();
        // Repeating assets exercises deduplication across an offset continuation during library changes.
        await context.Response.WriteAsJsonAsync(new { assets = new { items,
            nextCursor = page < TimelinePages ? $"fixture-{page + 1}" : null } });
    }
}
