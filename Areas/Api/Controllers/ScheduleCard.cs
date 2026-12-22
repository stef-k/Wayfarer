using System.Security.Cryptography;
using System.Text;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Planning;
using Wayfarer.Models.ViewModels;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Full narrow source values shared by calendar filtering and authoritative open.</summary>
internal sealed record ScheduleCard(Guid TripId, Guid TripInstanceId, string TripName, string Type, Guid Id,
    string? Name, PlanningAggregate? Planning, int? DisplayOrder = null, bool Shadow = false,
    bool ViewerMissing = false, Guid? RegionId = null, string? RegionName = null, int? RegionOrder = null,
    string? IconName = null, string? MarkerColor = null, string? Mode = null, double? EstimatedDistanceKm = null,
    double? Minutes = null, string?[]? Anchors = null)
{
    /// <summary>Use authorized ordered names only, without formatting the graph's route geometry.</summary>
    internal static ScheduleCard Journey(string tripName, Guid instance, Segment segment) =>
        new(segment.TripId, instance, tripName, "segment", segment.Id, segment.Title, segment.Planning,
            segment.DisplayOrder, Mode: segment.Mode, EstimatedDistanceKm: segment.EstimatedDistanceKm,
            Minutes: segment.EstimatedDuration?.TotalMinutes, Anchors: ViewerSegmentJourneyResolver
                .Resolve(segment, segment.TripId, true, anchorsOnly: true).Anchors
                .Select(a => a.IsPlaceholder ? null : a.DisplayName).ToArray());

    /// <summary>Retain aggregate ordinals before applying either date or identity selection.</summary>
    internal IEnumerable<Indexed> Entries() =>
        ScheduleOccurrence.ReadAll(Planning, Type).Select((item, index) => new Indexed(index, item));

    /// <summary>Filter complete sources before previewing. Label-only hits never admit a sibling.</summary>
    internal Indexed[]? Matches(ScheduleRange range, string query, CancellationToken token)
    {
        var entries = Entries().Where(e => range.Includes(e.Item)).ToArray();
        if (entries.Length == 0 && (Planning != null || !range.IncludeLoose)) return null;
        bool Hit(string? value) => value != null && ScheduleRange.Fold(value, token).Contains(query, StringComparison.Ordinal);
        if (string.IsNullOrWhiteSpace(query) || Hit(TripName) || Hit(Name) || Hit(Mode)
            || Anchors != null && Hit(string.Join(" → ", Anchors.Where(a => a != null)))) return entries;
        var labels = entries.Where(e => Hit(e.Item.Entry.Label)).ToArray();
        return labels.Length == 0 ? null : labels;
    }

    /// <summary>Only shortened comparison fields get equality evidence. Style never affects navigation.</summary>
    internal Preview Project(Indexed[] entries)
    {
        var shortened = new List<string>();
        var matches = new Dictionary<string, string>();
        string? Limit(string key, string? text, bool compare = true)
        {
            const int limit = 200;
            if (text == null || text.Length <= limit) return text;
            shortened.Add(key);
            if (compare) matches.Add(key, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
            return text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
        }

        // Keep ordinary journeys intact. Bind an exceptionally long tail to its ordered names and nulls.
        if (Anchors is { Length: > 32 })
        {
            shortened.Add("anchors");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var anchor in Anchors)
            {
                hash.AppendData([anchor == null ? (byte)0 : (byte)1]);
                if (anchor != null) hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(anchor)));
            }
            matches.Add("anchors", Convert.ToHexString(hash.GetHashAndReset()));
        }

        object details = Type switch
        {
            "region" => new { DisplayOrder, Shadow, ViewerMissing },
            "place" => new { DisplayOrder, RegionId, regionName = Limit("regionName", RegionName), RegionOrder,
                iconName = Limit("iconName", IconName, false), markerColor = Limit("markerColor", MarkerColor, false) },
            "area" => new { DisplayOrder, RegionId, regionName = Limit("regionName", RegionName), RegionOrder, ViewerMissing },
            "segment" => new { DisplayOrder, mode = Limit("mode", Mode), EstimatedDistanceKm, Minutes,
                anchors = Anchors?.Take(32).Select((a, i) => Limit($"anchors[{i}]", a)).ToArray() },
            _ => new { }
        };
        return new(TripId, TripInstanceId, Limit("tripName", TripName), Type, Id, Limit("name", Name), details,
            entries, shortened.Count == 0 ? null : shortened, matches.Count == 0 ? null : matches);
    }

    /// <summary>Index is presentation evidence only.</summary>
    internal sealed record Indexed(int Index, ScheduleOccurrence Item);

    /// <summary>Bounded display fields with independent local photo presence.</summary>
    internal sealed record Preview(Guid TripId, Guid TripInstanceId, string? TripName, string Type, Guid Id,
        string? Name, object Details, Indexed[] Entries, List<string>? Shortened, Dictionary<string, string>? TextMatch)
    {
        /// <summary>Only populated eligible slots carry a hint.</summary>
        public PlanningPhotoHint? PhotoHint { get; set; }
    }
}
