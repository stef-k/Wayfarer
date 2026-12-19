using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Wayfarer.Areas.User.Controllers;

public partial class TripController
{
    /// <summary>Admit the private shell separately from each streamed read.</summary>
    [HttpGet]
    public async Task<IActionResult> Schedule(CancellationToken token)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!await _dbContext.Users.AnyAsync(u => u.Id == owner && u.IsActive, token)) return Forbid();
        return View();
    }
}
