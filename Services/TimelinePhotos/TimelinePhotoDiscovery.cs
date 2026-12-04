using Wayfarer.Util;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Owner-only Day choices. One photo can point to several recorded stops, each with its own dismissal.</summary>
internal sealed record TimelinePhotoMatch(int Location, Guid Version, DateTime Instant, string Zone, double Metres,
    bool Dismissed, bool Added);
internal sealed record TimelinePhotoSuggestion(string Handle, string Label, TimelinePhotoFacts Facts, int? AttachedAt,
    TimelinePhotoMatch[] Matches);
internal sealed record TimelinePhotoBatch(string State, TimelinePhotoSuggestion[] Photos, int Checked, int Requests,
    int ElapsedMs, string? NextCursor = null);

/// <summary>Transient scan cache, separate from durable placement, dismissal and preference state.</summary>
internal sealed class TimelinePhotoScans : IDisposable
{
    internal readonly MemoryCache Days = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });
    private readonly ConcurrentDictionary<string, CancellationTokenSource> active = new();

    /// <summary>Registers a cancellable local scan after the cross-process one-step permit is acquired.</summary>
    internal void Start(string owner, CancellationTokenSource source) => active[owner] = source;
    internal void End(string owner, CancellationTokenSource source) => active.TryRemove(new(owner, source));

    /// <summary>Stops same-process remote work immediately when saved matching preferences change.</summary>
    internal void Cancel(string owner)
    {
        if (active.TryGetValue(owner, out var source))
            try { source.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Releases only in-memory scan state.</summary>
    public void Dispose() => Days.Dispose();
}

/// <summary>Shares one unfiltered bounded search across a private civil Day, with an opaque advancing offset.</summary>
internal sealed class TimelinePhotoDiscovery(ApplicationDbContext db, IDbContextFactory<ApplicationDbContext> factory,
    IDataProtectionProvider protection, TimelinePhotoStore store, TimelinePhotoAuthorityReader authority,
    ImmichMediaProvider provider, TimelinePhotoTokens tokens, TimelinePhotoScans scans)
{
    private sealed record Offset(string Binding, Guid Step);
    private sealed record Scan(string? Cursor, Guid Step, string State, int Checked, ImmichAsset[] Assets);

    /// <summary>One nonwaiting owner permit, plus a short provider budget that reserves time for final validation.</summary>
    internal async Task<TimelinePhotoBatch> ReadAsync(string owner, TimelineCalendarScope scope, string? cursor,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await using var coordinator = await factory.CreateDbContextAsync(budget.Token);
            await using var slot = await coordinator.Database.BeginTransactionAsync(budget.Token);
            var key = "Wayfarer.TimelinePhotos.Discovery:" + owner;
            if (!await coordinator.Database.SqlQuery<bool>($"""
                SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS "Value"
                """).SingleAsync(budget.Token)) return Empty("busy", clock);
            scans.Start(owner, budget);
            try { return await ReadUnderSlotAsync(owner, scope, cursor, clock, budget.Token); }
            finally { scans.End(owner, budget); }
        }
        catch (HistoryQualificationException) { return Empty("unavailable", clock); }
        catch (HistoryRequestException) { return Empty("unavailable", clock); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Empty("interrupted", clock); }
    }

    /// <summary>Searches only when a configured, enabled owner has eligible records for the exact civil Day.</summary>
    private async Task<TimelinePhotoBatch> ReadUnderSlotAsync(string owner, TimelineCalendarScope scope,
        string? cursor, Stopwatch clock, CancellationToken ct)
    {
        var initial = await authority.ReadAsync(owner, ct);
        if (!initial.Settings.Enabled) return Empty("off", clock);
        if (initial.Access == null) return Empty("unavailable", clock);
        await new HistoryReadService(db, new HistoryCursor(protection)).PrepareQueryAsync(owner, scope.Query, ct);
        var stops = await store.DayAsync(owner, scope, ct);
        if (stops.Count == 0) return Empty("empty", clock);
        var key = Binding(initial, scope, stops);
        var found = scans.Days.Get<Scan>(key);
        var start = found ?? new(null, Guid.NewGuid(), "partial", 0, []);
        var offset = tokens.Read<Offset>("scan", cursor);
        if (cursor != null && (found == null || offset?.Binding != key || offset.Step != start.Step))
            return Empty("stale", clock);
        var (scan, requests) = found != null && cursor == null || start.State == "exhausted"
            ? (start, 0) : await StepAsync(initial, stops, start, clock, ct);

        var suggestions = await ProjectAsync(initial, stops, scan.Assets, ct);
        if (Binding(initial, scope, await store.DayAsync(owner, scope, ct)) != key ||
            !await authority.IsCurrentAsync(initial, ct))
            return Empty("stale", clock);
        scans.Days.Set(key, scan, new MemoryCacheEntryOptions().SetSlidingExpiration(TimeSpan.FromMinutes(15))
            .SetSize(256L + scan.Assets.Length * 1400L));
        var state = scan.State == "exhausted" && suggestions.Length == 0 ? "empty" : scan.State;
        return new(state, suggestions, scan.Checked, requests, (int)clock.ElapsedMilliseconds,
            scan.State == "exhausted" ? null : tokens.Write("scan", new Offset(key, scan.Step)));
    }

    /// <summary>The provider's cursor is offset-based, not a snapshot. Preserve the last successful page on interruption.</summary>
    private async Task<(Scan Scan, int Requests)> StepAsync(TimelinePhotoAuthority initial, List<TimelinePhotoStop> stops,
        Scan start, Stopwatch clock, CancellationToken ct)
    {
        using var pages = CancellationTokenSource.CreateLinkedTokenSource(ct);
        pages.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, 11_000 - clock.ElapsedMilliseconds)));
        var after = stops[0].Instant.AddMinutes(-initial.Settings.Minutes);
        var before = stops[^1].Instant.AddMinutes(initial.Settings.Minutes);
        var assets = start.Assets.ToDictionary(asset => asset.Id);
        var next = start.Cursor;
        var seen = start.Checked;
        var requests = 0;
        var state = "partial";
        try
        {
            for (; requests < 3;)
            {
                pages.Token.ThrowIfCancellationRequested();
                requests++;
                var page = await provider.TimelinePageAsync(initial.Access!, after, before, next, pages.Token);
                var matches = page.Matches.Where(asset => asset.Facts is { } facts &&
                    MatchingStops(initial, stops, facts, pages.Token).Any()).ToArray();
                foreach (var asset in matches) assets.TryAdd(asset.Id, asset);
                seen += page.Checked;
                next = page.Next;
                if (next == null) { state = "exhausted"; break; }
            }
        }
        catch (PhotoProviderUnavailable) { state = "interrupted"; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { state = "interrupted"; }
        return (new(next, Guid.NewGuid(), state, seen, assets.Values.ToArray()), requests);
    }

    /// <summary>Reprojects choices independently of provider paging, including persisted dismissals and current placement.</summary>
    private async Task<TimelinePhotoSuggestion[]> ProjectAsync(TimelinePhotoAuthority initial,
        List<TimelinePhotoStop> stops, ImmichAsset[] assets, CancellationToken ct)
    {
        if (assets.Length == 0) return [];
        var connection = initial.Profile.ConnectionId;
        var ids = assets.Select(asset => asset.Id).ToArray();
        var locations = stops.Select(stop => stop.Id).ToArray();
        var placements = await db.Database.SqlQuery<ScanPlacement>($"""
            SELECT asset AS "Asset", location AS "Location" FROM public.timeline_photo_placements
            WHERE owner = {initial.Owner} AND connection = {connection} AND asset = ANY({ids}) AND location IS NOT NULL
            """).ToDictionaryAsync(row => row.Asset, row => row.Location, ct);
        var pairs = (await db.Database.SqlQuery<ScanDismissal>($"""
            SELECT asset AS "Asset", location AS "Location" FROM public.timeline_photo_dismissals
            WHERE location = ANY({locations}) AND connection = {connection} AND asset = ANY({ids})
            """).ToListAsync(ct)).ToHashSet();
        return assets.Select(asset => Suggest(initial, stops, asset, placements, pairs, ct)).ToArray();
    }

    /// <summary>Every qualifying stop is selectable separately and reported in chronological order.</summary>
    private TimelinePhotoSuggestion Suggest(TimelinePhotoAuthority initial, List<TimelinePhotoStop> stops, ImmichAsset asset,
        Dictionary<Guid, int> placements, HashSet<ScanDismissal> pairs, CancellationToken ct)
    {
        int? at = placements.TryGetValue(asset.Id, out var location) ? location : null;
        var facts = asset.Facts!;
        var matches = MatchingStops(initial, stops, facts, ct)
            .Select(item => new TimelinePhotoMatch(item.Stop.Id, item.Stop.Version, item.Stop.Instant, item.Stop.Zone,
                item.Metres, pairs.Contains(new(asset.Id, item.Stop.Id)), at == item.Stop.Id)).ToArray();
        return new(tokens.Write("handle", initial.Handle(asset.Id) with { Facts = facts, Settings = initial.Settings.Revision }),
            asset.Name, facts, at, matches);
    }

    /// <summary>Only records in the inclusive UTC interval need a distance check, even on densely recorded days.</summary>
    private static IEnumerable<(TimelinePhotoStop Stop, double Metres)> MatchingStops(TimelinePhotoAuthority initial,
        List<TimelinePhotoStop> stops, TimelinePhotoFacts facts, CancellationToken ct)
    {
        var before = facts.Instant.AddMinutes(-initial.Settings.Minutes);
        var after = facts.Instant.AddMinutes(initial.Settings.Minutes);
        var low = 0;
        var high = stops.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (stops[middle].Instant < before) low = middle + 1;
            else high = middle;
        }
        for (var index = low; index < stops.Count && stops[index].Instant <= after; index++)
        {
            ct.ThrowIfCancellationRequested();
            var stop = stops[index];
            if (initial.Distance(stop, facts) is double metres) yield return (stop, metres);
        }
    }

    /// <summary>Hashes the complete stop snapshot without placing coordinates or time evidence in cursor URLs.</summary>
    private static string Binding(TimelinePhotoAuthority initial, TimelineCalendarScope scope, List<TimelinePhotoStop> stops) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            initial.Owner, initial.Profile.Revision, Policy = initial.Policy.Revision, initial.Settings,
            scope.Date, scope.Query.Scope.TimeBasis, scope.Query.Zone.Id, Stops = stops
        })));

    private static TimelinePhotoBatch Empty(string state, Stopwatch clock) => new(state, [], 0, 0, (int)clock.ElapsedMilliseconds);
    private sealed record ScanDismissal(Guid Asset, int Location);
    private sealed record ScanPlacement(Guid Asset, int Location);
}
