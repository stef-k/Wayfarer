using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    /// <summary>Both delayed first deliveries must fail even with identical parent, originals and optional pin.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementRefusesPendingNotesAndPlanning(bool deleteFirst)
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        var place = new Place { Id = Guid.NewGuid(), RegionId = region.Id, Name = "Harbour",
            UserId = trip.UserId, Location = new Point(23, 37) { SRID = 4326 } };
        await using var db = fixture.CreateContext();
        db.Places.Add(place);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        region.Places.Add(place);
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);
        client.DefaultRequestHeaders.Add("X-Wayfarer-Trip-Replacement", "1");
        var read = $"/api/trips/{trip.Id}/planning";
        var snapshot = await client.GetFromJsonAsync<JsonElement>(read);
        var replacementBase = snapshot.GetProperty("replacementBase").GetString();
        var notes = new TripMetadataIdentity(TripMetadataIdentity.StructureVersion, trip.UserId, "bearer",
            "place-fields", trip.Id, "", Guid.Empty, default) { Target = new("place", place.Id) };
        var planning = PlanningIdentity(trip, false, "place", place.Id);
        var attempts = new List<(string Route, string Body, JsonElement Permit)>();
        foreach (var (identity, route, body) in new[]
        {
            (notes, $"/api/trips/{trip.Id}/conditional/places/{place.Id}/receipt",
                JsonSerializer.Serialize(new { receiptContract = notes.Contract, replacementBase,
                    expected = new { regionId = region.Id, notes = (string?)null, name = place.Name },
                    changes = new { notes = "<p>Pending</p>", name = "Changed" } })),
            (planning, PlanningRoute(trip, false, "place", place.Id),
                JsonSerializer.Serialize(new { receiptContract = planning.Contract, replacementBase,
                    expected = new { parentId = region.Id, planning = (object?)null },
                    operation = "set", value = Plan() }, JsonSerializerOptions.Web))
        })
            attempts.Add((route, body, await TripMetadataReceiptHttp.IssueTypedAsync(client, identity, route, body)));

        // Identical Clear bytes must recover a completed no-op but refuse a delayed first execution.
        var clearRoute = PlanningRoute(trip, false, "place", place.Id);
        var clear = JsonSerializer.Serialize(new { receiptContract = planning.Contract, replacementBase,
            expected = new { parentId = region.Id, planning = (object?)null }, operation = "clear" });
        var completed = await TripMetadataReceiptHttp.IssueTypedAsync(client, planning, clearRoute, clear);
        using var delivered = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Patch, clearRoute, completed, clear);
        var history = await ReadPlanningReceiptAsync(delivered, HttpStatusCode.OK, "checkedNoOp");
        attempts.Add((clearRoute, clear, await TripMetadataReceiptHttp.IssueTypedAsync(client, planning, clearRoute, clear)));

        await using (var other = fixture.CreateContext())
        {
            if (deleteFirst)
            {
                await other.Places.Where(p => p.Id == place.Id).ExecuteDeleteAsync();
                place.Location = new Point(25, 38) { SRID = 4326 };
            }
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(TripWayfarerKmlExporter.BuildKml(trip)));
            var importer = new TripImportService(other, NullLogger<TripImportService>.Instance);
            await importer.ImportWithReviewAsync(stream, trip.UserId, TripImportMode.Upsert);
        }

        foreach (var (route, body, permit) in attempts)
        {
            using var reply = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Patch, route, permit, body);
            var outcome = route.Contains("/planning/", StringComparison.Ordinal)
                ? await ReadPlanningReceiptAsync(reply, HttpStatusCode.Conflict, "terminalUnapplied")
                : await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(reply, HttpStatusCode.Conflict, "terminalUnapplied");
            Assert.Equal("mutation-base-stale", outcome.GetProperty("code").GetString());
            Assert.Equal(permit.GetProperty("operationId").GetGuid(), outcome.GetProperty("operationId").GetGuid());
        }
        using var replay = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Patch, clearRoute, completed, clear);
        Assert.True(JsonElement.DeepEquals(history, await ReadPlanningReceiptAsync(replay, HttpStatusCode.OK, "checkedNoOp")));
        await using var check = fixture.CreateContext();
        var saved = await check.Places.Include(p => p.Region).SingleAsync(p => p.Id == place.Id);
        Assert.Equal(trip.Id, saved.Region.TripId);
        Assert.Equal(region.Id, saved.RegionId);
        Assert.Equal(deleteFirst ? 25 : 23, saved.Location!.X);
        Assert.Equal("Harbour", saved.Name);
        Assert.Null(saved.Notes);
        Assert.Null(saved.Planning);
    }
}
