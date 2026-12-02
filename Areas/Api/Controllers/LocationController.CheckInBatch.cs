using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Services.LocationMutations;

namespace Wayfarer.Areas.Api.Controllers;

public partial class LocationController
{
    private static readonly TimeSpan BatchStartBudget = TimeSpan.FromSeconds(4);
    private const int BatchCapacityRetrySeconds = 12;

    /// <summary>Processes independent portable creates in order; an incomplete reply is reconciled by key-status.</summary>
    [HttpPost("check-in/batch")]
    public async Task<IActionResult> CheckInBatch([FromServices] IOptions<JsonOptions> json, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        var user = await MobileBearer.ResolveAsync(HttpContext, _dbContext, token);
        if (user == null) return Unauthorized("Invalid or missing API token.");

        if (!LocationCheckInBatchBody.Supports(Request)) return StatusCode(415, "Expected identity-encoded UTF-8 JSON.");
        if (Request.Headers.ContainsKey(IdempotencyKeyHeaderName))
            return BadRequest("Batch keys belong in the item wrappers.");

        IReadOnlyList<LocationCheckInBatchBody.Item> items;
        try { items = await LocationCheckInBatchBody.ReadAsync(Request.Body, token); }
        catch (LocationCheckInBatchBody.TooLargeException) { return StatusCode(413, "Check-in batch exceeds 65,536 bytes."); }
        catch (JsonException) { return BadRequest("Invalid check-in batch envelope."); }

        try
        {
            return await RunCheckInBatchAsync(user, items, json.Value.JsonSerializerOptions, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure)
        {
            // No provider error text, capture values or exception payload belongs in this response or log.
            _logger.LogError("Check-in batch interrupted. Failure type: {ExceptionType}", failure.GetType().Name);
            try
            {
                // Account deletion can remove a committed row while unlocked post-write work is running.
                if (!await HasCurrentBatchAuthorityAsync(user.Id, token)) return Unauthorized("Invalid or missing API token.");
            }
            catch (Exception authorityFailure) when (!token.IsCancellationRequested)
            {
                _logger.LogError("Check-in batch authority could not be verified. Failure type: {ExceptionType}",
                    authorityFailure.GetType().Name);
            }
            return StatusCode(500, "Check-in batch interrupted. Reconcile all submitted keys.");
        }
    }

    /// <summary>Stops before starting another item after the cutoff, without timing out an admitted item.</summary>
    private async Task<IActionResult> RunCheckInBatchAsync(ApplicationUser user,
        IReadOnlyList<LocationCheckInBatchBody.Item> items, JsonSerializerOptions json, CancellationToken token)
    {
        var results = new List<BatchResult>(items.Count);
        var started = Stopwatch.GetTimestamp();
        string? stop = null;
        int? retryAfter = null;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (stop == null && Stopwatch.GetElapsedTime(started) >= BatchStartBudget)
                stop = "time-budget";
            if (stop != null)
            {
                results.Add(new(item.Key, "notAttempted", Code: stop));
                continue;
            }

            var result = await ProcessBatchCheckInAsync(user, item, json, token);
            if (result == null) return Unauthorized("Invalid or missing API token.");
            results.Add(result);
            if (result.State == "unknown") stop = "stopped";
            if (result.Code is "account-capacity" or "server-capacity")
            {
                stop = result.Code;
                retryAfter = BatchCapacityRetrySeconds;
            }
        }

        if (!await HasCurrentBatchAuthorityAsync(user.Id, token)) return Unauthorized("Invalid or missing API token.");
        return new JsonResult(new BatchReply(results, retryAfter));
    }

    /// <summary>Authority loss returns no result. Only the committed new winner reaches post-write work.</summary>
    private async Task<BatchResult?> ProcessBatchCheckInAsync(ApplicationUser user, LocationCheckInBatchBody.Item item,
        JsonSerializerOptions json, CancellationToken token)
    {
        IDisposable? permit = null;
        try
        {
            Location? inserted = null;
            int capacity;
            await using (var fence = await BeginBatchCheckInAsync(user.Id, token))
            {
                if (!await HasBatchAuthorityAsync(user.Id, token)) return null;
                if (await ApiLocationCreation.FindKeyedWinnerAsync(_dbContext, user.Id, item.Key, token) is { } winner)
                    return new(item.Key, "stored", winner.Id);

                permit = _ingestionAdmission.TryAcquire(user.Id, out capacity);
                if (permit != null)
                {
                    inserted = await InsertBatchCheckInAsync(user.Id, item, json, fence, token);
                    if (inserted == null) return new(item.Key, "rejected", Code: "invalid-capture");
                    if (!await TryCommitBatchCheckInAsync(fence, token)) return new(item.Key, "unknown");
                }
            }

            if (inserted == null) return await RecheckBatchCapacityAsync(user.Id, item.Key, capacity, token);
            var retained = await ApiLocationCreation.EnrichWinnerAsync(_dbContext, _reverseGeocodingService, inserted, token);
            return await CompleteCheckInAsync(user, retained)
                ? new(item.Key, "stored", retained.Id)
                : new(item.Key, "deleted");
        }
        catch (LocationDeletedException) { return new(item.Key, "deleted"); }
        finally
        {
            permit?.Dispose();
            // The request scope owns the collaborating services, but tracked entities never cross item units of work.
            _dbContext.ChangeTracker.Clear();
        }
    }

    /// <summary>On refusal classify again under a fresh fence, allowing a competing transport to have won.</summary>
    private async Task<BatchResult?> RecheckBatchCapacityAsync(string owner, Guid key, int capacity, CancellationToken token)
    {
        await using var fence = await BeginBatchCheckInAsync(owner, token);
        if (!await HasBatchAuthorityAsync(owner, token)) return null;
        if (await ApiLocationCreation.FindKeyedWinnerAsync(_dbContext, owner, key, token) is { } winner)
            return new(key, "stored", winner.Id);
        return new(key, "notAttempted", Code: capacity == 429 ? "account-capacity" : "server-capacity");
    }

    /// <summary>Only a validated new capture is inserted; known database input failures require confirmed rollback.</summary>
    private async Task<Location?> InsertBatchCheckInAsync(string owner, LocationCheckInBatchBody.Item item,
        JsonSerializerOptions json, IDbContextTransaction fence, CancellationToken token)
    {
        var dto = BindBatchCapture(item.Capture, json);
        if (dto == null || ValidateCheckIn(dto, owner, out var latitude, out var longitude) != null) return null;

        (DateTime Utc, string Zone) clock;
        try { clock = CheckInClock(dto, latitude, longitude); }
        catch (InvalidOperationException failure) when (IsInvalidCheckInClock(dto.Timestamp, failure.InnerException))
        {
            return null;
        }

        var location = await MapCheckInAsync(owner, item.Key, dto, latitude, longitude, clock, token);
        ApiLocationCreation.Prepare(location);
        try { await ApiLocationCreation.InsertKeyedAsync(_dbContext, location, token); }
        catch (DbUpdateException failure) when (failure.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: "FK_Locations_ActivityTypes_ActivityTypeId"
        } or PostgresException { SqlState: PostgresErrorCodes.CharacterNotInRepertoire })
        {
            await fence.RollbackAsync(token);
            return null;
        }
        return location;
    }

    /// <summary>Offsetless clocks can be ambiguous, skipped, or outside DateTime after applying the local offset.</summary>
    private static bool IsInvalidCheckInClock(DateTime timestamp, Exception? cause) =>
        timestamp.Kind == DateTimeKind.Unspecified &&
        (cause is NodaTime.SkippedTimeException or NodaTime.AmbiguousTimeException or ArgumentOutOfRangeException
            || timestamp.Year is 1 or 9999 && cause is InvalidOperationException);

    /// <summary>Uses the MVC JSON options and DTO validation after the portable key's terminal decisions.</summary>
    private static GpsLoggerLocationDto? BindBatchCapture(JsonElement capture, JsonSerializerOptions json)
    {
        if (!capture.EnumerateObject().Any(member => string.Equals(member.Name, "timestamp", StringComparison.OrdinalIgnoreCase)))
            return null;
        GpsLoggerLocationDto? dto;
        try { dto = capture.Deserialize<GpsLoggerLocationDto>(json); }
        catch (JsonException) { return null; }

        return dto != null && Validator.TryValidateObject(dto, new ValidationContext(dto), null, validateAllProperties: true)
            ? dto : null;
    }

    /// <summary>A failed commit acknowledgement is not proof of rollback. Never start the suffix on that evidence.</summary>
    private async Task<bool> TryCommitBatchCheckInAsync(IDbContextTransaction fence, CancellationToken token)
    {
        try
        {
            await fence.CommitAsync(token);
            return true;
        }
        catch (Exception failure) when (!token.IsCancellationRequested)
        {
            _logger.LogError("Check-in batch commit could not be confirmed. Failure type: {ExceptionType}", failure.GetType().Name);
            return false;
        }
    }

    /// <summary>All batch authority and portable decisions require the account deletion fence.</summary>
    private async Task<IDbContextTransaction> BeginBatchCheckInAsync(string owner, CancellationToken token) =>
        await LocationDeletionFence.BeginAsync(_dbContext, owner, token)
        ?? throw new InvalidOperationException("Batch check-ins require relational authority.");

    /// <summary>Holds the current bearer and active owner through the caller's transaction.</summary>
    private Task<bool> HasBatchAuthorityAsync(string owner, CancellationToken token) =>
        LocationMutationAuthority.RevalidateBearerAsync(HttpContext, _dbContext, owner, token);

    /// <summary>Checks disclosure authority in a fresh transaction, after all item work has ended.</summary>
    private async Task<bool> HasCurrentBatchAuthorityAsync(string owner, CancellationToken token)
    {
        await using var fence = await BeginBatchCheckInAsync(owner, token);
        return await HasBatchAuthorityAsync(owner, token);
    }

    /// <summary>A complete ordered exchange; only capacity supplies retry advice.</summary>
    private sealed record BatchReply(IReadOnlyList<BatchResult> Results,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetryAfterSeconds);

    /// <summary>One key's state, with no fields inapplicable to that state.</summary>
    private sealed record BatchResult(Guid Key, string State,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LocationId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null);
}
