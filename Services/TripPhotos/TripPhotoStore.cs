using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Separate owner authority; connection identity survives same-account credential renewal only.</summary>
internal sealed record PhotoProfile(Guid Revision, Guid ConnectionId, string? Endpoint, Guid AccountId, string? ProtectedKey,
    string RulesJson)
{
    internal static readonly PhotoProfile Empty = new(Guid.Empty, Guid.Empty, null, Guid.Empty, null, "{}");

    /// <summary>All active profiles carry the whole validated publication policy.</summary>
    internal PhotoFolderRules Rules => Revision == Guid.Empty ? PhotoFolderRules.Empty : TripPhotoStore.FromJson<PhotoFolderRules>(RulesJson);
}

/// <summary>Trip root authority independent of mutable presentation fields.</summary>
internal sealed record PhotoTrip(Guid InstanceId, string Owner, bool IsPublic);

/// <summary>Gallery rows are private opaque attachments and are deliberately absent from Trip interchange.</summary>
internal sealed record PhotoAttachment(Guid Id, Guid ConnectionId, Guid AssetId, string Digest, bool Shared);

/// <summary>Order is the array order. A null database row presents the initial empty revision.</summary>
internal sealed record PhotoGallery(Guid Revision, PhotoAttachment[] Photos)
{
    internal static readonly PhotoGallery Empty = new(Guid.Empty, []);
}

/// <summary>Stores exact attempt correlation alongside a terminal result, not a live gallery projection.</summary>
internal sealed record PhotoReceiptRow(string Correlation, string Outcome);

/// <summary>PostgreSQL root, profile and gallery fencing shared by protected writes and final read admission.</summary>
internal sealed partial class TripPhotoStore(ApplicationDbContext db)
{
    /// <summary>Web JSON is stable across protected tokens, database values and the owner API.</summary>
    internal static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    /// <summary>Database corruption is not an empty or permissive policy.</summary>
    internal static T FromJson<T>(string value) => JsonSerializer.Deserialize<T>(value, JsonSerializerOptions.Web)
        ?? throw new JsonException("Missing Trip photo state.");

    /// <summary>One database clock governs permission execution and receipt retention.</summary>
    internal Task<DateTimeOffset> ClockAsync(CancellationToken ct) =>
        db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    /// <summary>Authority locks must always be held in a transaction.</summary>
    internal Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> BeginAsync(CancellationToken ct) =>
        db.Database.BeginTransactionAsync(ct);

    /// <summary>Read parent, use and profile in a single local snapshot before any network work.</summary>
    internal Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> SnapshotAsync(CancellationToken ct) =>
        db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);

    /// <summary>Linearizes account profile and gallery commits, including dispatch across application processes.</summary>
    internal async Task<bool> FenceAsync(string owner, CancellationToken ct)
    {
        await LockOwnerUsesAsync(owner, ct);
        var active = await db.Database.SqlQuery<bool>($"""
            SELECT "IsActive" AS "Value" FROM public."AspNetUsers" WHERE "Id" = {owner} FOR SHARE
            """).ToListAsync(ct);
        return active.SingleOrDefault();
    }

    /// <summary>Serializes photo uses without taking the account row before lifecycle entity locks.</summary>
    internal Task LockOwnerUsesAsync(string owner, CancellationToken ct)
    {
        var key = "Wayfarer.TripPhotos:" + owner;
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    /// <summary>Obtains a root for initial or final validation. Locking pins public state and lifetime through commit.</summary>
    internal async Task<PhotoTrip?> TripAsync(Guid id, bool locked, CancellationToken ct)
    {
        var query = locked ? db.Database.SqlQuery<PhotoTrip>($"""
            SELECT "TripInstanceId" AS "InstanceId", "UserId" AS "Owner", "IsPublic"
            FROM public."Trips" WHERE "Id" = {id} FOR SHARE
            """) : db.Database.SqlQuery<PhotoTrip>($"""
            SELECT "TripInstanceId" AS "InstanceId", "UserId" AS "Owner", "IsPublic"
            FROM public."Trips" WHERE "Id" = {id}
            """);
        return (await query.ToListAsync(ct)).SingleOrDefault();
    }

    /// <summary>Missing profile has a distinct revision from any previously connected/disconnected profile.</summary>
    internal async Task<PhotoProfile> ProfileAsync(string owner, CancellationToken ct) =>
        await db.Database.SqlQuery<PhotoProfile>($"""
            SELECT revision AS "Revision", connection_id AS "ConnectionId", endpoint AS "Endpoint",
                account_id AS "AccountId", protected_key AS "ProtectedKey", rules::text AS "RulesJson"
            FROM public.trip_photo_profiles WHERE subject_id = {owner}
            """).SingleOrDefaultAsync(ct) ?? PhotoProfile.Empty;

    /// <summary>Installs the verified replacement or disconnected revision under the owner fence.</summary>
    internal Task SaveProfileAsync(string owner, PhotoProfile profile, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.trip_photo_profiles VALUES ({owner}, {profile.Revision}, {profile.ConnectionId},
                {profile.Endpoint}, {profile.AccountId}, {profile.ProtectedKey}, {profile.RulesJson}::jsonb)
            ON CONFLICT (subject_id) DO UPDATE SET revision = EXCLUDED.revision, connection_id = EXCLUDED.connection_id,
                endpoint = EXCLUDED.endpoint, account_id = EXCLUDED.account_id,
                protected_key = EXCLUDED.protected_key, rules = EXCLUDED.rules
            """, ct);

    /// <summary>Reads only the current Trip lifetime and owner, including after reuse of a public UUID.</summary>
    internal async Task<PhotoGallery> GalleryAsync(Guid id, PhotoTrip trip, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<GalleryRow>($"""
            SELECT revision AS "Revision", photos::text AS "Photos"
            FROM public.trip_photo_galleries WHERE trip_id = {id} AND instance_id = {trip.InstanceId}
                AND subject_id = {trip.Owner}
            """).SingleOrDefaultAsync(ct);
        return row == null ? PhotoGallery.Empty : new(row.Revision, FromJson<PhotoAttachment[]>(row.Photos));
    }

    /// <summary>Replaces the ordered aggregate while holding the owner and Trip root fences.</summary>
    internal Task SaveGalleryAsync(Guid id, PhotoTrip trip, PhotoGallery gallery, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.trip_photo_galleries VALUES
                ({id}, {trip.InstanceId}, {trip.Owner}, {gallery.Revision}, {Json(gallery.Photos)}::jsonb)
            ON CONFLICT (trip_id) DO UPDATE SET instance_id = EXCLUDED.instance_id, subject_id = EXCLUDED.subject_id,
                revision = EXCLUDED.revision, photos = EXCLUDED.photos
            """, ct);

    /// <summary>Reads an exact operation even if the gallery has since changed or disappeared.</summary>
    internal Task<PhotoReceiptRow?> ReceiptAsync(string owner, Guid operation, CancellationToken ct) =>
        db.Database.SqlQuery<PhotoReceiptRow>($"""
            SELECT correlation AS "Correlation", outcome::text AS "Outcome"
            FROM public.trip_photo_receipts WHERE subject_id = {owner} AND operation_id = {operation}
                AND retain_until > clock_timestamp()
            """).SingleOrDefaultAsync(ct);

    /// <summary>Commits receipt and mutation together. Expired attempts cannot execute again.</summary>
    internal async Task RecordAsync(PhotoAttempt attempt, PhotoOutcome outcome, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.trip_photo_receipts WHERE subject_id = {attempt.Owner} AND retain_until <= clock_timestamp()
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.trip_photo_receipts VALUES ({attempt.Owner}, {attempt.Operation},
                {attempt.RetainUntil.UtcDateTime}, {attempt.Digest}, {Json(outcome)}::jsonb)
            """, ct);
    }

    /// <summary>Unmapped SQL row for the JSONB ordered aggregate.</summary>
    private sealed record GalleryRow(Guid Revision, string Photos);
}
