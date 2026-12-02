using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Util;
using Location = Wayfarer.Models.Location;

namespace Wayfarer.Areas.Api.Controllers;

public partial class LocationController
{
    /// <summary>
    ///     Manual check-in endpoint for user-initiated location logging.
    ///     This endpoint bypasses time/distance thresholds but bounds active work
    ///     across manual and queued check-ins and background location uploads.
    /// </summary>
    /// <param name="dto">Location data for the check-in</param>
    /// <returns>Check-in result with success status and optional message</returns>
    [HttpPost]
    [Route("/api/location/check-in")]
    public async Task<IActionResult> CheckIn([FromBody] GpsLoggerLocationDto dto)
    {
        var requestId = Guid.NewGuid();
        // Request-supplied location values must never enter routine diagnostics.

        var user = GetUserFromToken();
        if (user == null)
            return Unauthorized("Invalid or missing API token.");

        using (_logger.BeginScope(
                   new Dictionary<string, object>
                       { ["RequestId"] = requestId, ["UserId"] = user.Id, ["RequestType"] = "CHECK_IN" }))
        {
            _logger.LogInformation("Received check-in request.");

            // Idempotency short-circuit to return prior success before admission/validation.
            Guid? idempotencyKey = null;
            var idempotencyKeyHeader = Request.Headers[IdempotencyKeyHeaderName].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(idempotencyKeyHeader))
            {
                if (!Guid.TryParse(idempotencyKeyHeader, out var parsedKey))
                {
                    _logger.LogWarning("Invalid Idempotency-Key header for check-in. UserId: {UserId}", user.Id);
                    return BadRequest("Invalid Idempotency-Key header.");
                }

                idempotencyKey = parsedKey;
                try
                {
                    if (await ApiLocationCreation.FindKeyedWinnerAsync(_dbContext, user.Id, parsedKey, HttpContext.RequestAborted)
                        is { } existingLocation)
                    {
                        _logger.LogDebug("Check-in idempotency hit. UserId: {UserId}", user.Id);
                        return CheckInSuccess(existingLocation);
                    }
                }
                catch (LocationDeletedException) { return DeletedLocationResult(); }
            }

            // Persisted replays bypass admission; new work holds the permit through immediate post-write work.
            using var permit = _ingestionAdmission.TryAcquire(user.Id, out var admissionStatus);
            if (permit == null)
            {
                if (await LocationDeletionFence.IsDeletedAsync(_dbContext, user.Id, idempotencyKey, HttpContext.RequestAborted))
                    return DeletedLocationResult();
                Response.Headers.RetryAfter = "12";
                return StatusCode(admissionStatus, new { Message = "Location ingestion capacity exceeded." });
            }

            if (ValidateCheckIn(dto, user.Id, out var latitude, out var longitude) is { } error)
                return BadRequest(error);

            (DateTime Utc, string Zone) clock;
            try
            {
                clock = CheckInClock(dto, latitude, longitude);
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to convert local time to UTC for user {UserId} Failure type: {ExceptionType}", user.Id, ex.GetType().Name);
                return StatusCode(500, "Failed to process timestamp and timezone for check-in.");
            }

            var location = await MapCheckInAsync(user.Id, idempotencyKey, dto, latitude, longitude, clock,
                HttpContext.RequestAborted);

            return await PersistIndividualCheckInAsync(user, location);
        }
    }

    /// <summary>Translates single-route persistence and replay outcomes into its legacy HTTP shape.</summary>
    private async Task<IActionResult> PersistIndividualCheckInAsync(ApplicationUser user, Location location)
    {
        var idempotencyKey = location.IdempotencyKey;
        try
        {
            // Keyed creates commit their winner before optional provider admission/contact.
            var persisted = await ApiLocationCreation.PersistAsync(
                _dbContext, _reverseGeocodingService, location, HttpContext.RequestAborted);
            location = persisted.Location;
            if (!persisted.Created) return CheckInSuccess(location);

            _logger.LogInformation("Check-in location saved with ID {LocationId}", location.Id);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (LocationDeletedException) { return DeletedLocationResult(); }
        catch (DbUpdateException ex) when (idempotencyKey.HasValue)
        {
            try
            {
                if (await ApiLocationCreation.FindKeyedWinnerAsync(_dbContext, user.Id, idempotencyKey.Value,
                        HttpContext.RequestAborted) is { } existingLocation)
                {
                    _logger.LogInformation("Check-in idempotency conflict resolved. UserId: {UserId} Failure type: {ExceptionType}",
                        user.Id, ex.GetType().Name);
                    return CheckInSuccess(existingLocation);
                }
            }
            catch (LocationDeletedException) { return DeletedLocationResult(); }

            _logger.LogError("Failed to save check-in location for user. Failure type: {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, "Internal server error while saving check-in location.");
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to save check-in location for user. Failure type: {ExceptionType}", ex.GetType().Name);
            return StatusCode(500, "Internal server error while saving check-in location.");
        }

        if (!await CompleteCheckInAsync(user, location)) return DeletedLocationResult();

        return CheckInSuccess(location);
    }

    /// <summary>Validates new work after portable key classification, without changing replay eligibility.</summary>
    private string? ValidateCheckIn(GpsLoggerLocationDto? dto, string owner, out double latitude, out double longitude)
    {
        latitude = dto?.Latitude ?? 0;
        longitude = dto?.Longitude ?? 0;
        if (dto?.Latitude == null || dto.Longitude == null)
        {
            _logger.LogWarning("Invalid check-in location data received.");
            return "Both latitude and longitude are required.";
        }
        if (!dto.HasFiniteMeasurements()) return "Accuracy, altitude, speed and bearing must be finite when supplied.";
        if (!double.IsFinite(latitude) || !double.IsFinite(longitude) ||
            latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            _logger.LogWarning("Out-of-range coordinates for user {UserId}", owner);
            return "Latitude and longitude must be finite and within [-90,90] and [-180,180].";
        }
        return null;
    }

    /// <summary>Resolves effective capture time and coordinate display zone independently.</summary>
    private static (DateTime Utc, string Zone) CheckInClock(GpsLoggerLocationDto dto, double latitude, double longitude)
    {
        var zone = CoordinateTimeZoneConverter.GetTimeZoneIdFromCoordinates(latitude, longitude);
        return (CaptureTimestampUtc(dto, latitude, longitude), zone);
    }

    /// <summary>Maps the original capture identically for individual and batch check-ins.</summary>
    private async Task<Location> MapCheckInAsync(string owner, Guid? idempotencyKey, GpsLoggerLocationDto dto,
        double latitude, double longitude, (DateTime Utc, string Zone) clock, CancellationToken token) =>
        new Location
        {
            UserId = owner,
            Timestamp = DateTime.UtcNow, // Server timestamp (same as log-location)
            LocalTimestamp = clock.Utc, // Client timestamp converted to UTC (same as log-location)
            IdempotencyKey = idempotencyKey,
            TimeZoneId = clock.Zone,
            Coordinates = new Point(longitude, latitude) { SRID = 4326 },
            OriginalLocalTimestamp = dto.OriginalLocalTimestamp,
            OriginalTimeZoneId = dto.OriginalTimeZoneId,
            OriginalUtcOffsetSeconds = dto.OriginalUtcOffsetSeconds,
            SubmittedAtUtc = dto.SubmittedAtUtc,
            CoordinateOrigin = dto.CoordinateOrigin,
            ObservedAtUtc = dto.ObservedAtUtc?.ToUniversalTime(),
            ObservedAgeAtEventMs = dto.ObservedAgeAtEventMs,
            Accuracy = dto.Accuracy,
            Altitude = dto.Altitude,
            Speed = dto.Speed,
            LocationType = dto.LocationType ?? "Manual", // Default to Manual for check-ins
            Notes = RichNotes.Normalize(dto.Notes),
            ActivityTypeId = await new ActivityCatalog(_dbContext).ResolveWriteIdAsync(dto.ActivityTypeId, token),

            // Metadata fields
            Source = dto.Source ?? "api-checkin",
            IsUserInvoked = dto.IsUserInvoked ?? true, // Default true for check-ins
            Provider = dto.Provider,
            Bearing = dto.Bearing,
            AppVersion = dto.AppVersion,
            AppBuild = dto.AppBuild,
            DeviceModel = dto.DeviceModel,
            OsVersion = dto.OsVersion,
            BatteryLevel = dto.BatteryLevel,
            IsCharging = dto.IsCharging
        };

    /// <summary>History is already committed before granting any live effects for a winning check-in.</summary>
    private Task<bool> CompleteCheckInAsync(ApplicationUser user, Location location)
    {
        var window = _settingsService.GetSettings()?.LocationTimeThresholdMinutes ?? DefaultLocationTimeThresholdMinutes;
        return CompleteObservationAsync(user, location, LocationPresence.CheckInObservation(location, window),
            window, processVisit: true);
    }

    /// <summary>Preserves the individual check-in's full Location response.</summary>
    private OkObjectResult CheckInSuccess(Location location) =>
        Ok(new { Message = "Check-in logged successfully", Location = location.ForPublication() });
}
