using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Models.Planning;

/// <summary>Only public object identity, never an occurrence key or a Planning aggregate.</summary>
internal sealed record GuideObject(string Type, Guid Id, string Name, string? IconName = null,
    string? MarkerColor = null, string? Cover = null)
{
    internal string Key => $"{Type}/{Id}";
}

/// <summary>Private civil anchors. Each endpoint has independent clock consent.</summary>
internal sealed record GuideTiming(string Meaning, string? Context, DateOnly? Start, DateOnly? End,
    string? Clock, string? Until, bool Independent = false, string? StartMonth = null, string? EndMonth = null)
{
    /// <summary>Do not turn allocation, month or estimated duration into authored endpoints.</summary>
    internal static GuideTiming From(ScheduleOccurrence occurrence)
    {
        var entry = occurrence.Entry;
        var when = entry.When;
        var first = when.Value ?? when.Start?.Value;
        var last = when.End?.Value;
        var start = Day(first);
        var end = Day(last);
        var context = when.Form switch
        {
            "period" when start == null && end == null => "incomplete",
            "period" when start == null => "end",
            "period" when end == null => "start",
            "period" => null,
            "at" => start == null ? "month" : null,
            _ => when.Form
        };
        // Preserve both civil anchors even when Planning cannot establish a continuous lane.
        var independent = start != null && end != null && !occurrence.Continuous;
        return new(entry.Kind ?? "unclassified", occurrence.Ambiguous ? "ambiguous" :
            occurrence.Diagnostic != null ? "incomplete" : context, start, end, Time(first), Time(last),
            independent, Month(first), Month(last));
    }

    /// <summary>Group a journey once, under its earliest approved local day.</summary>
    internal DateOnly? Earliest => End < Start ? End : Start ?? End;

    private static string? Month(PlanningValue? value) => value?.Precision == "month" ? value.Local : null;
    private static DateOnly? Day(PlanningValue? value) => value is { Precision: "date" or "dateTime" }
        ? DateOnly.ParseExact(value.Local[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    private static string? Time(PlanningValue? value) => value?.Precision == "dateTime" ? value.Local[11..] : null;
}

/// <summary>Approved binding survives private Clear. Public presentation is resolved on each request.</summary>
internal sealed record GuideItem(string Target, Guid Entry, GuideTiming Timing)
{
    internal string Key => $"{Target}/{Entry}";
}

/// <summary>Only the private comparison and its digest need the authored order and full timing.</summary>
internal sealed record GuideRow(string Key, GuideObject Target, string? Label, GuideTiming? Current, GuideTiming? Approved,
    int? Position, PlanningTiming? When, int? AllocationMinutes);
internal sealed record GuideChoice(string Key, bool Update, bool Clock, bool Until);
internal sealed record GuideDecision(string Snapshot, string Mode, GuideChoice[] Choices, string? Preview = null);
internal sealed record GuidePublication(string Mode, GuideItem[] Items);

/// <summary>Complete review and immutable reader projection share the same selection logic.</summary>
internal sealed class GuideSchedule(Guid revision, GuidePublication? saved)
{
    private readonly Dictionary<string, GuideObject> targets = [];
    private readonly Dictionary<string, (GuideItem Item, PlanningEntry Entry, int Position)> current = [];
    private readonly Dictionary<string, GuideItem> approved = saved?.Items.ToDictionary(i => i.Key) ?? [];
    internal int Unavailable { get; set; }
    internal string Revision => revision.ToString("D");
    internal string Mode => saved?.Mode ?? "hidden";

    /// <summary>Reader requests supply no private occurrences.</summary>
    internal void Add(GuideObject target, IEnumerable<ScheduleOccurrence> entries)
    {
        targets.Add(target.Key, target);
        var position = 0;
        foreach (var entry in entries)
        {
            var item = new GuideItem(target.Key, entry.Entry.Id, GuideTiming.From(entry));
            current.Add(item.Key, (item, entry.Entry, ++position));
        }
    }

    internal GuideRow[] Rows => current.Keys.Union(approved.Keys).Select(key =>
    {
        var (item, entry, position) = current.GetValueOrDefault(key);
        var prior = approved.GetValueOrDefault(key);
        var target = item?.Target ?? prior?.Target;
        return target != null && targets.TryGetValue(target, out var identity)
            ? new GuideRow(key, identity, entry?.Label, item?.Timing, prior?.Timing,
                entry == null ? null : position, entry?.When, entry?.AllocationMinutes) : null;
    }).OfType<GuideRow>().OrderBy(row => row.Target.Key, StringComparer.Ordinal)
        .ThenBy(row => row.Position ?? int.MaxValue).ThenBy(row => row.Key, StringComparer.Ordinal).ToArray();

    /// <summary>Bind the visible comparison, including lifetime changes and current public identities.</summary>
    internal string Snapshot => Digest(new { revision, Mode, Rows });
    internal static string Digest(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web)));

    /// <summary>Omitted rows are excluded. Retention can only reduce an existing disclosure.</summary>
    internal GuidePublication Select(GuideDecision decision)
    {
        if (decision.Snapshot != Snapshot)
            throw new TripMetadataMutationRejected(409, "mutation-base-stale", "Review the current guide.");
        if (decision.Mode is not ("days" or "times") || decision.Choices == null)
            throw TripStructureBodies.Invalid();
        var seen = new HashSet<string>();
        var result = new List<GuideItem>();
        foreach (var choice in decision.Choices)
        {
            if (choice?.Key == null || !seen.Add(choice.Key)) throw TripStructureBodies.Invalid();
            var item = choice.Update ? current.GetValueOrDefault(choice.Key).Item : approved.GetValueOrDefault(choice.Key);
            if (item == null || !targets.ContainsKey(item.Target)) throw TripStructureBodies.Invalid();
            var timing = item.Timing;
            if (choice.Clock && (decision.Mode != "times" || timing.Clock == null) ||
                choice.Until && (decision.Mode != "times" || timing.Until == null)) throw TripStructureBodies.Invalid();
            result.Add(item with { Timing = timing with
            {
                Clock = choice.Clock ? timing.Clock : null,
                Until = choice.Until ? timing.Until : null
            }});
        }
        return new(decision.Mode, result.ToArray());
    }

    /// <summary>Only approved civil anchors define the sparse sequence. Never sort on withheld clocks.</summary>
    internal object[] Reader(GuidePublication? proposed = null)
    {
        var items = (proposed ?? saved)?.Items.Where(i => targets.ContainsKey(i.Target)).ToArray() ?? [];
        var origin = items.Min(i => i.Timing.Earliest);
        int? Day(DateOnly? date) => date?.DayNumber - origin?.DayNumber + 1;
        return items.Select(i => new
        {
            target = targets[i.Target], day = Day(i.Timing.Earliest),
            through = i.Timing.Independent ? null : Day(i.Timing.End),
            startDay = i.Timing.Independent ? Day(i.Timing.Start) : null,
            endDay = i.Timing.Independent ? Day(i.Timing.End) : null,
            i.Timing.Meaning, i.Timing.Context, i.Timing.Clock, i.Timing.Until
        }).OrderBy(i => i.day ?? int.MaxValue).ThenBy(i =>
            // Independent journeys may start or finish on a different civil day.
            i.startDay != i.endDay ? (i.day == i.startDay ? i.Clock : i.Until) ?? "~"
                : i.Clock ?? i.Until ?? "~", StringComparer.Ordinal)
          .ThenBy(i => i.target.Name, StringComparer.Ordinal).ToArray<object>();
    }
}
