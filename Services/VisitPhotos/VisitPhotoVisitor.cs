using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>One visitor admission path for listing, direct images, and warmed conditional requests.</summary>
internal sealed class VisitPhotoVisitor(VisitPhotoStore store, TripPhotoStore photos, VisitPhotoAuthority authority,
    VisitPhotoPrivacy privacy, PhotoOutboundPolicy outbound, PhotoAdmission admission)
{
    internal static string Url(Guid trip, Guid id) => $"/visit-photos/visitor/{trip:D}/image/{id:D}";

    /// <summary>Only admitted opaque URLs are returned. The original order is not chronological.</summary>
    internal async Task<string[]> ListAsync(Guid tripId, CancellationToken ct) =>
        (await ReadAsync(tripId, null, ct)).Select(photo => Url(tripId, photo.Id)).ToArray();

    /// <summary>Exact-image lookups never upgrade the caller's permissions based on cookies.</summary>
    internal async Task<byte[]?> ImageAsync(Guid tripId, Guid id, CancellationToken ct) =>
        (await ReadAsync(tripId, id, ct)).SingleOrDefault()?.Bytes;

    /// <summary>Does not hold database fences during remote work. Final checks run after the last provider wait.</summary>
    private async Task<List<Admitted>> ReadAsync(Guid tripId, Guid? id, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var token = budget.Token;
            var trip = await store.TripAsync(tripId, false, token);
            if (trip is not { Public: true, Journal: true }) return [];
            var initial = await authority.ReadAsync(trip.Owner, token);
            var candidates = await store.ForTripAsync(trip.Owner, trip.Id, trip.Instance, true, id, token);
            var placements = new List<Admitted>();
            foreach (var use in candidates)
                if (use.Facts is { } facts && use.PublicId is { } exact)
                    placements.Add(new(exact, use, facts, null));

            if (id.HasValue)
            {
                if (placements.SingleOrDefault() is not { } photo ||
                    !await EligibleAsync(trip, photo.Use, photo.Facts, false, token)) return [];
                using var provider = CancellationTokenSource.CreateLinkedTokenSource(token);
                provider.CancelAfter(TimeSpan.FromSeconds(18));
                try
                {
                    var check = await ProviderAsync(initial, photo.Use, photo.Facts, provider.Token);
                    if (check.Preview == null) return [];
                    photo = photo with { Bytes = check.Preview.Bytes };
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
                return await FinalizeAsync(trip, initial, [photo], token);
            }

            async Task<bool> Provider(Admitted photo, CancellationToken abort) =>
                (await ProviderAsync(initial, photo.Use, photo.Facts, abort)).Preview != null;
            async Task<bool> Check(Admitted photo, CancellationToken abort) =>
                await EligibleAsync(trip, photo.Use, photo.Facts, false, abort) && await Provider(photo, abort);
            var admitted = await PhotoListingChecks.ConfirmAsync(placements, 1, Check, admission, initial.Access,
                initial.Profile.Rules, photo => new(photo.Use.Asset, photo.Use.Digest, photo.Facts), token);
            return admitted.Length == 0 ? [] : await FinalizeAsync(trip, initial, admitted, token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return []; }
    }

    /// <summary>Profile, use, live link, delay revision and applicable polygon revisions must survive the wait.</summary>
    private async Task<List<Admitted>> FinalizeAsync(JournalTrip trip, TimelinePhotoAuthority initial,
        IReadOnlyList<Admitted> admitted, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(trip.Owner, ct) ||
            await store.TripAsync(trip.Id, true, ct) is not { Public: true, Journal: true } current ||
            current.Instance != trip.Instance || current.Owner != trip.Owner ||
            (await photos.ProfileAsync(trip.Owner, ct)).Revision != initial.Profile.Revision) return [];
        using var lease = await outbound.EnterAsync(ct);
        if (lease.Policy.Revision != initial.Policy.Revision) return [];
        var result = new List<Admitted>();
        foreach (var photo in admitted)
        {
            // Pin the live linkage before reading the use again, including retirement by Visit corrections.
            if (await EligibleAsync(current, photo.Use, photo.Facts, true, ct) &&
                await store.UseAsync(trip.Owner, photo.Use.Connection, photo.Use.Asset, ct) == photo.Use)
                result.Add(photo);
        }
        return result;
    }

    /// <summary>Owner status uses the visitor path and reports local restrictions separately from source checks.</summary>
    internal async Task<object> StatusAsync(string owner, JournalVisit visit, JournalUse use, CancellationToken ct)
    {
        var trip = await store.TripAsync(visit.Trip, false, ct);
        var restrictions = use.Facts is { } facts ? await privacy.ReadAsync(owner, visit, facts, ct) : null;
        var linked = trip != null && await store.IsLinkedAsync(trip, visit, false, ct);
        var state = use.PublicId == null ? "Private" : !linked ? "No longer linked to its original Trip"
            : trip is not { Public: true, Journal: true } ? "Journal photos are off or the Trip is private"
            : restrictions == null ? "Visit is open or saved facts or policy are invalid"
            : !restrictions.Allows(use) ? "Withheld by privacy restrictions" : "Photo unavailable or changed";
        string? url = null;
        if (use.PublicId is { } id && (await ReadAsync(visit.Trip, id, ct)).Count != 0)
        {
            state = "Visible to visitors";
            url = Url(visit.Trip, id);
        }
        return new { State = state, Url = url, Restrictions = restrictions,
            DelayApproved = restrictions != null && use.DelayApproval == restrictions.DelayRevision,
            AreaApproved = use.AreaApproval == use.AreaRules };
    }

    /// <summary>Only closed, owned Visits linked through their Place to the original live Trip are eligible.</summary>
    private async Task<bool> EligibleAsync(JournalTrip trip, JournalUse use, TimelinePhotoFacts facts,
        bool locked, CancellationToken ct)
    {
        if (use.Visit is not { } id || await store.VisitAsync(trip.Owner, id, false, ct) is not { } visit ||
            !await store.IsLinkedAsync(trip, visit, locked, ct)) return false;
        // Match FK deletion's lock order (Place before Visit) and reject any Visit changed while waiting.
        if (locked && await store.VisitAsync(trip.Owner, id, true, ct) != visit) return false;
        return await privacy.ReadAsync(trip.Owner, visit, facts, ct) is { } rules && rules.Allows(use);
    }

    private Task<PhotoAssessment> ProviderAsync(TimelinePhotoAuthority initial, JournalUse use, TimelinePhotoFacts facts,
        CancellationToken ct) => admission.CheckAsync(initial.Profile.ConnectionId == use.Connection ? initial.Access : null,
        use.Asset, use.Digest, initial.Profile.Rules, true, ct, facts);

    private sealed record Admitted(Guid Id, JournalUse Use, TimelinePhotoFacts Facts, byte[]? Bytes);
}
