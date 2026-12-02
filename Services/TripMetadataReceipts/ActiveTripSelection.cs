using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Strict selection grammar and domain write shared by the two authenticated adapters.</summary>
internal sealed record ActiveTripChange(string ExpectedRevision, Guid? TripId, Guid? InstanceId)
{
    internal const string Contract = "active-trip-1";
    internal const string Kind = "active-trip-selection";

    /// <summary>Only the two documented members at each level can contribute to a permit.</summary>
    internal static ActiveTripChange Parse(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (!Pair(root, "expectedRevision", "trip") || root.GetProperty("expectedRevision").GetString() is not { Length: > 0 } revision)
                throw Invalid();
            var trip = root.GetProperty("trip");
            if (trip.ValueKind == JsonValueKind.Null) return new(revision, null, null);
            if (!Pair(trip, "id", "tripInstanceId") || !trip.GetProperty("id").TryGetGuid(out var id)
                || !trip.GetProperty("tripInstanceId").TryGetGuid(out var instance)) throw Invalid();
            return new(revision, id, instance);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw Invalid(); }
    }

    /// <summary>Requires both named members exactly once.</summary>
    private static bool Pair(JsonElement value, string first, string second) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == 2
        && value.TryGetProperty(first, out _) && value.TryGetProperty(second, out _);

    internal static TripMetadataMutationRejected Invalid() => new(400, "active-trip-request-invalid", "Invalid Active Trip request.");

    /// <summary>Exact length-framed bytes shared with bearer clients.</summary>
    internal static string Digest(string subject, string adapter, byte[] body) =>
        TripMetadataIdentity.Hash(TripMetadataIdentity.Utf8(Contract), TripMetadataIdentity.Utf8(Kind),
            TripMetadataIdentity.Utf8(adapter), TripMetadataIdentity.Utf8(subject), body);
}

/// <summary>Private account state and the lifetime-qualified owner picker representation.</summary>
internal sealed record ActiveTripSnapshot(string Revision, ActiveTripRow? Trip);
/// <summary>Both identifiers refer to the displayed owned Trip lifetime.</summary>
internal sealed record ActiveTripRow(Guid Id, Guid TripInstanceId, string Name);

/// <summary>Serializes account transitions with location effects and atomic root loss.</summary>
internal sealed class ActiveTripSelection(ApplicationDbContext db, string subject)
{
    /// <summary>Initializes a stable private revision even when the account has never selected a Trip.</summary>
    internal async Task<ActiveTripSnapshot> ReadAsync(CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.active_trip_selections(subject_id) VALUES ({subject}) ON CONFLICT DO NOTHING
            """, token);
        var row = await db.Database.SqlQuery<SelectionRecord>($"""
            SELECT revision AS "Revision", t."Id", t."TripInstanceId", t."Name"
            FROM public.active_trip_selections s LEFT JOIN public."Trips" t
                ON (t."UserId", t."Id", t."TripInstanceId") = (s.subject_id, s.trip_id, s.instance_id)
            WHERE subject_id = {subject}
            """).SingleAsync(token);
        return new(row.Revision.ToString("D"), row.Id is { } id && row.TripInstanceId is { } instance && row.Name is { } name
            ? new(id, instance, name) : null);
    }

    /// <summary>Checks the reviewed revision first, then locks the chosen root through the receipt commit.</summary>
    internal async Task<TripLifecycleResult> ApplyAsync(ActiveTripChange change, Func<CancellationToken, Task> credential, CancellationToken token)
    {
        await LocationDeletionFence.AcquireAsync(db, subject, token);
        // Root loss takes this row lock in its own transaction.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM public.active_trip_selections WHERE subject_id = {subject} FOR UPDATE
            """, token);
        var current = await ReadAsync(token);
        if (current.Revision != change.ExpectedRevision)
            throw new TripMetadataMutationRejected(409, "active-trip-selection-stale", "Refresh the current selection.");
        if (change.TripId is { } id && !await db.Trips.FromSqlInterpolated($"""
            SELECT * FROM public."Trips" WHERE "UserId" = {subject} AND "Id" = {id}
                AND "TripInstanceId" = {change.InstanceId} FOR SHARE
            """).AnyAsync(token))
            throw new TripMetadataMutationRejected(404, "active-trip-unavailable", "This Trip is unavailable.");
        if (current.Trip?.Id == change.TripId && current.Trip?.TripInstanceId == change.InstanceId)
        {
            // A rename can commit while the root lock is pending. Read the projection again under that lock.
            return new(false, change.TripId == null ? current : await ReadAsync(token));
        }

        // First activation also discards legacy hits and closes open automatic visits at their recorded last sighting.
        await db.PlaceVisitCandidates.Where(row => row.UserId == subject).ExecuteDeleteAsync(token);
        await db.PlaceVisitEvents.Where(row => row.UserId == subject && row.EndedAtUtc == null
            && (row.Source == null || row.Source == "realtime")).ExecuteUpdateAsync(
            update => update.SetProperty(row => row.EndedAtUtc, row => row.LastSeenAtUtc), token);
        await credential(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public.active_trip_selections SET revision = gen_random_uuid(), started_at = clock_timestamp(),
                trip_id = {change.TripId}, instance_id = {change.InstanceId} WHERE subject_id = {subject}
            """, token);
        return new(true, await ReadAsync(token));
    }

    private sealed record SelectionRecord(Guid Revision, Guid? Id, Guid? TripInstanceId, string? Name);
}
