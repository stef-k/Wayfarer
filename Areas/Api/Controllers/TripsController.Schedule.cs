using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Planning;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    // Match the existing private Planning request ceiling and full-reader preparation deadline.
    private const int PlanningRequestLimit = 262144;
    private static readonly JsonSerializerOptions ScheduleInput = new(PlanningCodec.Json)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    /// <summary>Revalidate one typed owner selection and return current evidence for client comparison.</summary>
    [HttpPost("planning/schedule/v1/open"), RequestSizeLimit(PlanningRequestLimit)]
    public Task<IActionResult> OpenSchedule([FromServices] IDbContextFactory<ApplicationDbContext> contexts,
        [FromServices] IOptions<JsonOptions> options) =>
        ScheduleReadAsync<ScheduleSelection>(contexts, (db, subject, selection, token) =>
            OpenSnapshotAsync(db, subject, options.Value, selection, token));

    /// <summary>Retrieve one ordinary private owner calendar page.</summary>
    [HttpPost("planning/schedule/v1"), RequestSizeLimit(PlanningRequestLimit)]
    public Task<IActionResult> QuerySchedule([FromServices] IDbContextFactory<ApplicationDbContext> contexts) =>
        ScheduleReadAsync<ScheduleRange>(contexts, async (db, subject, range, token) =>
            File(await ScheduleCalendar.ReadAsync(db, subject, range, token), "application/json; charset=utf-8"));

    /// <summary>Both operations share strict input, admission and preparation limits.</summary>
    private async Task<IActionResult> ScheduleReadAsync<T>(IDbContextFactory<ApplicationDbContext> contexts,
        Func<ApplicationDbContext, string, T, CancellationToken, Task<IActionResult>> prepare) where T : class
    {
        Response.Headers.CacheControl = "private, no-store";
        if (MobilePhotoProtocol.Bearer(Request) is not { } credential)
            return MobilePhotoProtocol.Error(401, "unauthorized");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var token = budget.Token;
            var (selection, error) = await ReadPlanningBodyAsync<T>(ScheduleInput, "invalid_request", token);
            if (error != null) return error;
            if (selection == null || selection is ScheduleSelection key && !key.IsValid()
                || selection is ScheduleRange range && !range.IsValid()) return MobilePhotoProtocol.Error(400, "invalid_request");
            var result = await ScheduleSnapshotAsync(contexts, credential,
                (db, subject) => prepare(db, subject, selection, token), token);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (ApiTokenAdmissionException) { return MobilePhotoProtocol.Busy(HttpContext, IncomingApiTokenResolver.GetDeniedStatus(HttpContext)); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return MobilePhotoProtocol.Error(413, "request_too_large"); }
        catch (Exception ex)
        {
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            _logger.LogError("Schedule read failed with {ExceptionType}", ex.GetType().Name);
            return MobilePhotoProtocol.Error(503, "unavailable");
        }
    }

    /// <summary>Reject extra fields, duplicate keys and oversized bodies, including on chunked requests.</summary>
    private async Task<(T?, IActionResult?)> ReadPlanningBodyAsync<T>(JsonSerializerOptions options,
        string invalid, CancellationToken token) where T : class
    {
        if (Request.QueryString.HasValue) return (null, MobilePhotoProtocol.Error(400, invalid));
        if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(Request.ContentType, out var media)
            || !string.Equals(media.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
            || media.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return (null, MobilePhotoProtocol.Error(415, "unsupported_media_type"));

        var buffer = new byte[PlanningRequestLimit + 1];
        var length = await Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        if (length > PlanningRequestLimit) return (null, MobilePhotoProtocol.Error(413, "request_too_large"));
        try { return (JsonSerializer.Deserialize<T>(buffer.AsSpan(0, length), options), null); }
        catch (JsonException) { return (null, MobilePhotoProtocol.Error(400, invalid)); }
    }

    /// <summary>Resolve the bearer first inside the same snapshot used for every graph and hint query.</summary>
    private async Task<IActionResult> ScheduleSnapshotAsync(IDbContextFactory<ApplicationDbContext> contexts, string credential,
        Func<ApplicationDbContext, string, Task<IActionResult>> prepare, CancellationToken token)
    {
        ApplicationDbContext? read = null;
        IDbContextTransaction? transaction = null;
        var prepared = false;
        try
        {
            read = await contexts.CreateDbContextAsync(token);
            transaction = await read.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            await read.Database.ExecuteSqlRawAsync(
                "SET TRANSACTION READ ONLY; SET LOCAL transaction_timeout = '30s'", token);
            var resolver = IncomingApiTokenResolver.BindReadContext(HttpContext, read);
            var owner = await resolver.ResolveTokenAsync(credential, RateLimitHelper.GetClientIpAddress(HttpContext), token);
            if (owner == null) return MobilePhotoProtocol.Error(401, "unauthorized");
            var result = await prepare(read, owner.Id);
            prepared = true;
            return result;
        }
        finally
        {
            if (!await DisposeReadAsync(read, transaction) && prepared)
                throw new InvalidOperationException("Schedule snapshot cleanup failed.");
        }
    }

    /// <summary>Prepare one complete owner graph and selected comparison inside the admitted snapshot.</summary>
    private async Task<IActionResult> OpenSnapshotAsync(ApplicationDbContext read, string subject, JsonOptions options,
        ScheduleSelection selection, CancellationToken token)
    {
        var trip = await TripReadGraph(read, false).AsSplitQuery()
            .SingleOrDefaultAsync(t => t.Id == selection.TripId && t.UserId == subject, token);
        if (trip == null) return MobilePhotoProtocol.Error(404, "destination_unavailable");
        if (trip.TripInstanceId != selection.TripInstanceId)
            return MobilePhotoProtocol.Error(409, "selection_stale");

        var dto = trip.ToFullApiDto(read, token);
        await PlanningPhotoContext.EnrichAsync(dto, trip, read, token);
        var target = selection.Resolve(trip, dto);
        if (target == null) return MobilePhotoProtocol.Error(409, "selection_stale");
        var result = new
        {
            contract = "owner-schedule-1", subjectId = subject, trip.TripInstanceId,
            photoHints = MobilePhotoProtocol.Contract, trip = dto, planning = PlanningOwnerSnapshot.FromTrip(trip),
            target = JsonSerializer.SerializeToElement(target, PlanningCodec.Json)
        };
        using var buffer = new MemoryStream();
        await JsonSerializer.SerializeAsync(buffer, result, options.JsonSerializerOptions, token);
        return File(buffer.ToArray(), "application/json; charset=utf-8");
    }
}
