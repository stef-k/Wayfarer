using Microsoft.AspNetCore.DataProtection;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Administrator-configured bounds and first-search radius, in metres.</summary>
internal sealed record NearbyLimits(int Minimum, int Maximum, int Default);

/// <summary>Reports only checked coverage and a protected next offset, never coordinates or provider metadata.</summary>
internal sealed record NearbyBatch(string State, PickerItem[] Items, int Checked, int ElapsedMs, string? Continuation = null);

public sealed partial class TripPhotoPicker
{
    /// <summary>A continuation cannot outlive the exact owner, saved pin and provider authority it scanned.</summary>
    private sealed record NearbyBinding(string Owner, Guid Trip, Guid TripInstance, Guid Place, Guid Instance, Guid Pin,
        Guid Profile, long Policy, int Radius, int Next, DateTimeOffset Expires);

    /// <summary>Runs a single explicit bounded step without holding a photo writer lock over provider I/O.</summary>
    internal async Task<NearbyBatch> NearbyAsync(Guid trip, Guid place, string owner, int radius, string? continuation,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(12));
        var token = budget.Token;
        try
        {
            await using var coordinator = await factory.CreateDbContextAsync(token);
            await using var lease = await coordinator.Database.BeginTransactionAsync(token);
            if (!await TakeNearbySlotAsync(coordinator, owner, token)) return new("busy", [], 0, 0);
            var read = await authority.ReadAsync(trip, null, owner, token, new("place", place));
            if (read?.Target is not { Latitude: not null, Longitude: not null, PinVersion: { } pin })
                return new("stale", [], 0, 0);
            var limits = read.Policy.Options.NearbySettings;
            if (radius < limits.Minimum || radius > limits.Maximum) return new("stale", [], 0, 0);
            var access = profiles.Access(owner, read.Profile, read.Policy);
            if (access == null) return new("unavailable", [], 0, 0);
            var binding = new NearbyBinding(owner, trip, read.Trip.InstanceId, place, read.Instance, pin,
                read.Profile.Revision, read.Policy.Revision, radius, 1, DateTimeOffset.UtcNow.AddMinutes(15));
            var cursor = ReadNearbyCursor(binding, continuation);
            if (cursor == null) return new("stale", [], 0, 0);
            return await ScanAsync(read, access, cursor, clock, token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new("unavailable", [], 0, (int)clock.ElapsedMilliseconds);
        }
    }

    /// <summary>Separate transaction-level slot coordinates explicit requests across application instances.</summary>
    private static Task<bool> TakeNearbySlotAsync(ApplicationDbContext db, string owner, CancellationToken token)
    {
        var key = "Wayfarer.TripPhotos.Nearby:" + owner;
        return db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS "Value"
            """).SingleAsync(token);
    }

    /// <summary>Compares all binding facts while retaining the last successful provider offset.</summary>
    private NearbyBinding? ReadNearbyCursor(NearbyBinding initial, string? continuation)
    {
        if (continuation == null) return initial;
        if (continuation.Length is 0 or > 4096) return null;
        try
        {
            var value = TripPhotoStore.FromJson<NearbyBinding>(nearbyTokens.Unprotect(continuation));
            return value.Expires > DateTimeOffset.UtcNow && value with { Next = 1, Expires = initial.Expires } == initial
                ? value : null;
        }
        catch (Exception error) when (error is CryptographicException or JsonException) { return null; }
    }

    /// <summary>A stopped or unavailable scan is not evidence that the whole library was searched.</summary>
    private async Task<NearbyBatch> ScanAsync(PhotoRead read, ImmichAccess access, NearbyBinding cursor,
        Stopwatch clock, CancellationToken token)
    {
        var page = cursor.Next;
        var count = 0;
        var items = new List<PickerItem>();
        string state = "more";
        try
        {
            for (var index = 0; index < 3; index++)
            {
                var response = await provider.NearbyPageAsync(access, read.Target!, cursor.Radius, page, token);
                count += response.Checked;
                items.AddRange(response.Matches.Select(asset => Item(read, asset.Id, asset.Name, "asset")));
                if (!response.More)
                {
                    state = "finished";
                    break;
                }
                page++;
            }
        }
        catch (PhotoProviderUnavailable) { state = "unavailable"; }
        if (!await authority.IsCurrentAsync(read, token)) return new("stale", [], 0, (int)clock.ElapsedMilliseconds);
        var continuation = state == "finished" ? null : nearbyTokens.Protect(TripPhotoStore.Json(
            cursor with { Next = page, Expires = DateTimeOffset.UtcNow.AddMinutes(15) }));
        return new(state, items.DistinctBy(item => item.Key).ToArray(), count, (int)clock.ElapsedMilliseconds, continuation);
    }
}
