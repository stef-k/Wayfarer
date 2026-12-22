using System.Globalization;
using System.Text;
using Wayfarer.Models.Planning;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>One inclusive calendar request. Empty Trip selection deliberately means all owned Trips.</summary>
internal sealed record ScheduleRange(DateOnly From, DateOnly To, Guid[] TripIds, string? Search = null,
    int Page = 1, bool IncludeLoose = false)
{
    /// <summary>Reject null selections and ambiguous identifiers before owner lookup.</summary>
    internal bool IsValid() => From <= To && Page > 0 && TripIds != null && !TripIds.Contains(Guid.Empty);

    /// <summary>Match endpoints at their authored precision and interiors only with reliable continuity.</summary>
    internal bool Includes(ScheduleOccurrence item)
    {
        var when = item.Entry.When;
        var start = (when.Value ?? when.Start?.Value)?.Local;
        var end = (when.End?.Value ?? item.DerivedEnd)?.Local;
        if (start == null && end == null) return IncludeLoose;
        var first = From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var last = To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool Within(string? value) => value != null && Compare(value, first) >= 0 && Compare(value, last) <= 0;
        return Within(start) || Within(end) || item.Continuous && start != null && end != null
            && Compare(start, first) < 0 && Compare(end, last) > 0;
    }

    /// <summary>Month precision belongs to the touched month collection even on a single-day request.</summary>
    private static int Compare(string value, string date) =>
        string.CompareOrdinal(value, 0, date, 0, Math.Min(value.Length, 10));

    /// <summary>Use Unicode scalar categories so supplementary combining marks also disappear.</summary>
    internal static string Fold(string value, CancellationToken token)
    {
        var result = new StringBuilder(value.Length);
        foreach (var rune in value.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if ((result.Length & 4095) == 0) token.ThrowIfCancellationRequested();
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark) continue;
            var lower = Rune.ToLowerInvariant(rune);
            if (lower.IsBmp) result.Append(lower.Value == 'ς' ? 'σ' : (char)lower.Value);
            else result.Append(lower.ToString());
        }
        return result.ToString();
    }
}
