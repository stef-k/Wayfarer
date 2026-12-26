using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Util;

namespace Wayfarer.Services;

/// <summary>Read saved facts and their trigger-maintained photo context without loading any live graph or media.</summary>
internal sealed class OwnerVisitReader(ApplicationDbContext db)
{
    internal const string Contract = "owner-visits-1";
    private const int PreviewLimit = 1024;
    private const int FieldLimit = 256 * 1024;
    private const int ResponseLimit = 4 * 1024 * 1024;
    private const int IndicatorLimit = 25_000;
    private sealed record ProgressRow(int Total, int Visited, Guid? PlaceId, Guid? PlaceInstanceId, long? VisitCount);

    /// <summary>One snapshot distinguishes missing roots from empty Trips. Only surviving owner links earn
    /// credit. The outer join returns one totals row without indicators for empty and oversized Trips.</summary>
    internal async Task<byte[]?> ProgressAsync(string subjectId, VisitProgress input, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<ProgressRow>($"""
            WITH owned AS (
                SELECT "Id" FROM public."Trips"
                WHERE "Id" = {input.TripId} AND "TripInstanceId" = {input.TripInstanceId} AND "UserId" = {subjectId}
            ), counts AS (
                SELECT p."Id" AS "PlaceId", p."PhotoInstanceId" AS "PlaceInstanceId", count(v."PlaceId") AS "VisitCount"
                FROM owned t
                JOIN public."Regions" r ON r."TripId" = t."Id"
                JOIN public."Places" p ON p."RegionId" = r."Id"
                LEFT JOIN public."PlaceVisitEvents" v ON v."PlaceId" = p."Id" AND v."UserId" = {subjectId}
                GROUP BY p."Id", p."PhotoInstanceId"
            ), totals AS (
                SELECT count(*)::int AS "Total", count(*) FILTER (WHERE "VisitCount" > 0)::int AS "Visited"
                FROM counts
                HAVING EXISTS (SELECT FROM owned)
            )
            SELECT t.*, c.* FROM totals t
            LEFT JOIN counts c ON t."Total" <= {IndicatorLimit}
            ORDER BY c."PlaceId"
            """).ToListAsync(ct);
        if (rows.Count == 0) return null;

        var (total, visited, _, _, _) = rows[0];
        var complete = total <= IndicatorLimit;
        return await EncodeAsync(new
        {
            contract = Contract, subjectId, input.TripId, input.TripInstanceId,
            totalPlaces = total, visitedPlaces = visited,
            // Match EditorTripStateMapper.BuildVisitProgress, including the division order.
            percentVisited = total > 0 ? Math.Round((double)visited / total * 100, 1) : 0,
            placesComplete = complete,
            places = complete ? rows.Where(r => r.PlaceId.HasValue)
                .Select(r => new { r.PlaceId, r.PlaceInstanceId, r.VisitCount }) : null
        }, ct);
    }


    private sealed record Journal(Guid Id, Guid JournalLifetime, Guid JournalVersion, Guid? JournalTripInstance);

    private sealed record Stay(Guid Id, Guid Lifetime, Guid Version, Guid Trip, Guid? Instance, Guid? Place,
        DateTime Arrival, DateTime Seen, DateTime? End, Point? Pin, string? TripName, string? RegionName,
        string? PlaceName, string? Icon, string? Color, string? Notes, string? Source);

    /// <summary>Join the unmapped generations in the same statement. PostgreSQL substring counts scalars.
    /// One extra scalar detects excess even for ASCII. No Notes or source are selected for pages.</summary>
    private IQueryable<Stay> Project(IQueryable<PlaceVisitEvent> visits, string owner, bool detail,
        Guid? tripInstance = null, Guid? lifetime = null)
    {
        var journal = db.Database.SqlQuery<Journal>($"""
            SELECT "Id", "JournalLifetime", "JournalVersion", "JournalTripInstance"
            FROM public."PlaceVisitEvents" WHERE "UserId" = {owner}
            """);
        if (tripInstance.HasValue) journal = journal.Where(j => j.JournalTripInstance == tripInstance.Value);
        if (lifetime.HasValue) journal = journal.Where(j => j.JournalLifetime == lifetime.Value);
        var length = (detail ? FieldLimit : PreviewLimit) + 1;
        return visits.NewestFirst().Join(journal, v => v.Id, j => j.Id, (v, j) =>
            new Stay(v.Id, j.JournalLifetime, j.JournalVersion, v.TripIdSnapshot, j.JournalTripInstance, v.PlaceId,
                v.ArrivedAtUtc, v.LastSeenAtUtc, v.EndedAtUtc, v.PlaceLocationSnapshot,
                v.TripNameSnapshot.Substring(0, length), v.RegionNameSnapshot.Substring(0, length),
                v.PlaceNameSnapshot.Substring(0, length),
                v.IconNameSnapshot == null ? null : v.IconNameSnapshot.Substring(0, length),
                v.MarkerColorSnapshot == null ? null : v.MarkerColorSnapshot.Substring(0, length),
                detail && v.NotesHtml != null ? v.NotesHtml.Substring(0, length) : null,
                detail && v.Source != null ? v.Source.Substring(0, length) : null));
    }

    /// <summary>Only the lookahead row is discarded. Maximum date needs no exclusive upper boundary.</summary>
    internal async Task<byte[]?> HistoryAsync(string subjectId, VisitHistory input, CancellationToken ct)
    {
        var from = input.FromDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        DateTime? until = input.ToDate is { } end && end != DateOnly.MaxValue
            ? end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : null;
        var visits = SavedVisitSearch.Search(db, subjectId, from, until, input.TripId, input.Status,
            input.PlaceName, input.RegionName);
        var rows = await Project(visits, subjectId, false, input.TripInstanceId)
            .Skip((input.Page - 1) * input.PageSize).Take(input.PageSize + 1).ToListAsync(ct);
        var items = rows.Take(input.PageSize).Select(Preview);
        return await EncodeAsync(new { contract = Contract, subjectId, input.Page, input.PageSize,
            items, hasMore = rows.Count > input.PageSize }, ct);
    }

    /// <summary>Keep nullable coordinates paired. A saved pin never follows a moved Place.</summary>
    private static Dictionary<string, object?> Facts(Stay row)
    {
        var pin = row.Pin is { IsEmpty: false, Y: >= -90 and <= 90, X: >= -180 and <= 180 } ? row.Pin : null;
        return new()
        {
            ["visitId"] = row.Id, ["photoInstanceId"] = row.Lifetime, ["photoVersion"] = row.Version,
            ["tripIdSnapshot"] = row.Trip, ["tripInstanceId"] = row.Instance, ["placeId"] = row.Place,
            ["arrivedAtUtc"] = row.Arrival, ["lastSeenAtUtc"] = row.Seen, ["endedAtUtc"] = row.End,
            ["latitude"] = pin?.Y, ["longitude"] = pin?.X
        };
    }

    /// <summary>Use the same wire names for values and omission markers.</summary>
    private static Dictionary<string, string?> Labels(Stay row) => new()
    {
        ["tripNameSnapshot"] = row.TripName, ["regionNameSnapshot"] = row.RegionName,
        ["placeNameSnapshot"] = row.PlaceName, ["iconNameSnapshot"] = row.Icon, ["markerColorSnapshot"] = row.Color
    };

    /// <summary>Remove only the lookahead scalar, including both UTF-16 units for a supplementary character.</summary>
    private static Dictionary<string, object?> Preview(Stay row)
    {
        var item = Facts(row);
        var shortened = new List<string>();
        foreach (var (name, value) in Labels(row))
        {
            if (value != null && value.EnumerateRunes().Count() > PreviewLimit)
            {
                shortened.Add(name);
                item[name] = value[..^(char.IsLowSurrogate(value[^1]) ? 2 : 1)];
            }
            else item[name] = value;
        }
        item["shortenedFields"] = shortened;
        return item;
    }

    /// <summary>Resolve the exact saved lifetime. A missing row never triggers a broader second lookup.</summary>
    internal async Task<byte[]?> OpenAsync(string subjectId, VisitSelection input, CancellationToken ct)
    {
        var visits = db.PlaceVisitEvents.Where(v => v.UserId == subjectId && v.Id == input.VisitId);
        var row = await Project(visits, subjectId, true, lifetime: input.PhotoInstanceId).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        ct.ThrowIfCancellationRequested();
        var result = Facts(row);
        result["contract"] = Contract;
        result["subjectId"] = subjectId;
        var unavailable = new List<string>();
        result["unavailableFields"] = unavailable;
        var fields = Labels(row);
        fields["notesHtml"] = row.Notes;
        fields["source"] = row.Source;
        foreach (var (name, raw) in fields)
        {
            var value = raw;
            if (name == "notesHtml" && !Oversized(raw)) value = RichNotes.Normalize(raw);
            if (Oversized(value))
            {
                value = null;
                unavailable.Add(name);
            }
            result[name] = value;
        }
        return await FitAsync(result, fields.Keys, unavailable, ct);
    }

    /// <summary>Check original and normalized rich content without truncating markup.</summary>
    private static bool Oversized(string? value) => value != null && Encoding.UTF8.GetByteCount(value) > FieldLimit;

    /// <summary>Measure escaped values only on overflow. Recheck the envelope including new markers.</summary>
    private static async Task<byte[]> FitAsync(Dictionary<string, object?> result, IEnumerable<string> names,
        List<string> unavailable, CancellationToken ct)
    {
        var bytes = await EncodeAsync(result, ct, allowOverflow: true);
        if (bytes.Length <= ResponseLimit) return bytes;
        var largest = names.Where(name => result[name] != null)
            .OrderByDescending(name => JsonSerializer.SerializeToUtf8Bytes(result[name]).Length)
            .ThenBy(name => name, StringComparer.Ordinal);
        foreach (var name in largest)
        {
            result[name] = null;
            unavailable.Add(name);
            bytes = await EncodeAsync(result, ct, allowOverflow: true);
            if (bytes.Length <= ResponseLimit) return bytes;
        }
        throw new InvalidOperationException("Visit identity exceeds the response limit.");
    }

    /// <summary>Buffer before final authorization. No partial JSON can reach a caller.</summary>
    private static async Task<byte[]> EncodeAsync(object value, CancellationToken ct, bool allowOverflow = false)
    {
        using var buffer = new MemoryStream();
        await JsonSerializer.SerializeAsync(buffer, value, JsonSerializerOptions.Web, ct);
        if (!allowOverflow && buffer.Length > ResponseLimit) throw new InvalidOperationException("Visit response exceeds the response limit.");
        return buffer.ToArray();
    }
}
