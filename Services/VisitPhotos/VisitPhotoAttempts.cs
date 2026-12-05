using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Exact owner choices. Bulk tokens may only be used for first activation against the reviewed switch revision.</summary>
internal sealed record JournalSwitchEdit(Guid Trip, Guid Revision, bool Progress, bool Journal);
internal sealed record JournalEdit(Guid Operation, string[] Reviews, JournalSwitchEdit? Switches, bool ConfirmIndexed, bool Include);
internal sealed record JournalAttempt(string Owner, Guid Operation, string Correlation,
    DateTimeOffset Expires, DateTimeOffset RetainUntil, JournalAttemptTarget? Target = null);
/// <summary>Identifies which live read can follow a terminal receipt without retaining the save body.</summary>
internal sealed record JournalAttemptTarget(string Kind, Guid? Visit, JournalAsset? Asset, Guid? Trip, Guid? TripInstance = null);
internal sealed record JournalOutcome(Guid Operation, string State, string Reason, string? Kind, Guid? Visit, string? Asset,
    Guid? Trip, bool? Progress, bool? Journal, int? Approved, JournalVisit? Destination,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? TripInstance = null);

/// <summary>Exact-attempt dispatch, historical receipt and live read are distinct operations.</summary>
internal sealed class VisitPhotoAttempts(ApplicationDbContext db, TripPhotoStore photos, VisitPhotoStore store, VisitPhotoAuthority authority,
    VisitPhotoTokens tokens, PhotoAdmission admission, PhotoOutboundPolicy outbound, VisitPhotoCommit commit)
{
    /// <summary>Signs the exact bytes and caps execution at the earliest reviewed deadline.</summary>
    internal async Task<string?> PrepareAsync(string owner, byte[] raw, CancellationToken ct)
    {
        if (Read(owner, raw) is not { } parsed || parsed.Reviews.Any(review => review.Expires <= DateTimeOffset.UtcNow))
            return null;
        var now = await photos.ClockAsync(ct);
        var expires = parsed.Reviews.Select(review => review.Expires).Append(now.AddMinutes(15)).Min();
        if (expires <= now) return null;
        var target = parsed.Edit.Switches is { } switches
            ? await SwitchTargetAsync(owner, switches, ct)
            : PlacementTarget(owner, parsed.Reviews.Single());
        return tokens.Write("attempt", new JournalAttempt(owner, parsed.Edit.Operation, Digest(raw), expires, now.AddDays(7), target));
    }

    /// <summary>Records the reviewed lifetime, never the instance of a replacement with a different switch revision.</summary>
    private async Task<JournalAttemptTarget> SwitchTargetAsync(string owner, JournalSwitchEdit switches, CancellationToken ct)
    {
        var trip = await store.TripAsync(switches.Trip, false, ct);
        var instance = trip?.Owner == owner && trip.Revision == switches.Revision ? trip.Instance : (Guid?)null;
        return new("switches", null, null, switches.Trip, instance);
    }

    /// <summary>A duplicate dispatch can return its old receipt but cannot execute again.</summary>
    internal async Task<JournalOutcome?> ExecuteAsync(string owner, byte[] raw, string? proof, CancellationToken ct)
    {
        var attempt = Attempt(owner, proof);
        if (attempt == null || attempt.Correlation != Digest(raw) || Read(owner, raw) is not { } parsed ||
            attempt.Operation != parsed.Edit.Operation) return null;
        if (await ReceiptAsync(attempt, ct) is { } prior) return prior;
        var initial = await authority.ReadAsync(owner, ct);
        var providerAccepted = await VerifyAsync(initial, parsed.Reviews, ct);
        return await CommitAsync(attempt, parsed, providerAccepted, ct);
    }

    /// <summary>Settles the exact attempt under the writer fence, regardless of current settings or placement.</summary>
    internal async Task<JournalOutcome?> LookupAsync(string owner, string? proof, CancellationToken ct)
    {
        if (Attempt(owner, proof) is not { } attempt) return null;
        await using var tx = await photos.BeginAsync(ct);
        return (await InspectAsync(attempt, tx, ct)).Outcome;
    }

    /// <summary>Returns historical evidence first, or the database instant at which a writer may still proceed.</summary>
    private async Task<(JournalOutcome? Outcome, DateTimeOffset? ExecutableAt)> InspectAsync(
        JournalAttempt attempt, IDbContextTransaction tx, CancellationToken ct)
    {
        if (!await photos.FenceAsync(attempt.Owner, ct)) return default;
        if (await ReceiptAsync(attempt, ct) is { } prior) return (prior, null);
        var now = await photos.ClockAsync(ct);
        if (now >= attempt.RetainUntil) return (MissingOutcome(attempt, "unknown", "receipt-retired"), null);
        if (await OperationUsedAsync(attempt, ct)) return default;
        if (now < attempt.Expires) return (null, now);
        var expired = MissingOutcome(attempt, "refused", "attempt-expired");
        await RecordAsync(attempt, expired, ct);
        await tx.CommitAsync(ct);
        return (expired, null);
    }

    /// <summary>Does not infer previous settings, approvals or placement from the live owner state.</summary>
    private JournalOutcome MissingOutcome(JournalAttempt attempt, string state, string reason) =>
        new(attempt.Operation, state, reason, attempt.Target?.Kind, attempt.Target?.Visit,
            attempt.Target?.Asset is { } asset ? tokens.Write("asset", asset) : null, attempt.Target?.Trip,
            null, null, null, null, attempt.Target?.TripInstance);

    /// <summary>Keeps owner-scoped asset context without a current placement claim.</summary>
    private static JournalAttemptTarget PlacementTarget(string owner, JournalReview review) =>
        new(review.Kind, review.Target.Id, new JournalAsset(owner, review.Use.Connection, review.Use.Asset), null);

    /// <summary>Checks the same receipt and expiry decision before applying any reviewed change.</summary>
    private async Task<JournalOutcome?> CommitAsync(JournalAttempt attempt, Parsed parsed, bool providerAccepted,
        CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        var (outcome, executableAt) = await InspectAsync(attempt, tx, ct);
        if (executableAt is not { } now) return outcome;
        var current = await authority.ReadAsync(attempt.Owner, ct);
        using var lease = await outbound.EnterAsync(ct);
        var reason = parsed.Reviews.Any(item => item.Expires <= now) ? "attempt-expired"
            : !providerAccepted ? "photo-unavailable" : await commit.ApplyAsync(current, lease.Policy.Revision,
                parsed.Edit.Switches, parsed.Reviews, ct);
        var result = Outcome(attempt, parsed, reason);
        await RecordAsync(attempt, result, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private JournalOutcome Outcome(JournalAttempt attempt, Parsed parsed, string reason)
    {
        var saved = reason == "saved";
        var switches = parsed.Edit.Switches;
        var reviewed = switches == null ? parsed.Reviews.Single() : null;
        return new(attempt.Operation, saved ? "applied" : "refused", reason, reviewed?.Kind ?? "switches", reviewed?.Target.Id,
            reviewed == null ? null : tokens.Write("asset", new JournalAsset(attempt.Owner, reviewed.Use.Connection, reviewed.Use.Asset)),
            switches?.Trip, saved ? switches?.Progress : null, saved ? switches?.Journal : null,
            saved && switches != null ? parsed.Reviews.Length : null, reviewed?.Target);
    }

    /// <summary>Slow checks run before locks. Per-item and combined deadlines bound an activation attempt.</summary>
    private async Task<bool> VerifyAsync(TimelinePhotoAuthority initial, JournalReview[] reviews, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            foreach (var review in reviews.Where(item => item.VerifyPhoto))
            {
                if (review.Media?.Media is not { Digest: not null } handle || !initial.Admits(handle)) return false;
                using var item = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                item.CancelAfter(TimeSpan.FromSeconds(20));
                if ((await admission.CheckAsync(initial.Access, handle.Asset, handle.Digest, initial.Profile.Rules,
                    review.Kind is "share" or "delay-on" or "area-on", item.Token, handle.Facts)).Preview == null) return false;
            }
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private Parsed? Read(string owner, byte[] raw)
    {
        JournalEdit? edit;
        try { edit = JsonSerializer.Deserialize<JournalEdit>(raw, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
        if (edit?.Reviews == null || edit.Operation == Guid.Empty || edit.Switches == null && edit.Reviews.Length != 1) return null;
        var reviews = new List<JournalReview>();
        foreach (var token in edit.Reviews)
        {
            if (tokens.Read<JournalReview>("review", token) is not { } review || review.Owner != owner ||
                edit.Switches != null && (review.Kind != "share" || !edit.Switches.Journal || review.Target.Trip != edit.Switches.Trip))
                return null;
            reviews.Add(review);
        }
        if (reviews.Select(item => (item.Use.Connection, item.Use.Asset)).Distinct().Count() != reviews.Count) return null;
        var includes = reviews.Any(item => item.Kind == "share");
        return includes == edit.Include && includes == edit.ConfirmIndexed ? new(edit, reviews.ToArray()) : null;
    }

    private JournalAttempt? Attempt(string owner, string? proof) =>
        tokens.Read<JournalAttempt>("attempt", proof) is { } attempt && attempt.Owner == owner ? attempt : null;

    private static string Digest(byte[] raw) => Convert.ToHexString(SHA256.HashData(raw));

    private async Task<JournalOutcome?> ReceiptAsync(JournalAttempt attempt, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<PhotoReceiptRow>($"""
            SELECT correlation AS "Correlation", outcome::text AS "Outcome"
            FROM public.visit_photo_receipts WHERE owner = {attempt.Owner} AND operation = {attempt.Operation}
                AND retain_until > clock_timestamp()
            """).SingleOrDefaultAsync(ct);
        return row?.Correlation == attempt.Correlation ? TripPhotoStore.FromJson<JournalOutcome>(row.Outcome) : null;
    }

    private Task<bool> OperationUsedAsync(JournalAttempt attempt, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM public.visit_photo_receipts
            WHERE owner = {attempt.Owner} AND operation = {attempt.Operation}) AS "Value"
            """).SingleAsync(ct);

    private async Task RecordAsync(JournalAttempt attempt, JournalOutcome result, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public.visit_photo_receipts WHERE owner = {attempt.Owner} AND retain_until <= clock_timestamp()
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.visit_photo_receipts VALUES ({attempt.Owner}, {attempt.Operation}, {attempt.RetainUntil},
                {attempt.Correlation}, {TripPhotoStore.Json(result)}::jsonb)
            """, ct);
    }

    private sealed record Parsed(JournalEdit Edit, JournalReview[] Reviews);
}
