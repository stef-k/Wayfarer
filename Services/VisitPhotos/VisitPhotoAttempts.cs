using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;
using Wayfarer.Models;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Exact owner choices. Bulk tokens may only be used for first activation against the reviewed switch revision.</summary>
internal sealed record JournalSwitchEdit(Guid Trip, Guid Revision, bool Progress, bool Journal);
internal sealed record JournalEdit(Guid Operation, string[] Reviews, JournalSwitchEdit? Switches, bool ConfirmIndexed, bool Include);
internal sealed record JournalAttempt(string Owner, Guid Operation, string Correlation, DateTimeOffset Expires, DateTimeOffset RetainUntil);
internal sealed record JournalOutcome(Guid Operation, string State, string Reason, string Kind, Guid? Visit, string? Asset,
    Guid? Trip, bool? Progress, bool? Journal, int? Approved, JournalVisit? Destination);

/// <summary>Exact-attempt dispatch, historical receipt and live read are distinct operations.</summary>
internal sealed class VisitPhotoAttempts(ApplicationDbContext db, TripPhotoStore photos, VisitPhotoAuthority authority,
    VisitPhotoTokens tokens, PhotoAdmission admission, PhotoOutboundPolicy outbound, VisitPhotoCommit commit)
{
    internal async Task<string?> PrepareAsync(string owner, byte[] raw, CancellationToken ct)
    {
        if (Read(owner, raw) is not { } parsed || parsed.Reviews.Any(review => review.Expires <= DateTimeOffset.UtcNow))
            return null;
        var now = await photos.ClockAsync(ct);
        return tokens.Write("attempt", new JournalAttempt(owner, parsed.Edit.Operation, Digest(raw), now.AddMinutes(15), now.AddDays(7)));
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

    /// <summary>Matching receipt lookup does not depend on a provider, switch state or Visit still being present.</summary>
    internal async Task<JournalOutcome?> LookupAsync(string owner, string? proof, CancellationToken ct) =>
        Attempt(owner, proof) is { } attempt ? await ReceiptAsync(attempt, ct) : null;

    private async Task<JournalOutcome?> CommitAsync(JournalAttempt attempt, Parsed parsed, bool providerAccepted,
        CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(attempt.Owner, ct)) return null;
        if (await ReceiptAsync(attempt, ct) is { } prior) return prior;
        var now = await photos.ClockAsync(ct);
        if (now >= attempt.RetainUntil || await OperationUsedAsync(attempt, ct)) return null;
        var current = await authority.ReadAsync(attempt.Owner, ct);
        using var lease = await outbound.EnterAsync(ct);
        var reason = now >= attempt.Expires || parsed.Reviews.Any(item => item.Expires <= now) ? "attempt-expired"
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
