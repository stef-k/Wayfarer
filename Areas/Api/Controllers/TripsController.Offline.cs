using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    private const string OfflineHeader = "X-Wayfarer-Offline-Source";
    private const string OfflineContract = "public-trip-offline-1";

    /// <summary>Opaque lifetime selector, independent of author display name and content revisions.</summary>
    private static string OfflineSource(Guid id, Guid lifetime, string owner) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"wayfarer-offline-1\n{id:D}\n{lifetime:D}\n{owner}")));

    /// <summary>Acquires a permanent read-only copy of the selected foreign public Trip.</summary>
    /// <remarks>Requires HTTPS, a single bearer and X-Wayfarer-Offline-Source from public full detail.</remarks>
    [HttpGet("{id:guid}/offline")]
    public async Task<IActionResult> GetOfflineTrip(Guid id,
        [FromServices] IDbContextFactory<ApplicationDbContext> contexts, [FromServices] IOptions<JsonOptions> json)
    {
        if (!Request.IsHttps || Request.Headers.Authorization is not [string header]
            || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || header.Length == 7
            || header[7..].Any(c => char.IsWhiteSpace(c) || c == ','))
            return OfflineError(401, "unauthorized");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var response = await AcquireOfflineAsync(id, header[7..], contexts, json.Value, budget.Token);
            budget.Token.ThrowIfCancellationRequested();
            return response;
        }
        catch (ApiTokenAdmissionException) { throw; }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception error) when (error.GetBaseException() is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
        {
            return OfflineError(409, "source_changed");
        }
        catch (Exception error)
        {
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            _logger.LogError("Offline Trip preparation failed with {ExceptionType}", error.GetType().Name);
            return OfflineError(503, "unavailable");
        }
    }

    /// <summary>Bind the original credential to a fresh context. End all locks before MVC starts transfer.</summary>
    private async Task<IActionResult> AcquireOfflineAsync(Guid id, string credential,
        IDbContextFactory<ApplicationDbContext> contexts, JsonOptions json, CancellationToken token)
    {
        var db = await contexts.CreateDbContextAsync(token);
        IDbContextTransaction? transaction = null;
        var failed = false;
        try
        {
            var resolver = IncomingApiTokenResolver.BindReadContext(HttpContext, db);
            var caller = await resolver.ResolveTokenAsync(credential, RateLimitHelper.GetClientIpAddress(HttpContext), token);
            if (caller == null || User.Identities.Any(i => i.IsAuthenticated && i.FindFirst(ClaimTypes.NameIdentifier)?.Value != caller.Id))
                return OfflineError(401, "unauthorized");
            if (id == Guid.Empty || Request.QueryString.HasValue || Request.Headers[OfflineHeader] is not [string { Length: 64 } source]
                || !source.All(char.IsAsciiHexDigitLower))
                return OfflineError(400, "invalid_request");

            transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL transaction_timeout = '30s'", token);
            return await PrepareOfflineAsync(db, resolver, caller.Id, id, source, json, token);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            if (!await DisposeReadAsync(db, transaction) && !failed)
                throw new InvalidOperationException("Offline Trip cleanup failed.");
        }
    }

    /// <summary>Follow Clone's account fences, user rows, root and exact token order. No profile recalculation.</summary>
    private async Task<IActionResult> PrepareOfflineAsync(ApplicationDbContext db, IncomingApiTokenResolver resolver,
        string subjectId, Guid tripId, string source, JsonOptions json, CancellationToken token)
    {
        var owner = await db.Trips.Where(t => t.Id == tripId).Select(t => t.UserId).SingleOrDefaultAsync(token);
        var accounts = new[] { subjectId, owner }.OfType<string>().Distinct().Order(StringComparer.Ordinal).ToArray();
        foreach (var account in accounts)
            await LocationDeletionFence.AcquireAsync(db, account, token);

        var active = await db.Users.FromSqlInterpolated($"""
            SELECT * FROM public."AspNetUsers" WHERE "Id" = ANY({accounts}) AND "IsActive" ORDER BY "Id" COLLATE "C" FOR SHARE
            """).Select(u => new { u.Id, u.DisplayName }).ToDictionaryAsync(u => u.Id, token);
        var root = await db.Trips.FromSqlInterpolated($"""
            SELECT * FROM public."Trips" WHERE "Id" = {tripId} FOR SHARE
            """).Select(t => new { t.UserId, t.TripInstanceId, t.IsPublic, t.ContributionPolicy }).SingleOrDefaultAsync(token);
        if (!active.ContainsKey(subjectId) || !await resolver.RevalidateMutationAsync(HttpContext, subjectId, token))
            return OfflineError(401, "unauthorized");
        if (root == null || owner == null || root.UserId != owner || owner == subjectId || !active.ContainsKey(owner)
            || root.TripInstanceId == Guid.Empty || OfflineSource(tripId, root.TripInstanceId, owner) != source
            || !TripReusePolicy.GrantsReuse(root.IsPublic, root.ContributionPolicy))
            return new JsonResult(new { contract = OfflineContract, subjectId, tripId, source, code = "source_unavailable" })
                { StatusCode = 404 };

        ApiTripDto trip;
        bool mediaOmitted;
        try
        {
            var graph = await TripReadGraph(db, false).AsSplitQuery().SingleAsync(t => t.Id == tripId, token);
            (trip, mediaOmitted) = OfflineTripProjection.Project(graph, db, token);
        }
        catch (Exception error) when (error is InvalidDataException or FormatException or JsonException)
        {
            return OfflineError(422, "snapshot_unavailable");
        }

        token.ThrowIfCancellationRequested();
        var author = active[owner].DisplayName ?? "";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new { contract = OfflineContract, subjectId, source, author, mediaOmitted, trip }, json.JsonSerializerOptions);

        // All eligibility rows are still locked. Confirm the transaction survived preparation before release.
        token.ThrowIfCancellationRequested();
        if (!await resolver.RevalidateMutationAsync(HttpContext, subjectId, token))
            return OfflineError(401, "unauthorized");
        return File(bytes, "application/json; charset=utf-8");
    }

    /// <summary>Only a confirmed source refusal includes an identity or contract marker.</summary>
    private static JsonResult OfflineError(int status, string code) => new(new { code }) { StatusCode = status };
}
