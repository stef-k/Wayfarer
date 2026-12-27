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

    /// <summary>Negotiates only the exact numeric literal on a supported issuance route.</summary>
    internal static bool CheckRequested(JsonElement root, string kind)
    {
        if (!root.TryGetProperty("replacementCheck", out var check)) return false;
        if (!Supports(kind) || check.GetRawText() != "1") throw TripStructureBodies.Invalid();
        return true;
    }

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

    /// <summary>Checks an authorized owner snapshot. Only the final locked check can authorize a write.</summary>
    internal static async Task RequireAsync(ApplicationDbContext db, Trip trip, string? original, bool receipt,
        CancellationToken token)
    {
        if (original == null && !receipt)
            throw new TripMetadataMutationRejected(409, "trip-write-upgrade-required", "Update the editor to check this Trip.");
        if (original != null)
        {
            var sample = await new TripMetadataReceiptStore(db).AdmissionAsync(token);
            if (original == Format(sample.Authority, trip.Id, trip.TripInstanceId, trip.ReplacementId)) return;
        }
        throw new TripMetadataMutationRejected(409, "mutation-base-stale", "Keep your draft and review the current Trip before saving.");
    }

    /// <summary>
    /// A waiting Read Committed row lock can lose the old tuple to a physical replacement.
    /// Check fresh membership under the root lock for refusal only. Never apply using this read.
    /// </summary>
    internal static async Task RefuseReturnedAsync(ApplicationDbContext db, Guid tripId, string owner,
        TripReceiptTarget target, string? original, bool receipt, Func<CancellationToken, Task<bool>>? credential,
        CancellationToken token)
    {
        var trip = await db.Trips.FromSqlInterpolated($"""
            SELECT * FROM public."Trips" WHERE "Id" = {tripId} AND "UserId" = {owner} FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(token);
        if (trip == null) return;
        var id = target.Id;
        var present = target.Type switch
        {
            "place" => await db.Places.AnyAsync(p => p.Id == id && p.UserId == owner
                && p.Region.UserId == owner && p.Region.TripId == tripId, token),
            "area" => await db.Areas.AnyAsync(a => a.Id == id && a.Region.UserId == owner && a.Region.TripId == tripId, token),
            "region" => await db.Regions.AnyAsync(r => r.Id == id && r.UserId == owner && r.TripId == tripId, token),
            "segment" => await db.Segments.AnyAsync(s => s.Id == id && s.UserId == owner && s.TripId == tripId, token),
            _ => false
        };
        if (!present) return;
        await TripMetadataOperations.RequireActiveAsync(db, owner, credential == null ? null : (_, ct) => credential(ct), token);
        await RequireAsync(db, trip, original, receipt, token);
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
