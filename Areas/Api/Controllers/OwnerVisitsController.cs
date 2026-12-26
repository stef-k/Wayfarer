using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Private saved history and current Progress. Cookies cannot establish the owner or redirect a denied bearer.</summary>
[Area("Api"), Route("api/mobile/visits/v1"), AllowAnonymous]
public sealed class OwnerVisitsController(ApplicationDbContext db) : ControllerBase
{
    internal const int RequestLimit = 262144;

    /// <summary>Return one ordered page without changing the recent event window.</summary>
    [HttpPost("history"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> History() => ReadAsync<VisitHistory>(new OwnerVisitReader(db).HistoryAsync);

    /// <summary>Resolve one saved stay independently of filters or current Trip membership.</summary>
    [HttpPost("open"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Open() => ReadAsync<VisitSelection>(new OwnerVisitReader(db).OpenAsync);

    /// <summary>Count surviving stays against the exact current owned Trip.</summary>
    [HttpPost("progress"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Progress() => ReadAsync<VisitProgress>(new OwnerVisitReader(db).ProgressAsync);

    /// <summary>Even refusals identify the supported contract for older-server detection.</summary>
    internal static JsonResult Error(int status, string code) =>
        new(new { contract = OwnerVisitReader.Contract, code }) { StatusCode = status };

    /// <summary>One read statement owns the data snapshot. Both final authority queries run after it ends.</summary>
    private async Task<IActionResult> ReadAsync<T>(Func<string, T, CancellationToken, Task<byte[]?>> prepare)
        where T : OwnerVisitRequest
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Request.IsHttps || MobilePhotoProtocol.Bearer(Request) is not { } credential)
            return Error(401, "unauthorized");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = budget.Token;
        try
        {
            var resolver = IncomingApiTokenResolver.ForRequest(HttpContext, db);
            var ip = RateLimitHelper.GetClientIpAddress(HttpContext);
            var owner = await resolver.ResolveTokenAsync(credential, ip, ct);
            if (owner == null || User.Identities.Any(i => i.IsAuthenticated && i.FindFirst(ClaimTypes.NameIdentifier)?.Value != owner.Id))
                return Error(401, "unauthorized");
            if (!await MobilePhotoProtocol.HasUserRoleAsync(db, owner.Id, ct)) return Error(403, "forbidden");

            var (input, failure) = await InputAsync<T>(ct);
            if (input == null) return failure ?? Error(400, "invalid_request");
            var bytes = await prepare(owner.Id, input, ct);
            ct.ThrowIfCancellationRequested();

            resolver.Reset();
            if ((await resolver.ResolveTokenAsync(credential, ip, ct))?.Id != owner.Id) return Error(401, "unauthorized");
            if (!await MobilePhotoProtocol.HasUserRoleAsync(db, owner.Id, ct)) return Error(403, "forbidden");
            ct.ThrowIfCancellationRequested();
            return bytes == null ? Error(404, "target_unavailable") : File(bytes, "application/json; charset=utf-8");
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (ApiTokenAdmissionException)
        {
            Response.Headers.RetryAfter = "5";
            return Error(IncomingApiTokenResolver.GetDeniedStatus(HttpContext), "busy");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Error(413, "request_too_large"); }
        catch (Exception)
        {
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            return Error(503, "unavailable");
        }
    }

    /// <summary>Enforce the Schedule ceiling even for chunked bodies and hosts without a length feature.</summary>
    private async Task<(T?, JsonResult?)> InputAsync<T>(CancellationToken ct) where T : OwnerVisitRequest
    {
        if (Request.QueryString.HasValue) return (null, Error(400, "invalid_request"));
        if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var type)
            || !string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
            || type.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return (null, Error(415, "unsupported_media_type"));

        var buffer = new byte[RequestLimit + 1];
        var length = await Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (length > RequestLimit) return (null, Error(413, "request_too_large"));
        return (OwnerVisitRequest.Parse<T>(buffer.AsMemory(0, length)), null);
    }
}
