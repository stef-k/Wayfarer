using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Wayfarer.Models;
using Wayfarer.Util;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Protects Segment material comparisons and adapter-scoped five-minute consent.</summary>
internal sealed class SegmentReceiptTokens(IDataProtectionProvider provider, TimeProvider clock)
{
    internal const string ClearHeader = "X-Wayfarer-Clear-Route-Confirmation";

    /// <summary>Issues a stable comparison for everything a deletion would remove.</summary>
    internal string Material(Segment segment) => Protector("material").Protect(MaterialFingerprint(segment));

    /// <summary>Compares material from the current locked target with its original owner snapshot.</summary>
    internal bool MatchesMaterial(string token, Segment segment) =>
        Read("material", token) == MaterialFingerprint(segment);

    /// <summary>Includes scoped route, nullable published scalars and exact private Planning serialization.</summary>
    internal static string MaterialFingerprint(Segment segment) =>
        Hash(Utf8(segment.UserId), Utf8(segment.TripId.ToString("D")), Utf8(segment.Id.ToString("D")),
            Utf8(SegmentAggregateTokenService.RouteFingerprint(segment)),
            Utf8(SegmentReceiptEffects.Text("title", segment.Title)),
            Utf8(SegmentReceiptEffects.Text("notes", RichNotes.Normalize(segment.Notes))),
            Utf8(TripStructureDigests.Planning(segment.Planning) ?? ""),
            Utf8(segment.ProviderAutomaticTicks?.ToString(CultureInfo.InvariantCulture) ?? ""),
            Utf8(segment.ProviderRouteDigest ?? ""));

    /// <summary>Issues expiring consent for one preview and exact set of effects.</summary>
    internal SegmentReceiptConsent Issue(string purpose, string fingerprint)
    {
        var expiresAt = clock.GetUtcNow().AddMinutes(5);
        return new(Protector(purpose).Protect(JsonSerializer.Serialize(new Consent(fingerprint, expiresAt))), expiresAt.UtcDateTime);
    }

    /// <summary>Checks the original expiry without extending it after waits or replay.</summary>
    internal bool Matches(string purpose, string? token, string fingerprint)
    {
        if (token == null || Read(purpose, token) is not { } value) return false;
        try
        {
            var consent = JsonSerializer.Deserialize<Consent>(value);
            return consent?.Fingerprint == fingerprint && clock.GetUtcNow() < consent.ExpiresAt;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Reads authenticated comparison data without reflecting invalid token content.</summary>
    internal string? Read(string purpose, string token)
    {
        try { return Protector(purpose).Unprotect(token); }
        catch (Exception error) when (error is CryptographicException or FormatException) { return null; }
    }

    /// <summary>Separates material, duration, deletion and clear-consent token purposes.</summary>
    internal IDataProtector Protector(string purpose) => provider.CreateProtector("Wayfarer.TripSegment.Receipt.v1", purpose);

    /// <summary>Authenticated comparison and exclusive expiry for one consent.</summary>
    private sealed record Consent(string Fingerprint, DateTimeOffset ExpiresAt);
}

/// <summary>Opaque consent and its user-facing expiry.</summary>
internal sealed record SegmentReceiptConsent(string Token, DateTime ExpiresAt);
