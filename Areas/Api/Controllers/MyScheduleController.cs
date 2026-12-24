using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Planning;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripEditorController
{
    /// <summary>Each flush continues the same MVCC snapshot. Only the terminal frame certifies coverage.</summary>
    [HttpPost("~/api/trips/planning/schedule")]
    public async Task<IActionResult> MySchedule(ScheduleScope scope, CancellationToken token)
    {
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(owner)) return Unauthorized();
        await using var snapshot = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        if (!await _dbContext.Users.AnyAsync(u => u.Id == owner && u.IsActive, token)) return Unauthorized();
        Response.ContentType = "application/x-ndjson";
        Response.Headers["X-Accel-Buffering"] = "no";
        await new ScheduleTraversal(_dbContext, Frame).ReadAsync(owner, scope, token);
        await snapshot.CommitAsync(token);
        await Frame(new { complete = true }, token);
        return new EmptyResult();
    }

    /// <summary>Line framing permits rendering before a slow later query or detecting a truncated response.</summary>
    private async Task Frame(object value, CancellationToken token)
    {
        await JsonSerializer.SerializeAsync(Response.Body, value, PlanningCodec.Json, token);
        await Response.WriteAsync("\n", token);
        await Response.Body.FlushAsync(token);
    }
}
