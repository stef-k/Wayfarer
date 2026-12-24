using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Models.Planning;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    // Check plan needs saved graph facts only. No editor choices, visits, receipts or provider capabilities.
    private static readonly EditorOptionsDto NoEditorOptions = new([], [], [], [], new("", ""), new(0, 0, ""), new(0, 0));

    /// <summary>Check the saved owner Trip without storing setup, findings or changes.</summary>
    [HttpPost("{tripId:guid}/planning/check"), RequestSizeLimit(PlanningRequestLimit)]
    public Task<IActionResult> CheckPlanning(Guid tripId, [FromServices] IDbContextFactory<ApplicationDbContext> contexts,
        [FromServices] IOptions<JsonOptions> options) =>
        MobilePhotoProtocol.RunAsync(HttpContext, _dbContext, 30, async (subject, token) =>
        {
            const string invalid = "planning-check-invalid";
            var (setup, error) = await ReadPlanningBodyAsync<PlanningCheckSetup>(PlanningCodec.Json, invalid, token);
            if (error != null) return error;
            if (setup == null) return MobilePhotoProtocol.Error(400, invalid);

            // Dispose the graph snapshot before assessment. Admission and final authority use the
            // request context outside this transaction, including for Trip-specific refusals.
            Trip? trip;
            await using (var read = await contexts.CreateDbContextAsync(token))
            await using (var snapshot = await read.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token))
            {
                await read.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY; SET LOCAL transaction_timeout = '30s'", token);
                trip = await TripEditorController.ReadOwnedGraphAsync(read, tripId, subject, token);
            }
            if (trip == null) return MobilePhotoProtocol.Error(404, "destination_unavailable");

            var graph = EditorTripStateMapper.ToEditorState(trip, new Dictionary<Guid, IReadOnlyList<PlaceVisitEvent>>(),
                NoEditorOptions, null, null);
            try
            {
                var result = PlanningCheckService.Run(graph, subject, setup, DateTimeOffset.UtcNow, token, MobilePlanningCheck.Limit);
                var bytes = await MobilePlanningCheck.PrepareAsync(result, options.Value.JsonSerializerOptions, token);
                return File(bytes, "application/json; charset=utf-8");
            }
            catch (PlanningValidationException) { return MobilePhotoProtocol.Error(400, invalid); }
            catch (PlanningCheckOverflowException) { return MobilePhotoProtocol.Error(503, "planning-check-too-large"); }
        }, requireUser: true);
}
