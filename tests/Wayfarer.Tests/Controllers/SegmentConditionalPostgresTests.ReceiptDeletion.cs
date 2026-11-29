using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class SegmentConditionalPostgresTests
{
    /// <summary>Deletion captures all effects under its distinct permit and history, including after Trip removal.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receipt_DeletionUsesDistinctRoutesAndRecoversAfterTargetLoss(bool web)
    {
        var seed = await SeedAsync();
        var id = seed.SegmentId!.Value;
        var plan = new PlanningAggregate(1, [new(Guid.NewGuid(), new("unknown"), "Private Stop", "presence", 0)]);
        await using var db = fixture.CreateContext();
        var target = await db.Segments.Include(row => row.Waypoints).SingleAsync(row => row.Id == id);
        target.Planning = plan;
        target.DisplayOrder = 17;
        var survivor = new Segment { Id = Guid.NewGuid(), UserId = seed.UserId, TripId = seed.TripId, DisplayOrder = 12 };
        db.Segments.Add(survivor);
        await db.SaveChangesAsync();
        var places = await db.Places.CountAsync(row => row.Region.TripId == seed.TripId);
        var vias = target.Waypoints.Select(row => row.PlaceId).Order().ToArray();
        await using var app = await StartAsync(db);
        using var client = web ? await WebAsync(app, seed.UserId) : Bearer(app, seed.UserId);
        var prefix = $"/api/trips/{seed.TripId}/" + (web ? "editor" : "conditional");
        var editor = await client.GetFromJsonAsync<JsonElement>(prefix + (web ? "" : "/segments/originals"));
        var originals = web ? editor.GetProperty("segmentReceiptOriginals") : editor;
        var materialToken = web ? originals.GetProperty("materialTokens").GetProperty(id.ToString()).GetString() :
            originals.GetProperty("segments").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == id)
                .GetProperty("materialToken").GetString();
        var path = $"{prefix}/segments/{id}";
        using var preview = await client.PostAsJsonAsync(path + "/deletion-preview",
            new { receiptContract = TripMetadataIdentity.SegmentVersion, expected = new { materialToken, segmentOrder = originals.GetProperty("segmentOrder") } });
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var reviewed = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(reviewed.GetProperty("hasPlanning").GetBoolean());
        var confirmationToken = reviewed.GetProperty("confirmation").GetProperty("token").GetString();
        var body = JsonSerializer.Serialize(new { receiptContract = TripMetadataIdentity.SegmentVersion, confirmationToken });

        var route = path + "/deletion/receipt";
        var permit = await TripMetadataReceiptHttp.IssueTypedAsync(client,
            new(TripMetadataIdentity.SegmentVersion, seed.UserId, web ? "web" : "bearer", "segment-delete",
                seed.TripId, "", default, default) { Target = new("segment", id) }, route, body);
        using (var lost = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Delete, route, permit, body))
            Assert.True(lost.IsSuccessStatusCode, await lost.Content.ReadAsStringAsync());

        using var replacement = web ? await WebAsync(app, seed.UserId) : Bearer(app, seed.UserId);
        var suffix = "/operations/" + permit.GetProperty("operationId").GetString();
        using var wrong = await TripMetadataReceiptHttp.SendAsync(replacement, HttpMethod.Get, path + "/receipt" + suffix, permit, null);
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        using var recovered = await TripMetadataReceiptHttp.SendAsync(replacement, HttpMethod.Get, route + suffix, permit, null);
        var evidence = await recovered.Content.ReadFromJsonAsync<JsonElement>();
        var result = evidence.GetProperty("result");
        Assert.Equal(TripStructureDigests.Planning(plan), result.GetProperty("planningDigest").GetString());
        Assert.Equal(vias, result.GetProperty("removedWaypoints").EnumerateArray().Select(row => row.GetProperty("placeId").GetGuid()));
        var remaining = Assert.Single(result.GetProperty("segmentOrder").EnumerateArray());
        Assert.Equal(survivor.Id, remaining.GetProperty("id").GetGuid());
        Assert.Equal(1, remaining.GetProperty("displayOrder").GetInt32());
        Assert.Equal(places, await db.Places.CountAsync(row => row.Region.TripId == seed.TripId));
        Assert.False(await db.Segments.AnyAsync(row => row.Id == id));

        await db.Trips.Where(row => row.Id == seed.TripId).ExecuteDeleteAsync();
        using var afterTripLoss = await TripMetadataReceiptHttp.SendAsync(replacement, HttpMethod.Get, route + suffix, permit, null);
        Assert.True(JsonElement.DeepEquals(evidence, await afterTripLoss.Content.ReadFromJsonAsync<JsonElement>()));
    }
}
