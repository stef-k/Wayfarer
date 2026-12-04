using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Current matched preferences are always interpreted inside the installation policy bounds.</summary>
internal sealed record TimelinePhotoLimits(int MinMetres, int MaxMetres, int MinMinutes, int MaxMinutes)
{
    internal TimelinePhotoSettings Apply(TimelinePhotoSettings value) => value with
    {
        Metres = Math.Clamp(value.Metres, MinMetres, MaxMetres), Minutes = Math.Clamp(value.Minutes, MinMinutes, MaxMinutes)
    };
}

/// <summary>A protected provider reference distinguishes catalog choices from saved previews and matched suggestions.</summary>
internal sealed record TimelinePhotoHandle(string Owner, Guid Connection, Guid Asset, Guid Profile, long Policy,
    DateTimeOffset Expires, string? Digest = null, TimelinePhotoFacts? Facts = null, Guid? Settings = null, string? Label = null,
    bool Catalog = false);

/// <summary>Opaque owner and provider references, distinct from revocable public URLs.</summary>
internal sealed class TimelinePhotoTokens(IDataProtectionProvider protection)
{
    /// <summary>Separates preview, placement, review and attempt authorities.</summary>
    internal string Write<T>(string purpose, T value) => protection.CreateProtector("Wayfarer.TimelinePhotos.1", purpose)
        .Protect(TripPhotoStore.Json(value));

    /// <summary>Untrusted handles cannot disclose or be converted into a different kind of authority.</summary>
    internal T? Read<T>(string purpose, string? value) where T : class
    {
        if (value is not { Length: > 0 and <= 12_288 }) return null;
        try { return TripPhotoStore.FromJson<T>(protection.CreateProtector("Wayfarer.TimelinePhotos.1", purpose).Unprotect(value)); }
        catch (Exception exception) when (exception is CryptographicException or JsonException) { return null; }
    }
}

/// <summary>Current provider grant, revision and effective matching controls for one owner snapshot.</summary>
internal sealed record TimelinePhotoAuthority(string Owner, PhotoProfile Profile, PhotoOutboundPolicy.Snapshot Policy,
    TimelinePhotoSettings Settings, ImmichAccess? Access)
{
    /// <summary>Prevents references moving between connections, policy reloads or credential renewals.</summary>
    internal bool Admits(TimelinePhotoHandle handle) => Access != null && handle.Owner == Owner &&
        handle.Connection == Profile.ConnectionId && handle.Profile == Profile.Revision && handle.Policy == Policy.Revision &&
        handle.Expires > DateTimeOffset.UtcNow && (handle.Settings == null || Settings.Enabled && handle.Settings == Settings.Revision);

    /// <summary>Issues a private reference without serializing an Immich resource ID in clear text.</summary>
    internal TimelinePhotoHandle Handle(Guid asset) => new(Owner, Profile.ConnectionId, asset, Profile.Revision,
        Policy.Revision, DateTimeOffset.UtcNow.AddMinutes(15));

    /// <summary>Inclusive elapsed time and globe distance, evaluated against exact saved inputs.</summary>
    internal double? Distance(TimelinePhotoStop stop, TimelinePhotoFacts facts)
    {
        if (!Settings.Enabled || stop.Latitude is not (>= -90 and <= 90) || stop.Longitude is not (>= -180 and <= 180) ||
            Math.Abs((stop.Instant - facts.Instant).TotalMinutes) > Settings.Minutes) return null;
        var distance = DistanceChecker.HaversineDistance(stop.Latitude.Value, stop.Longitude.Value, facts.Latitude, facts.Longitude);
        return distance <= Settings.Metres ? distance : null;
    }
}

/// <summary>Shares the existing account and installation authority with Trip media.</summary>
internal sealed class TimelinePhotoAuthorityReader(TimelinePhotoStore store, TripPhotoStore photos,
    PhotoOutboundPolicy outbound, PhotoProfileService profiles)
{
    /// <summary>Captures current revisions without waiting on the provider.</summary>
    internal async Task<TimelinePhotoAuthority> ReadAsync(string owner, CancellationToken ct)
    {
        var policy = await outbound.ReadAsync(ct);
        var profile = await photos.ProfileAsync(owner, ct);
        var settings = policy.Options.TimelineSettings.Apply(await store.SettingsAsync(owner, ct));
        return new(owner, profile, policy, settings, profiles.Access(owner, profile, policy));
    }

    /// <summary>Previews and catalog responses cannot publish a superseded private grant.</summary>
    internal async Task<bool> IsCurrentAsync(TimelinePhotoAuthority initial, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(initial.Owner, ct)) return false;
        var current = await ReadAsync(initial.Owner, ct);
        return current.Policy.Revision == initial.Policy.Revision && current.Profile.Revision == initial.Profile.Revision &&
            current.Settings == initial.Settings;
    }
}
