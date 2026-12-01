using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Areas.Api.Controllers;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.User.Controllers;

/// <summary>Read-only recovery for the submitting account under its current cookie, independent of role.</summary>
[Area("User"), Authorize(AuthenticationSchemes = "Identity.Application")]
public sealed class TripSaveRecoveryController(ApplicationDbContext db) : Controller
{
    /// <summary>Admits the current account and locked security stamp before rendering any recovery controls.</summary>
    [HttpGet("/User/Trip/SaveRecovery"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        var account = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (account == null) return Unauthorized();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        try
        {
            await TripMetadataOperations.RequireActiveAsync(db, account, TripMetadataReceiptRoutes.CookieCredential(HttpContext), token);
        }
        catch (TripMetadataMutationRejected refusal) { return StatusCode(refusal.Status); }
        return View("~/Areas/User/Views/Trip/SaveRecovery.cshtml");
    }
}
