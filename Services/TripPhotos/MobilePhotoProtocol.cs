using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Util;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Strict bearer boundary shared by opted-in owner context and mobile photo reads.</summary>
internal static class MobilePhotoProtocol
{
    internal const string Contract = "owner-photos-1";
    internal const string Context = "X-Wayfarer-Photo-Context";
    internal const string Check = "X-Wayfarer-Photo-Check";
    internal static readonly ApiWorkAdmission Previews = new(12, 4);

    /// <summary>Bound the entire response, including the continuation, before final account revalidation.</summary>
    internal static IActionResult Page(string subjectId, object target, object items, string? next)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { contract = Contract, subjectId, target, items, next },
            JsonSerializerOptions.Web);
        if (bytes.Length > 160 * 1024) return Error(503, "unavailable");
        return new FileContentResult(bytes, "application/json");
    }

    /// <summary>Single-code errors never carry identities, diagnostics or upstream content.</summary>
    internal static JsonResult Error(int status, string code) => new(new { code }) { StatusCode = status };

    /// <summary>Refreshes the original token from storage after all waits, including before a retirement verdict.</summary>
    internal static async Task<IActionResult> RunAsync(HttpContext http, ApplicationDbContext db, int seconds,
        Func<string, CancellationToken, Task<IActionResult>> prepare, bool planning = false, bool preview = false, bool requireUser = false)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (planning)
        {
            http.Response.Headers[Context] = "1";
            http.Response.Headers["X-Wayfarer-Photo-Contract"] = Contract;
            if (http.Request.Headers[Context] is not ["1"]) return Error(400, "invalid_request");
        }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        var ct = budget.Token;
        try
        {
            if (!http.Request.IsHttps || Bearer(http.Request) is not { } credential) return Error(401, "unauthorized");
            var resolver = IncomingApiTokenResolver.ForRequest(http, db);
            var ip = RateLimitHelper.GetClientIpAddress(http);
            var account = await resolver.ResolveTokenAsync(credential, ip, ct);
            if (account == null || (planning || requireUser) && http.User.Identity?.IsAuthenticated == true &&
                http.User.FindFirstValue(ClaimTypes.NameIdentifier) != account.Id) return Error(401, "unauthorized");
            if (!preview && http.Request.Headers.ContainsKey(Check) || !planning && http.Request.QueryString.HasValue)
                return Error(400, "invalid_request");

            async Task<bool> CurrentAsync()
            {
                resolver.Reset();
                var current = await resolver.ResolveTokenAsync(credential, ip, ct);
                ct.ThrowIfCancellationRequested();
                return current?.Id == account.Id;
            }

            if (requireUser && !await HasUserRoleAsync(db, account.Id, ct)) return Error(403, "forbidden");
            var status = 0;
            using var permit = preview ? Previews.TryAcquire(account.Id, out status) : null;
            if (preview && permit == null) return Busy(http, status);
            var result = await prepare(account.Id, ct);
            if (result is MobilePreview buffered) return await buffered.ReleaseAsync(http, CurrentAsync);
            if (!await CurrentAsync()) return Error(401, "unauthorized");
            if (requireUser || result is MobileUserPage)
            {
                if (!await HasUserRoleAsync(db, account.Id, ct)) return Error(403, "forbidden");
                ct.ThrowIfCancellationRequested();
                if (result is MobileUserPage page) return page.Release();
            }
            return result;
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { throw; }
        catch (ApiTokenAdmissionException) { return Busy(http, IncomingApiTokenResolver.GetDeniedStatus(http)); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return Error(413, "request_too_large"); }
        catch (Exception)
        {
            http.RequestAborted.ThrowIfCancellationRequested();
            return Error(503, "unavailable");
        }
    }

    /// <summary>Reject combined, repeated and loose legacy token syntax before invoking lookup.</summary>
    internal static string? Bearer(HttpRequest request)
    {
        if (request.Headers.Authorization is not [string value] ||
            !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = value[7..];
        return token.Length is > 0 and <= 4096 && !token.Any(c => c is ',' or <= ' ' or > '~') ? token : null;
    }

    /// <summary>Only current database membership confers Timeline rights, independently of cookie claims.</summary>
    internal static Task<bool> HasUserRoleAsync(ApplicationDbContext db, string subject, CancellationToken ct) =>
        (from link in db.UserRoles join role in db.Roles on link.RoleId equals role.Id
         where link.UserId == subject && role.Name == "User" select link).AnyAsync(ct);

    /// <summary>Keep the resolver and preview capacity envelopes identical.</summary>
    internal static JsonResult Busy(HttpContext http, int status)
    {
        http.Response.Headers.RetryAfter = "5";
        return Error(status, "busy");
    }
}

/// <summary>Hold role-restricted pages through the fresh token read and include all waits in cursor expiry.</summary>
internal sealed class MobileUserPage(IActionResult page, DateTimeOffset? cursorExpiry, TimeProvider clock) : ActionResult
{
    /// <summary>A continuation cannot outlive its original deadline, even when the new page is empty.</summary>
    internal IActionResult Release() => clock.GetUtcNow() >= cursorExpiry
        ? MobilePhotoProtocol.Error(409, "refresh_required") : page;
}
