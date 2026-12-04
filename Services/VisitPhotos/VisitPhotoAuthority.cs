using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Separate owner-only Visit grants, never usable as Timeline or visitor references.</summary>
internal sealed class VisitPhotoTokens(IDataProtectionProvider protection)
{
    internal string Write<T>(string purpose, T value) => protection.CreateProtector("Wayfarer.VisitPhotos.1", purpose)
        .Protect(TripPhotoStore.Json(value));

    /// <summary>Rejects malformed or wrong-purpose grants without exposing provider references.</summary>
    internal T? Read<T>(string purpose, string? value) where T : class
    {
        if (value is not { Length: > 0 and <= 16_384 }) return null;
        try { return TripPhotoStore.FromJson<T>(protection.CreateProtector("Wayfarer.VisitPhotos.1", purpose).Unprotect(value)); }
        catch (Exception error) when (error is CryptographicException or JsonException) { return null; }
    }
}

/// <summary>Provider authority bound to this owner, policy and the independent Visit matching settings.</summary>
internal sealed class VisitPhotoAuthority(VisitPhotoStore store, TripPhotoStore photos, PhotoOutboundPolicy outbound,
    PhotoProfileService profiles)
{
    internal async Task<TimelinePhotoAuthority> ReadAsync(string owner, CancellationToken ct)
    {
        var policy = await outbound.ReadAsync(ct);
        var profile = await photos.ProfileAsync(owner, ct);
        var settings = policy.Options.TimelineSettings.Apply(await store.SettingsAsync(owner, ct));
        return new(owner, profile, policy, settings, profiles.Access(owner, profile, policy));
    }

    /// <summary>Owner grants cannot be returned after their installation policy, connection or settings are superseded.</summary>
    internal async Task<bool> IsCurrentAsync(TimelinePhotoAuthority initial, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(initial.Owner, ct)) return false;
        var current = await ReadAsync(initial.Owner, ct);
        return current.Policy.Revision == initial.Policy.Revision && current.Profile.Revision == initial.Profile.Revision &&
            current.Settings == initial.Settings;
    }

    /// <summary>Inclusive elapsed time and saved snapshot distance. Open Visits end at saved last seen.</summary>
    internal static double? Distance(JournalVisit visit, TimelinePhotoFacts facts, TimelinePhotoSettings settings)
    {
        if (!settings.Enabled || !visit.Matchable || visit.Latitude is not { } latitude ||
            visit.Longitude is not { } longitude || (visit.Arrived - facts.Instant).TotalMinutes > settings.Minutes ||
            (facts.Instant - visit.Until).TotalMinutes > settings.Minutes) return null;
        var metres = DistanceChecker.HaversineDistance(latitude, longitude,
            facts.Latitude, facts.Longitude);
        return metres <= settings.Metres ? metres : null;
    }
}
