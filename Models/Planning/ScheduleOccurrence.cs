using NodaTime;
using NodaTime.Text;

namespace Wayfarer.Models.Planning;

/// <summary>One saved entry with optional display-only coverage. No expanded calendar days.</summary>
public sealed record ScheduleOccurrence(PlanningEntry Entry, bool Continuous, PlanningValue? DerivedEnd,
    bool Ambiguous, PlanningDiagnostic? Diagnostic)
{
    /// <summary>Use the same admissible mappings as Check plan, allowing civil arithmetic only for display.</summary>
    public static ScheduleOccurrence Read(PlanningEntry entry, PlanningDiagnostic? diagnostic = null)
    {
        var timing = entry.When;
        var start = timing.Value ?? timing.Start?.Value;
        var end = timing.End?.Value;
        var ambiguous = Repeated(start) || Repeated(end);
        var unsupported = new ScheduleOccurrence(entry, false, null, ambiguous, diagnostic);
        if (diagnostic != null || ambiguous || start == null || end != null && start.Zone != end.Zone)
            return unsupported;

        var placements = PlanningIntervals.Resolve(entry, civil: true);
        if (placements.Values is not [var interval]) return unsupported;
        var derived = timing.Form == "at" && entry.AllocationMinutes.HasValue
            ? LocalEnd(start, interval.End) : null;
        var finish = derived ?? end;
        // A backwards wall clock across a fold has real endpoints but no forward civil lane.
        return unsupported with
        {
            DerivedEnd = derived,
            Continuous = finish != null && string.CompareOrdinal(start.Local, finish.Local) <= 0
        };
    }

    /// <summary>An unresolved repeated time is still one searchable anchor.</summary>
    private static bool Repeated(PlanningValue? value) =>
        value is { Zone: not null, SelectedOffsetSeconds: null } &&
        PlanningIntervals.Endpoint(new(Guid.Empty, new("at", value)), false).Values.Count > 1;

    /// <summary>Keep the authored start when an allocation runs beyond the supported calendar.</summary>
    private static PlanningValue? LocalEnd(PlanningValue start, long ticks)
    {
        if (start.Zone == null)
            return ticks <= DateTime.MaxValue.Ticks
                ? new("dateTime", new DateTime(ticks).ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture))
                : null;
        try
        {
            var end = Instant.FromUnixTimeTicks(ticks).InZone(DateTimeZoneProviders.Tzdb[start.Zone]);
            if (end.Year is < 1 or > 9999) return null;
            var local = LocalDateTimePattern.ExtendedIso.Format(end.LocalDateTime);
            return new("dateTime", end.Second == 0 ? local[..16] : local, start.Zone, end.Offset.Seconds);
        }
        catch (ArgumentOutOfRangeException) { return null; }
        catch (OverflowException) { return null; }
    }

    /// <summary>Shared projection for narrow combined reads and the full viewer.</summary>
    internal static ScheduleOccurrence[] ReadAll(PlanningAggregate? planning, string kind)
    {
        if (planning == null) return [];
        var diagnostics = PlanningValidation.Diagnostics(planning, kind).ToDictionary(d => d.EntryId);
        return planning.Entries.Select(e => ScheduleOccurrence.Read(e, diagnostics.GetValueOrDefault(e.Id))).ToArray();
    }
}
