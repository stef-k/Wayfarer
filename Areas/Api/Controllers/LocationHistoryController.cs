using System.Data;
using System.Security.Claims;
using Wayfarer.Services.LocationMutations;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Util;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Middleware;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Active-owner bearer personal history. No provider dependencies, ingestion or read-time repair.</summary>
[ApiController]
[Area("Api")]
[Route("api/location/history")]
public sealed class LocationHistoryController(ApplicationDbContext db, IDataProtectionProvider protection,
    IOptions<JsonOptions> jsonOptions) : ControllerBase
{
    // Separate process pools: selected detail never waits for a list or overview permit.
    internal static ApiWorkAdmission Collections => ApiWorkAdmission.HistoryCollections;
    internal static ApiWorkAdmission Details { get; } = new(16, 4);

    /// <summary>Returns an unsampled bounded page, or an independently paged conservative candidate inspection.</summary>
    [HttpGet]
    public Task<IActionResult> History(CancellationToken token) => ReadAsync(false, null, token);

    /// <summary>Aggregates all definite matches independently of chronology, retaining every occupied cell.</summary>
    [HttpGet("overview")]
    public Task<IActionResult> Overview(CancellationToken token) => ReadAsync(true, null, token);

    /// <summary>Returns complete stored owner detail, independently of browsing filters and preparation gates.</summary>
    [HttpGet("{locationId:int}")]
    public Task<IActionResult> Detail(int locationId, CancellationToken token) => ReadAsync(false, locationId, token);

    /// <summary>Authorizes at request time, then owns bounded snapshot evaluation through buffered serialization.</summary>
    private async Task<IActionResult> ReadAsync(bool overview, int? id, CancellationToken disconnect)
    {
        Response.OnStarting(() => { Response.Headers.CacheControl = "no-store"; return Task.CompletedTask; });
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(disconnect);
        // The collection ceiling is protective; the sub-second performance target is qualified separately.
        var duration = id == null ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(30);
        var clock = Stopwatch.StartNew();
        budget.CancelAfter(duration);
        var token = budget.Token;
        try
        {
            return await AuthorizedReadAsync(overview, id, duration, clock, token);
        }
        catch (HistoryQualificationException)
        { return StatusCode(503, new { code = "historyQualificationRequired", message = "History environment qualification is required; rebuilding cannot qualify it." }); }
        catch (HistoryRequestException failure)
        { return StatusCode(failure.Status, new { code = failure.Code, message = Message(failure.Code) }); }
        catch (OperationCanceledException) when (disconnect.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        { return StatusCode(503, new { code = "historyBudgetExceeded", message = "History read budget exceeded." }); }
        catch (PostgresException failure) when (failure.SqlState is "57014" or "25P04" or "53200" or "53400")
        { return StatusCode(503, new { code = "historyBudgetExceeded", message = "History read budget exceeded." }); }
        catch (NpgsqlException failure) when (failure.IsTransient)
        { return StatusCode(503, new { code = "historyStoreUnavailable", message = "History store is temporarily unavailable." }); }
    }

    /// <summary>Keep admission, selection and disclosure inside the original history deadline.</summary>
    private async Task<IActionResult> AuthorizedReadAsync(bool overview, int? id, TimeSpan duration, Stopwatch clock,
        CancellationToken token)
    {
        var photos = id != null && Request.Headers.ContainsKey(MobilePhotoProtocol.Context);
        if (photos)
        {
            BrowserResponsePolicyMiddleware.RequirePrivateResponse(HttpContext);
            if (Request.Headers[MobilePhotoProtocol.Context] is not ["1"]) return ProtectedStatus(400);
        }
        var user = await ResolveOwnerAsync(id != null, photos, token);
        if (user is not { IsActive: true }) return ProtectedStatus(401);
        if (photos && !await MobilePhotoProtocol.HasUserRoleAsync(db, user.Id, token)) return ProtectedStatus(403);
        if (id is int location && await AbsenceAsync(location, user.Id, photos, token) is { } absence)
            return absence;
        using var permit = (id == null ? Collections : Details).TryAcquire(user.Id, out var status);
        if (permit == null)
        {
            Response.Headers.RetryAfter = "5";
            throw new HistoryRequestException(status == 429 ? "historyOwnerAdmissionExceeded" : "historyAdmissionUnavailable", status);
        }
        var query = id == null ? HistoryQuery.Parse(Request.Query, overview, db.HistoryEnvironment) : null;
        var zone = id != null ? HistoryQuery.DetailZone(Request.Query) : query!.Zone;
        var result = await ReadSnapshotAsync(user.Id, overview, id, query, zone, duration - clock.Elapsed, photos, token);
        if (photos)
        {
            // Leave repeatable read before observing any withdrawals during snapshot preparation.
            IncomingApiTokenResolver.ForRequest(HttpContext, db).Reset();
            if ((await ResolveOwnerAsync(true, true, token))?.Id != user.Id) return ProtectedStatus(401);
            if (!await MobilePhotoProtocol.HasUserRoleAsync(db, user.Id, token)) return ProtectedStatus(403);
        }
        return result;
    }

    /// <summary>Preserve keyless deletion evidence under its own fence, using only the selected credential.</summary>
    private async Task<IActionResult?> AbsenceAsync(int id, string owner, bool photos, CancellationToken token)
    {
        if (!Request.Headers.TryGetValue("X-Location-Base", out var value)) return null;
        var proof = LocationMutationBase.Read(protection, value, owner, id);
        if (proof is not { Uuid: null }) return null;
        await using var fence = await LocationDeletionFence.BeginAsync(db, owner, token);
        var authorized = photos ? await LocationMutationAuthority.RevalidateBearerAsync(HttpContext, db, owner, token)
            : await LocationMutationAuthority.RevalidateAsync(HttpContext, db, owner, token);
        if (!authorized || await db.Locations.AnyAsync(row => row.Id == id, token)) return null;
        return StatusCode(404, new { contract = "location-target-absence-1", subjectId = owner, locationId = id,
            uuid = (Guid?)null, baseId = proof.BaseId, state = "absent", observedAtUtc = await LocationMutationService.NowAsync(db, token) });
    }

    /// <summary>Preserve legacy cookie priority and token parsing outside explicitly requested photo context.</summary>
    private async Task<ApplicationUser?> ResolveOwnerAsync(bool detail, bool photos, CancellationToken token)
    {
        var owner = User.Identity?.IsAuthenticated == true ? User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
        if (detail && !photos && ActiveAccountCookie.HasCookieAuthority(HttpContext))
            return await db.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == owner && row.IsActive, token);

        string credential;
        if (photos)
        {
            if (!Request.IsHttps || MobilePhotoProtocol.Bearer(Request) is not { } bearer) return null;
            credential = bearer;
        }
        else
        {
            var values = Request.Headers.Authorization;
            if (values.Count != 1 || !AuthenticationHeaderValue.TryParse(values[0], out var authorization)
                || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(authorization.Parameter) || authorization.Parameter.Any(char.IsWhiteSpace)) return null;
            credential = authorization.Parameter;
        }
        var user = await IncomingApiTokenResolver.ForRequest(HttpContext, db)
            .ResolveTokenAsync(credential, RateLimitHelper.GetClientIpAddress(HttpContext), token);
        return photos && ActiveAccountCookie.HasCookieAuthority(HttpContext) && owner != user?.Id ? null : user;
    }

    /// <summary>Buffer a complete snapshot before transfer; cleanup preserves primary failures and has its own short bound.</summary>
    private async Task<IActionResult> ReadSnapshotAsync(string owner, bool overview, int? id, HistoryQuery? query,
        NodaTime.DateTimeZone zone, TimeSpan remaining, bool photos, CancellationToken token)
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var failed = false;
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", token);
            var remainingMs = Math.Max(1, (int)remaining.TotalMilliseconds);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('statement_timeout', {remainingMs.ToString(System.Globalization.CultureInfo.InvariantCulture)}, true)", token);
            object? result;
            if (id != null) result = await HistoryDetail.ReadAsync(db, owner, id.Value, zone, token, protection, photos);
            else
            {
                var reads = new HistoryReadService(db, new HistoryCursor(protection));
                await reads.PrepareQueryAsync(owner, query!, token);
                result = overview ? await reads.OverviewAsync(owner, query!, token) : await reads.PageAsync(owner, query!, token);
            }
            token.ThrowIfCancellationRequested();
            if (result == null) return ProtectedStatus(404);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(result, jsonOptions.Value.JsonSerializerOptions);
            token.ThrowIfCancellationRequested();
            return File(bytes, "application/json; charset=utf-8");
        }
        catch { failed = true; throw; }
        finally { await HistoryReadSnapshot.EndAsync(transaction, failed); }
    }

    /// <summary>Leave protected empty errors to the existing API middleware instead of MVC ProblemDetails.</summary>
    private IActionResult ProtectedStatus(int status)
    {
        Response.StatusCode = status;
        return new EmptyResult();
    }

    /// <summary>Messages are fixed and contain no private filter, identifier, SQL or credential content.</summary>
    private static string Message(string code) => code switch
    {
        "historyPreparationRequired" => "History preparation is required for this operation.",
        "continuationInvalid" => "Invalid continuation.",
        "activityInvalid" => "Invalid activity selection.",
        "historyOwnerAdmissionExceeded" => "Owner history read capacity exceeded.",
        "historyAdmissionUnavailable" => "History read capacity is temporarily unavailable.",
        _ => "Invalid history parameters."
    };
}
