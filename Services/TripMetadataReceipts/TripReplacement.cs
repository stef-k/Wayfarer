using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Owner comparison data only. Callers must establish access independently.</summary>
internal static class TripReplacement
{
    /// <summary>Only a single exact version opts a private read into the extended shape.</summary>
    internal static bool Requested(HttpRequest request) =>
        request.Headers["X-Wayfarer-Trip-Replacement"] is { Count: 1 } values && values[0] == "1";

    /// <summary>Scopes the replacement to one restore authority, Trip and lifetime, including migrated roots.</summary>
    internal static string? Format(Guid authority, Guid id, Guid lifetime, Guid replacement)
    {
        if (authority == Guid.Empty || id == Guid.Empty || lifetime == Guid.Empty || replacement == Guid.Empty)
            return null;
        var scope = Hash(Utf8("trip-replacement-1"), Utf8(authority.ToString("D")),
            Utf8(id.ToString("D")), Utf8(lifetime.ToString("D")));
        return $"r1.{scope["sha256:".Length..]}.{replacement:D}";
    }

    /// <summary>Only these routes accept the extension. Selection still determines enforcement.</summary>
    internal static bool Supports(string kind) => kind is OperationKind or PlanningKind or "region-fields"
        or "place-fields" or "area-fields" or "segment-fields" or "place-save" or "segment-save"
        or "compose-apply" or "copy";

    /// <summary>Reads the optional member after the caller has checked uniqueness. Missing is historical syntax.</summary>
    internal static string? Parse(JsonElement root)
    {
        if (!root.TryGetProperty("replacementBase", out var value)) return null;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: 104 } text
            || !text.StartsWith("r1.", StringComparison.Ordinal) || text[67] != '.'
            || text.AsSpan(3, 64).ContainsAnyExcept("0123456789abcdef")
            || !Guid.TryParseExact(text.AsSpan(68), "D", out var id) || id == Guid.Empty || id.ToString("D") != text[68..])
            throw TripStructureBodies.Invalid();
        return text;
    }

    /// <summary>Uses the saved root already loaded by this owner read.</summary>
    internal static Task<string?> ReadAsync(ApplicationDbContext db, Trip trip, bool requested, CancellationToken token) =>
        ReadAsync(db, trip.Id, trip.TripInstanceId, trip.ReplacementId, requested, token);

    /// <summary>
    /// Last query in the authorized snapshot. Callers dispose without committing or issuing further SQL,
    /// so even a failed admission statement can leave the ordinary buffered projection available.
    /// </summary>
    internal static async Task<string?> ReadAsync(ApplicationDbContext db, Guid id, Guid lifetime, Guid replacement,
        bool requested, CancellationToken token)
    {
        if (!requested || !db.Database.IsRelational()) return null;
        try
        {
            var sample = await new TripMetadataReceiptStore(db).AdmissionAsync(token);
            return Format(sample.Authority, id, lifetime, replacement);
        }
        catch (TripMetadataMutationRejected error) when (error.Code == "trip-attempt-unavailable")
        {
            return null;
        }
        catch (Exception error) when (error is DbException or TimeoutException
            or InvalidOperationException { InnerException: DbException })
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
