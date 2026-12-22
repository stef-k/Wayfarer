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
    private const int ScheduleRequestLimit = 262144;
    private static readonly JsonSerializerOptions ScheduleInput = new(PlanningCodec.Json)
    {
        PropertyNameCaseInsensitive = false
    };

    /// <summary>Revalidate one typed owner selection and return current evidence for client comparison.</summary>
    [HttpPost("planning/schedule/v1/open"), RequestSizeLimit(ScheduleRequestLimit)]
    public async Task<IActionResult> OpenSchedule([FromServices] IDbContextFactory<ApplicationDbContext> contexts,
        [FromServices] IOptions<JsonOptions> options)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (MobilePhotoProtocol.Bearer(Request) is not { } credential)
            return MobilePhotoProtocol.Error(401, "unauthorized");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var token = budget.Token;
            var (selection, error) = await ReadSelectionAsync(token);
            if (error != null) return error;
            if (selection == null || !selection.IsValid()) return MobilePhotoProtocol.Error(400, "invalid_request");
            var result = await OpenSnapshotAsync(contexts, options.Value, credential, selection, token);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (ApiTokenAdmissionException) { return MobilePhotoProtocol.Busy(HttpContext, IncomingApiTokenResolver.GetDeniedStatus(HttpContext)); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return MobilePhotoProtocol.Error(413, "request_too_large"); }
        catch (Exception ex)
        {
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            _logger.LogError("Schedule open failed with {ExceptionType}", ex.GetType().Name);
            return MobilePhotoProtocol.Error(503, "unavailable");
        }
    }

    /// <summary>Reject extra fields, duplicate keys and missing entryId, including on chunked requests.</summary>
    private async Task<(ScheduleSelection?, IActionResult?)> ReadSelectionAsync(CancellationToken token)
    {
        if (Request.QueryString.HasValue) return (null, MobilePhotoProtocol.Error(400, "invalid_request"));
        if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(Request.ContentType, out var media)
            || !string.Equals(media.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
            || media.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return (null, MobilePhotoProtocol.Error(415, "unsupported_media_type"));

        var buffer = new byte[ScheduleRequestLimit + 1];
        var length = await Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        if (length > ScheduleRequestLimit) return (null, MobilePhotoProtocol.Error(413, "request_too_large"));
        try { return (JsonSerializer.Deserialize<ScheduleSelection>(buffer.AsSpan(0, length), ScheduleInput), null); }
        catch (JsonException) { return (null, MobilePhotoProtocol.Error(400, "invalid_request")); }
    }

    /// <summary>Resolve the bearer first inside the same snapshot used for every graph and hint query.</summary>
    private async Task<IActionResult> OpenSnapshotAsync(IDbContextFactory<ApplicationDbContext> contexts,
        JsonOptions options, string credential, ScheduleSelection selection, CancellationToken token)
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
            var trip = await TripReadGraph(read, false).AsSplitQuery()
                .SingleOrDefaultAsync(t => t.Id == selection.TripId && t.UserId == owner.Id, token);
            if (trip == null) return MobilePhotoProtocol.Error(404, "destination_unavailable");
            if (trip.TripInstanceId != selection.TripInstanceId)
                return MobilePhotoProtocol.Error(409, "selection_stale");

            var dto = trip.ToFullApiDto(read, token);
            await PlanningPhotoContext.EnrichAsync(dto, trip, read, token);
            var target = selection.Resolve(trip, dto);
            if (target == null) return MobilePhotoProtocol.Error(409, "selection_stale");
            var result = new
            {
                contract = "owner-schedule-1", subjectId = owner.Id, trip.TripInstanceId,
                photoHints = MobilePhotoProtocol.Contract, trip = dto, planning = PlanningOwnerSnapshot.FromTrip(trip),
                target = JsonSerializer.SerializeToElement(target, PlanningCodec.Json)
            };
            using var buffer = new MemoryStream();
            await JsonSerializer.SerializeAsync(buffer, result, options.JsonSerializerOptions, token);
            prepared = true;
            return File(buffer.ToArray(), "application/json; charset=utf-8");
        }
        finally
        {
            if (!await DisposeReadAsync(read, transaction) && prepared)
                throw new InvalidOperationException("Schedule snapshot cleanup failed.");
        }
    }
}
