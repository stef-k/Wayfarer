using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Localization;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Models.ViewModels;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

public sealed partial class TripEditorController
{
    /// <summary>Do not load the itinerary just to decide whether to offer the action.</summary>
    [AllowAnonymous]
    [HttpHead("/Public/Trips/{tripId:guid}/schedule")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GuideAvailable(Guid tripId, CancellationToken token)
    {
        var visible = await _dbContext.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM public."Trips" WHERE "Id" = {tripId} AND "IsPublic"
                AND jsonb_array_length(guide->'items') > 0) AS "Value"
            """).SingleAsync(token);
        return visible ? Ok() : NoContent();
    }

    /// <summary>Always read from the public audience, even with an owner cookie.</summary>
    [AllowAnonymous]
    [HttpGet("/Public/Trips/{tripId:guid}/schedule")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PublicGuide(Guid tripId, CancellationToken token)
    {
        await using var tx = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var guide = await LoadGuideAsync(tripId, null, token);
        return guide?.Reader() is { Length: > 0 } rows ? Ok(rows) : NotFound();
    }

    /// <summary>Private comparison never changes consent or dismisses a difference.</summary>
    [HttpGet("guide")]
    public async Task<IActionResult> ReviewGuide(Guid tripId, CancellationToken token, bool statusOnly = false)
    {
        var failure = RequireEditorUser(out var owner);
        if (failure != null) return failure;
        await using var tx = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var guide = await LoadGuideAsync(tripId, owner, token, statusOnly);
        if (guide == null) return NotFound();
        var rows = guide.Rows;
        var pending = guide.Mode != "hidden" && rows.Any(row => row.Current != row.Approved);
        if (statusOnly) return Ok(new { guide.Mode, guide.Revision, pending });
        return Ok(new { guide.Mode, guide.Revision, rows, guide.Snapshot, guide.Unavailable, pending });
    }

    /// <summary>Show the entire proposal before issuing a write permit.</summary>
    [HttpPost("guide/preview")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PreviewGuide(Guid tripId, [FromBody] JsonElement body, CancellationToken token)
    {
        var failure = RequireEditorUser(out var owner);
        if (failure != null) return failure;
        await using var tx = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var guide = await LoadGuideAsync(tripId, owner, token);
        if (guide == null) return NotFound();
        try
        {
            var decision = ReadDecision(body);
            var proposed = guide.Select(decision);
            var rows = guide.Reader(proposed);
            return Ok(new { rows, preview = GuideSchedule.Digest(new { decision.Snapshot, proposed, rows }) });
        }
        catch (TripMetadataMutationRejected error) { return error.ToActionResult(); }
    }

    /// <summary>Use the typed Web receipt lane and serializable transaction for whole-comparison decisions.</summary>
    [HttpPatch("guide")]
    [HttpPost("guide/operations")]
    [HttpGet("guide/operations/{operationId:guid}")]
    [AutoValidateAntiforgeryToken]
    public Task<IActionResult> SaveGuide(Guid tripId, Guid? operationId, CancellationToken token) =>
        DispatchStructureAsync(tripId, new("trip", tripId), "guide-save", "PATCH", operationId,
            ApplyGuideAsync, token, serializable: true);

    private static GuideDecision ReadDecision(JsonElement body)
    {
        try { return body.Deserialize<GuideDecision>(PlanningCodec.Json) ?? throw TripStructureBodies.Invalid(); }
        catch (JsonException) { throw TripStructureBodies.Invalid(); }
    }

    /// <summary>Rebuild from current server values under the root lock. Hidden needs no per-row preview.</summary>
    private async Task<TripStructureResult> ApplyGuideAsync(TripStructureWrite write)
    {
        var decision = ReadDecision(write.Payload);
        var id = write.TripId;
        var token = write.Token;
        var root = await _dbContext.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM public."Trips" WHERE "Id" = {id} AND "UserId" = {write.Subject}
              AND "IsPublic" FOR UPDATE
            """).SingleOrDefaultAsync(token);
        if (root != id) throw TripMetadataMutationService.MissingTrip();
        var guide = await LoadGuideAsync(id, write.Subject, token) ?? throw TripMetadataMutationService.MissingTrip();
        string? json = null;
        if (decision.Mode == "hidden")
        {
            if (decision.Snapshot != guide.Revision || decision.Choices is not { Length: 0 })
                throw new TripMetadataMutationRejected(409, "mutation-base-stale", "Refresh the guide.");
        }
        else
        {
            var proposed = guide.Select(decision);
            var rows = guide.Reader(proposed);
            if (decision.Preview != GuideSchedule.Digest(new { decision.Snapshot, proposed, rows }))
                throw new TripMetadataMutationRejected(409, "mutation-base-stale", "Preview this selection first.");
            json = JsonSerializer.Serialize(proposed, JsonSerializerOptions.Web);
        }
        await write.Readmit(token);
        var revision = Guid.NewGuid();
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Trips" SET guide = CAST({json} AS jsonb), guide_revision = {revision} WHERE "Id" = {id}
            """, token);
        return new(true, new { revision });
    }

    /// <summary>One snapshot joins approved times to live viewer identities. No owner media lookup.</summary>
    private async Task<GuideSchedule?> LoadGuideAsync(Guid id, string? owner, CancellationToken token, bool statusOnly = false)
    {
        var state = await _dbContext.Database.SqlQuery<GuideState>($"""
            SELECT guide_revision AS "Revision", guide::text AS "Content" FROM public."Trips"
            WHERE "Id" = {id} AND "IsPublic" AND ({owner}::text IS NULL OR "UserId" = {owner})
            """).SingleOrDefaultAsync(token);
        if (state == null || owner == null && state.Content == null) return null;
        if (statusOnly && state.Content == null)
            return await _dbContext.Trips.AnyAsync(t => t.Id == id && t.UserId == owner && t.User.IsActive, token)
                ? new GuideSchedule(state.Revision, null) : null;
        var trip = await ScheduleGraph().SingleOrDefaultAsync(t => t.Id == id && t.IsPublic &&
            (owner == null || t.UserId == owner && t.User.IsActive), token);
        if (trip == null) return null;
        var guide = new GuideSchedule(state.Revision, state.Content == null ? null :
            JsonSerializer.Deserialize<GuidePublication>(state.Content, JsonSerializerOptions.Web));
        var text = HttpContext.RequestServices.GetRequiredService<WebMessages>();
        void Add(GuideObject identity, IPlanningTarget target) =>
            guide.Add(identity, owner == null ? [] : Entries(target, identity.Type));
        Add(new("trip", id, trip.Name, Cover: PublicCover(trip.CoverImageUrl)), trip);
        foreach (var region in trip.Regions)
        {
            var shadow = ItineraryPresentation.IsShadowRegion(region);
            if (shadow && region.Places.Count == 0)
            {
                guide.Unavailable += (region.Planning?.Entries.Count ?? 0) + region.Areas.Sum(a => a.Planning?.Entries.Count ?? 0);
                continue;
            }
            Add(new("region", region.Id, shadow ? text["Shell.UnassignedPlaces"] : region.Name,
                Cover: PublicCover(region.CoverImageUrl)), region);
            foreach (var place in region.Places)
                Add(new("place", place.Id, place.Name, place.IconName, place.MarkerColor), place);
            foreach (var area in region.Areas) Add(new("area", area.Id, area.Name), area);
        }
        foreach (var segment in trip.Segments)
        {
            var journey = ViewerSegmentJourneyResolver.Resolve(segment, id, waypointsLoaded: true);
            var name = string.IsNullOrWhiteSpace(segment.Title)
                ? ViewerJourneyText.Trail(journey, text, false) ?? text["Viewer.Schedulesegment"] : segment.Title;
            Add(new("segment", segment.Id, name), segment);
        }
        return guide;
    }

    private static string? PublicCover(string? url) =>
        ImageProxyHelper.IsLiveTripPhoto(url) ? null : ImageProxyHelper.ToProxyUrl(url);

    private sealed record GuideState(Guid Revision, string? Content);
}
