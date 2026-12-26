using Wayfarer.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Npgsql;
using Wayfarer.Localization;
using Wayfarer.Models;
using Wayfarer.Models.ViewModels;

namespace Wayfarer.Areas.User.Controllers;

/// <summary>
/// Controller for managing user's place visit events (RUD operations).
/// Allows users to view, edit, and delete their visit history.
/// </summary>
[Area("User")]
[Authorize(Roles = "User")]
public class VisitController : BaseController
{
    private readonly WebMessages _text;

    /// <summary>Uses the active Web locale for validation feedback.</summary>
    public VisitController(ILogger<BaseController> logger, ApplicationDbContext dbContext, WebMessages text)
        : base(logger, dbContext)
    {
        _text = text;
    }

    /// <summary>
    /// Displays all user visits in a paginated table format.
    /// </summary>
    [HttpGet]
    public IActionResult Index()
    {
        SetPageTitle("Visit History");
        return View();
    }

    /// <summary>
    /// Displays the edit form for a specific visit.
    /// </summary>
    /// <param name="id">The visit ID to edit.</param>
    /// <param name="returnUrl">Optional return URL after save.</param>
    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, string? returnUrl = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null) return Unauthorized();

        var visit = await _dbContext.PlaceVisitEvents
            .Include(v => v.Place)
            .ThenInclude(p => p!.Region)
            .ThenInclude(r => r!.Trip)
            .FirstOrDefaultAsync(v => v.Id == id && v.UserId == userId);

        if (visit == null)
        {
            SetAlert("Visit not found.", "danger", "Visits.NotFound");
            return RedirectToAction("Index");
        }

        var viewModel = new VisitEditViewModel
        {
            Id = visit.Id,
            PlaceNameSnapshot = visit.PlaceNameSnapshot,
            TripNameSnapshot = visit.TripNameSnapshot,
            RegionNameSnapshot = visit.RegionNameSnapshot,
            TripId = visit.TripIdSnapshot,
            PlaceId = visit.PlaceId,
            ArrivedAtUtc = visit.ArrivedAtUtc,
            EndedAtUtc = visit.EndedAtUtc,
            LastSeenAtUtc = visit.LastSeenAtUtc,
            Latitude = visit.PlaceLocationSnapshot?.Y ?? 0,
            Longitude = visit.PlaceLocationSnapshot?.X ?? 0,
            IconNameSnapshot = visit.IconNameSnapshot,
            MarkerColorSnapshot = visit.MarkerColorSnapshot,
            NotesHtml = RichNotes.Normalize(visit.NotesHtml),
            ReturnUrl = GetSafeReturnUrl(returnUrl)
        };

        await PopulateDropdowns(viewModel);
        SetPageTitle($"Edit Visit - {visit.PlaceNameSnapshot}");
        return View(viewModel);
    }

    /// <summary>
    /// Saves changes to a visit.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(VisitEditViewModel model, string? saveAction)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null) return Unauthorized();

        if (!ModelState.IsValid)
            return await RedisplayAsync(model);

        // Lock only the submitted owner's row through validation and save. If closure won the race,
        // EF must see its precise departure so a blank submission actually writes NULL.
        await using var transaction = _dbContext.Database.IsNpgsql()
            ? await _dbContext.Database.BeginTransactionAsync() : null;
        var visit = transaction == null
            ? await _dbContext.PlaceVisitEvents.SingleOrDefaultAsync(v => v.Id == model.Id && v.UserId == userId)
            : await _dbContext.PlaceVisitEvents.FromSqlInterpolated($"""
                SELECT * FROM public."PlaceVisitEvents" WHERE "Id" = {model.Id} AND "UserId" = {userId} FOR UPDATE
                """).SingleOrDefaultAsync();

        if (visit == null)
        {
            SetAlert("Visit not found or you don't have permission to edit it.", "danger", "Visits.EditDenied");
            return RedirectToAction("Index");
        }

        // A minute-only form round trip must not truncate an unchanged precise saved time.
        var arrival = VisitEditTime(visit.ArrivedAtUtc, model.ArrivedAtUtc);
        var end = model.EndedAtUtc is { } submittedEnd ? VisitEditTime(visit.EndedAtUtc, submittedEnd) : (DateTime?)null;
        if (end < arrival || !double.IsFinite(model.Latitude) || !double.IsFinite(model.Longitude))
        {
            if (transaction != null) await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "Enter a valid Visit interval and pin.");
            return await RedisplayAsync(model);
        }

        var savedPin = visit.PlaceLocationSnapshot;
        var changedPin = model.Latitude != (savedPin?.Y ?? 0) || model.Longitude != (savedPin?.X ?? 0);
        var corrected = changedPin || arrival != visit.ArrivedAtUtc || end != visit.EndedAtUtc;
        visit.ArrivedAtUtc = arrival;
        visit.EndedAtUtc = end;
        if (changedPin)
            visit.PlaceLocationSnapshot = new NetTopologySuite.Geometries.Point(model.Longitude, model.Latitude) { SRID = 4326 };
        visit.IconNameSnapshot = model.IconNameSnapshot;
        visit.MarkerColorSnapshot = model.MarkerColorSnapshot;
        visit.NotesHtml = RichNotes.Normalize(model.NotesHtml);

        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_PlaceVisitEvents_UserId_PlaceId_VisitDate"
        })
        {
            // Roll back the edit and photo trigger before redisplay. Never retry this draft on a later save.
            if (transaction != null) await transaction.RollbackAsync();
            _dbContext.Entry(visit).State = EntityState.Detached;
            model.PlaceId = visit.PlaceId;
            model.TripId = visit.TripIdSnapshot;
            ModelState.AddModelError(nameof(model.ArrivedAtUtc), _text["Visits.ArrivalConflict"]);
            return await RedisplayAsync(model);
        }

        if (transaction != null) await transaction.CommitAsync();
        if (corrected)
            SetAlert("Visit updated. Attached photos stay private until you review them again.", "success");
        else
            SetAlert("Visit updated successfully.", "success", "Visits.Saved");
        LogAction("UpdateVisit", $"Visit {model.Id} updated for place {model.PlaceNameSnapshot}");

        var safeReturnUrl = GetSafeReturnUrl(model.ReturnUrl);
        if (string.Equals(saveAction, "return", StringComparison.OrdinalIgnoreCase) &&
            Url.IsLocalUrl(safeReturnUrl))
        {
            return Redirect(safeReturnUrl);
        }

        return RedirectToAction("Edit", new { id = model.Id, returnUrl = safeReturnUrl });
    }

    /// <summary>Restore editor choices and keep both Cancel and the posted hidden field local.</summary>
    private async Task<IActionResult> RedisplayAsync(VisitEditViewModel model)
    {
        model.ReturnUrl = GetSafeReturnUrl(model.ReturnUrl);
        ModelState.Remove(nameof(model.ReturnUrl));
        await PopulateDropdowns(model);
        SetPageTitle($"Edit Visit - {model.PlaceNameSnapshot}");
        return View(model);
    }

    /// <summary>Preserves the original seconds and fractions when the displayed minute was submitted unchanged.</summary>
    private static DateTime VisitEditTime(DateTime? saved, DateTime submitted) =>
        saved is { } precise && submitted.Ticks == precise.Ticks - precise.Ticks % TimeSpan.TicksPerMinute
            ? precise : DateTime.SpecifyKind(submitted, DateTimeKind.Utc);

    /// <summary>
    /// Deletes a single visit.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, string? returnUrl = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId == null) return Unauthorized();

        var visit = await _dbContext.PlaceVisitEvents
            .FirstOrDefaultAsync(v => v.Id == id && v.UserId == userId);

        if (visit == null)
        {
            SetAlert("Visit not found.", "danger", "Visits.NotFound");
            return RedirectToAction("Index");
        }

        var placeName = visit.PlaceNameSnapshot;
        _dbContext.PlaceVisitEvents.Remove(visit);
        await _dbContext.SaveChangesAsync();

        SetAlert($"Visit to '{placeName}' deleted successfully.", "success", "Visits.DeletedPlace");
        TempData["WebAlertArgument"] = placeName;
        LogAction("DeleteVisit", $"Visit {id} deleted for place {placeName}");

        var safeReturnUrl = GetSafeReturnUrl(returnUrl);
        if (Url.IsLocalUrl(safeReturnUrl))
        {
            return Redirect(safeReturnUrl);
        }

        return RedirectToAction("Index");
    }

    /// <summary>
    /// Populates icon and color dropdown options.
    /// </summary>
    private async Task PopulateDropdowns(VisitEditViewModel model)
    {
        // Icon options - fetch from API or use common defaults
        var icons = new[]
        {
            "marker", "star", "camera", "museum", "eat", "drink", "hotel",
            "info", "help", "flag", "danger", "beach", "hike", "wc", "sos", "map"
        };

        model.IconOptions = icons.Select(i => new SelectListItem
        {
            Value = i,
            Text = char.ToUpper(i[0]) + i[1..],
            Selected = i == model.IconNameSnapshot
        }).ToList();

        // Color options
        var colors = new Dictionary<string, string>
        {
            { "bg-blue", "Blue" },
            { "bg-red", "Red" },
            { "bg-green", "Green" },
            { "bg-purple", "Purple" },
            { "bg-black", "Black" }
        };

        model.ColorOptions = colors.Select(c => new SelectListItem
        {
            Value = c.Key,
            Text = c.Value,
            Selected = c.Key == model.MarkerColorSnapshot
        }).ToList();

        await Task.CompletedTask;
    }

    /// <summary>
    /// Returns a safe local URL or the default index URL.
    /// </summary>
    private string GetSafeReturnUrl(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return returnUrl;
        }

        return Url.Action("Index", "Visit", new { area = "User" }) ?? "/User/Visit";
    }
}
