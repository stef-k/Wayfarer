using System.Globalization;
using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Private status. Saved decisions and current restrictions remain separate.</summary>
internal sealed record JournalRestrictions(Guid DelayRevision, DateTime ReleaseUtc, bool Delayed, JournalAreas Areas)
{
    internal bool Allows(JournalUse use) => (!Delayed || use.DelayApproval == DelayRevision) &&
        (!Areas.Restricted || use.AreaApproval == use.AreaRules);
}

/// <summary>Visit and indexed-photo privacy checks, independent of Timeline publication.</summary>
internal sealed class VisitPhotoPrivacy(VisitPhotoStore store, TimeProvider clock)
{
    /// <summary>Both precise times clear the same inclusive UTC cutoff; invalid policy or evidence fails closed.</summary>
    internal async Task<JournalRestrictions?> ReadAsync(string owner, JournalVisit visit, TimelinePhotoFacts facts,
        CancellationToken ct)
    {
        if (!visit.Matchable || visit.Ended is not { } end || facts.Instant.Year is <= 1 or >= 9999) return null;
        var saved = await store.DelayAsync(owner, ct);
        if (saved == null || Delay(saved.Threshold) is not { } delay) return null;
        var latest = end > facts.Instant ? end : facts.Instant;
        if (latest > DateTime.MaxValue - delay) return null;
        var release = latest + delay;
        return new(saved.Revision, release, release > clock.GetUtcNow().UtcDateTime, await store.AreasAsync(owner, visit, facts, ct));
    }

    /// <summary>Matches Timeline's supported units and bounds, with an invariant decimal and a journal-only unset default.</summary>
    internal static TimeSpan? Delay(string? threshold)
    {
        if (string.IsNullOrEmpty(threshold)) return TimeSpan.FromDays(1);
        if (threshold == "now") return TimeSpan.Zero;
        var numeric = threshold.AsSpan(0, threshold.Length - 1);
        if (numeric.IsEmpty || !char.IsAsciiDigit(numeric[0]) || !char.IsAsciiDigit(numeric[^1]) ||
            !double.TryParse(numeric, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
        var (hours, max) = char.ToLowerInvariant(threshold[^1]) switch
        {
            'h' => (1, 175200), 'd' => (24, 7300), 'w' => (168, 1043),
            'm' => (720, 240), 'y' => (8760, 20), _ => (0, 0)
        };
        return hours > 0 && value >= 0.1 / hours && value <= max ? TimeSpan.FromHours(value * hours) : null;
    }
}
