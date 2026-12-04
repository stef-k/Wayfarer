using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Temporary advancing offsets. Durable placement and dismissals are read separately.</summary>
internal sealed class VisitPhotoScans : IDisposable
{
    internal readonly MemoryCache Cache = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });

    /// <summary>Releases only temporary search state.</summary>
    public void Dispose() => Cache.Dispose();
}

internal sealed record JournalMatch(JournalVisit Visit, double Metres, bool Dismissed, bool Added, string Handle);
internal sealed record JournalSuggestion(string Label, TimelinePhotoFacts Facts, JournalMatch[] Matches);
internal sealed record JournalBatch(string State, JournalSuggestion[] Photos, int Checked, int Requests, int ElapsedMs,
    string? NextCursor = null);

/// <summary>Explicit bounded searches centred on one saved Visit, with choices across all qualifying Visits.</summary>
internal sealed class VisitPhotoDiscovery(IDbContextFactory<ApplicationDbContext> factory, VisitPhotoStore store,
    VisitPhotoAuthority authority, VisitPhotoTokens tokens, ImmichMediaProvider provider, VisitPhotoScans scans)
{
    internal async Task<JournalBatch> ReadAsync(string owner, Guid id, string? cursor, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await using var coordinator = await factory.CreateDbContextAsync(budget.Token);
            await using var slot = await coordinator.Database.BeginTransactionAsync(budget.Token);
            // Share the remote scan permit with Timeline, without sharing their preferences or results.
            var key = "Wayfarer.TimelinePhotos.Discovery:" + owner;
            if (!await coordinator.Database.SqlQuery<bool>($"""
                SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS "Value"
                """).SingleAsync(budget.Token)) return Empty("busy", clock);
            return await ScanAsync(owner, id, cursor, clock, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Empty("interrupted", clock); }
    }

    private async Task<JournalBatch> ScanAsync(string owner, Guid id, string? cursor, Stopwatch clock, CancellationToken ct)
    {
        var initial = await authority.ReadAsync(owner, ct);
        if (!initial.Settings.Enabled) return Empty("off", clock);
        if (initial.Access == null) return Empty("unavailable", clock);
        if (await store.VisitAsync(owner, id, false, ct) is not { Matchable: true } target) return Empty("no-saved-pin-or-interval", clock);
        var visits = await ChoicesAsync(initial, target, ct);
        var binding = Binding(initial, target, visits);
        var found = scans.Cache.Get<Scan>(binding);
        var offset = tokens.Read<Offset>("scan", cursor);
        if (cursor != null && (found == null || offset?.Binding != binding || offset.Step != found.Step)) return Empty("stale", clock);
        var start = cursor == null ? new Scan(null, Guid.NewGuid(), "partial", 0, []) : found;
        if (start == null) return Empty("stale", clock);
        var (scan, requests) = await StepAsync(initial, target, start, clock, ct);
        var suggestions = await ProjectAsync(initial, target, visits, scan.Assets, ct);
        var current = await store.VisitAsync(owner, id, false, ct);
        if (current != target || Binding(initial, target, await ChoicesAsync(initial, target, ct)) != binding ||
            !await authority.IsCurrentAsync(initial, ct)) return Empty("stale", clock);
        scans.Cache.Set(binding, scan, new MemoryCacheEntryOptions().SetSlidingExpiration(TimeSpan.FromMinutes(15))
            .SetSize(256L + scan.Assets.Length * 1400L));
        var state = scan.State == "exhausted" && suggestions.Length == 0 ? "empty" : scan.State;
        return new(state, suggestions, scan.Checked, requests, (int)clock.ElapsedMilliseconds,
            scan.State == "exhausted" ? null : tokens.Write("scan", new Offset(binding, scan.Step)));
    }

    /// <summary>Preserves the last successful provider offset on interruption, deduplicating IMAGE results.</summary>
    private async Task<(Scan Scan, int Requests)> StepAsync(TimelinePhotoAuthority initial, JournalVisit target,
        Scan start, Stopwatch clock, CancellationToken ct)
    {
        using var pages = CancellationTokenSource.CreateLinkedTokenSource(ct);
        pages.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, 10_500 - clock.ElapsedMilliseconds)));
        if (initial.Access is not { } access) return (start with { State = "unavailable" }, 0);
        var after = target.Arrived.AddMinutes(-initial.Settings.Minutes);
        var before = target.Until.AddMinutes(initial.Settings.Minutes);
        var assets = start.Assets.ToDictionary(asset => asset.Id);
        var next = start.Cursor;
        var seen = start.Checked;
        var requests = 0;
        var state = "partial";
        try
        {
            while (requests < 3)
            {
                pages.Token.ThrowIfCancellationRequested();
                requests++;
                var page = await provider.TimelinePageAsync(access, after, before, next, pages.Token);
                foreach (var asset in page.Matches)
                    if (asset.Facts is { } facts && VisitPhotoAuthority.Distance(target, facts, initial.Settings) != null)
                        assets.TryAdd(asset.Id, asset);
                seen += page.Checked;
                next = page.Next;
                if (next == null) { state = "exhausted"; break; }
            }
        }
        catch (PhotoProviderUnavailable) { state = "interrupted"; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { state = "interrupted"; }
        return (new(next, Guid.NewGuid(), state, seen, assets.Values.ToArray()), requests);
    }

    private async Task<JournalSuggestion[]> ProjectAsync(TimelinePhotoAuthority initial, JournalVisit target,
        List<JournalVisit> visits, ImmichAsset[] assets, CancellationToken ct)
    {
        if (assets.Length == 0) return [];
        var pairs = (await store.ScanPairsAsync(initial.Owner, initial.Profile.ConnectionId,
            assets.Select(item => item.Id).ToArray(), visits.Select(item => item.Id).ToArray(), ct)).ToHashSet();
        var result = new List<JournalSuggestion>();
        foreach (var asset in assets)
        {
            ct.ThrowIfCancellationRequested();
            if (asset.Facts is not { } facts) continue;
            var media = initial.Handle(asset.Id) with { Facts = facts, Settings = initial.Settings.Revision };
            var matches = visits.Select(visit => (Visit: visit, Metres: VisitPhotoAuthority.Distance(visit, facts, initial.Settings)))
                .Where(item => item.Metres.HasValue).Select(item => new JournalMatch(item.Visit, item.Metres.GetValueOrDefault(),
                    pairs.Contains(new(asset.Id, item.Visit.Id, true)), pairs.Contains(new(asset.Id, item.Visit.Id, false)),
                    tokens.Write("media", new JournalMedia(media, item.Visit.Id, item.Visit.Lifetime, item.Visit.Version,
                        target.Id, target.Version)))).ToArray();
            result.Add(new JournalSuggestion(asset.Name, facts, matches));
        }
        return result.ToArray();
    }

    // Both the selected search interval and other Visit intervals are padded.
    private Task<List<JournalVisit>> ChoicesAsync(TimelinePhotoAuthority initial, JournalVisit target, CancellationToken ct) =>
        store.OverlapAsync(initial.Owner, target.Arrived.AddMinutes(-2 * initial.Settings.Minutes),
            target.Until.AddMinutes(2 * initial.Settings.Minutes), ct);

    private static string Binding(TimelinePhotoAuthority initial, JournalVisit target, List<JournalVisit> visits) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            initial.Owner, initial.Profile.Revision, Policy = initial.Policy.Revision, initial.Settings, target, visits
        })));

    private static JournalBatch Empty(string state, Stopwatch clock) => new(state, [], 0, 0, (int)clock.ElapsedMilliseconds);
    private sealed record Offset(string Binding, Guid Step);
    private sealed record Scan(string? Cursor, Guid Step, string State, int Checked, ImmichAsset[] Assets);
}
