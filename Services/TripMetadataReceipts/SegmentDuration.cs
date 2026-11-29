using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Wayfarer.Models;
using static Wayfarer.Services.TripMetadataReceipts.SegmentReceiptBodies;
using static Wayfarer.Services.TripMetadataReceipts.TripMetadataIdentity;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Shared saved-input eligibility and explicit duration intents for the two protected adapters.</summary>
internal static class SegmentDuration
{
    /// <summary>Reads the same closed intent from either adapter.</summary>
    internal static SegmentDurationChange Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("kind", out var kind))
            throw TripStructureBodies.Invalid();
        switch (Opaque(kind))
        {
            case "setManual":
                Require(payload, ["kind", "minutes"]);
                var value = payload.GetProperty("minutes");
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var minutes)
                    || !double.IsFinite(minutes) || minutes < 0) throw TripStructureBodies.Invalid();
                return new(minutes);
            case "resetAutomatic":
                Require(payload, ["kind"]);
                return new(null);
            default:
                throw TripStructureBodies.Invalid();
        }
    }

    /// <summary>Publishes the precise persisted value and the eligibility for both controls.</summary>
    internal static object Original(Segment segment, SegmentReceiptTokens tokens)
    {
        var (savedInputs, automatic) = Qualify(segment);
        return new
        {
            estimatedDurationTicks = segment.EstimatedDuration?.Ticks.ToString(CultureInfo.InvariantCulture),
            estimatedDurationSource = segment.EstimatedDurationSource.ToString(),
            durationToken = tokens.Protector("duration").Protect(Fingerprint(segment)),
            savedInputs,
            canSetManual = automatic.HasValue,
            canResetAutomatic = automatic.HasValue
        };
    }

    /// <summary>Checks the locked current route, persisted basis and exact linked profile values.</summary>
    internal static void RequireOriginal(string token, Segment segment, SegmentReceiptTokens tokens)
    {
        if (tokens.Read("duration", token) != Fingerprint(segment)) throw SegmentReceiptMutations.Stale();
    }

    /// <summary>Resolves the selected active duration without altering the route or its independent Automatic basis.</summary>
    internal static (TimeSpan Duration, EstimatedDurationSource Source) Select(Segment segment, SegmentDurationChange change)
    {
        var manual = change.Minutes is { } minutes ? NormalizeManual(segment, minutes) : (TimeSpan?)null;
        var (_, automatic) = Qualify(segment);
        if (!automatic.HasValue) throw SegmentReceiptMutations.Stale("segment-duration-unavailable");
        return manual is { } value ? (value, EstimatedDurationSource.Manual) : (automatic.Value, EstimatedDurationSource.Automatic);
    }

    /// <summary>Retains exact prior Manual ticks when its presented minute value matches the submitted one.</summary>
    private static TimeSpan NormalizeManual(Segment segment, double minutes)
    {
        try { return SegmentRouteReconciler.ManualDuration(segment, minutes); }
        catch (Exception error) when (error is ArgumentOutOfRangeException or OverflowException)
        {
            throw TripStructureBodies.Invalid();
        }
    }

    /// <summary>Uses existing qualified provider evidence or deterministic profile inputs without provider contact.</summary>
    internal static (string SavedInputs, TimeSpan? Automatic) Qualify(Segment segment)
    {
        if (SegmentRouteProvenance.Capture(segment) != null)
            return SegmentProviderDuration.QualifiedTicks(segment) is { } ticks
                ? ("providerRetained", TimeSpan.FromTicks(ticks)) : ("providerUnavailable", null);
        if (segment.TransportProfile is not { PlanningSpeedKmh: > 0 and var speed } profile
            || profile.Id != segment.TransportProfileId || profile.Key != TransportProfile.NormalizeKey(segment.Mode)
            || !double.IsFinite(speed)) return ("insufficient", null);
        try
        {
            var coordinates = segment.RouteGeometry is { } line
                ? SegmentRouteReconciler.IsValidSavedLine(line) ? line.Coordinates : null
                : Fallback(segment);
            if (coordinates == null) return ("insufficient", null);
            var metres = SegmentMeasurementCalculator.CalculateDistance(coordinates).UnroundedMetres;
            return ("profileDerivable", SegmentMeasurementCalculator.CalculateAutomaticDuration(metres, speed));
        }
        catch (Exception error) when (error is ArgumentException or OverflowException) { return ("insufficient", null); }
    }

    /// <summary>Requires every saved anchor when no stored line supplies the measurement coordinates.</summary>
    private static NetTopologySuite.Geometries.Coordinate[]? Fallback(Segment segment)
    {
        var chain = new[] { segment.FromPlace }.Concat(segment.Waypoints.OrderBy(row => row.Position).Select(row => row.Place))
            .Append(segment.ToPlace).ToArray();
        return chain.All(place => SegmentProviderDuration.IsOwnedLocated(segment, place))
            ? chain.Select(place => place!.Location!.Coordinate).ToArray() : null;
    }

    /// <summary>Includes the raw pair so a stale or cleared basis invalidates an older original.</summary>
    private static string Fingerprint(Segment segment) => Hash(
        Utf8(SegmentAggregateTokenService.RouteFingerprint(segment)),
        Utf8(SegmentReceiptEffects.GeometryDigest(segment.RouteGeometry) ?? ""),
        Utf8(segment.ProviderAutomaticTicks?.ToString(CultureInfo.InvariantCulture) ?? ""),
        Utf8(segment.ProviderRouteDigest ?? ""),
        Utf8(segment.TransportProfileId?.ToString("D") ?? ""),
        Utf8(segment.TransportProfile?.Key ?? ""),
        Utf8(segment.TransportProfile?.PlanningSpeedKmh?.ToString("R", CultureInfo.InvariantCulture) ?? ""));
}

/// <summary>Null minutes denote an explicit Automatic Reset. A missing intent denotes Keep.</summary>
internal sealed record SegmentDurationChange(double? Minutes);
