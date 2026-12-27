using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Models.Planning;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlanningPostgresTests
{
    /// <summary>Exercises Set, checked no-op, Clear and public byte stability through each typed route.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TypedPlanningRoundTripsAllScopes(bool web)
    {
        var trip = await SeedAsync();
        var region = trip.Regions.Single();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        var before = await client.GetByteArrayAsync($"/api/trips/{trip.Id}");
        if (web)
        {
            UserConnectionTokenHttpTests.Cookie(client, app.Services, trip.UserId);
            await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
            client.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
            client.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "5");
        }
        else client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);

        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, web);
        var value = new PlanningAggregate(1, [new(Guid.NewGuid(),
            new("at", new("dateTime", "2027-10-31T03:30", "Europe/Athens", 10800)), "Αθήνα", AllocationMinutes: 0),
            new(Guid.NewGuid(), new("period", Start: new("unknown"), End: new("known", new("month", "2027-11"))))]);
        foreach (var (kind, id, parent) in new[]
        {
            ("trip", trip.Id, trip.Id), ("region", region.Id, trip.Id), ("place", region.Places.First().Id, region.Id),
            ("area", region.Areas.Single().Id, region.Id), ("segment", trip.Segments.Single().Id, trip.Id)
        })
        {
            var set = new { replacementBase, expected = new { parentId = parent, planning = (object?)null }, operation = "set", value };
            var clear = new { replacementBase, expected = new { parentId = parent, planning = value }, operation = "clear" };
            using var saved = await SendPlanningAsync(client, trip, web, kind, id, set);
            var applied = await ReadPlanningReceiptAsync(saved, HttpStatusCode.OK, "applied");
            Assert.Equal(parent, applied.GetProperty("result").GetProperty("parentId").GetGuid());
            Assert.Equal(TripStructureDigests.Planning(value), applied.GetProperty("result").GetProperty("planningDigest").GetString());

            using var stale = await SendPlanningAsync(client, trip, web, kind, id, set);
            var refusal = await ReadPlanningReceiptAsync(stale, HttpStatusCode.Conflict, "terminalUnapplied");
            Assert.Equal("mutation-base-stale", refusal.GetProperty("code").GetString());

            using var cleared = await SendPlanningAsync(client, trip, web, kind, id, clear);
            var result = await ReadPlanningReceiptAsync(cleared, HttpStatusCode.OK, "applied");
            Assert.Equal(JsonValueKind.Null, result.GetProperty("result").GetProperty("planningDigest").ValueKind);
            using var checkedClear = await SendPlanningAsync(client, trip, web, kind, id, new { replacementBase, set.expected, operation = "clear" });
            await ReadPlanningReceiptAsync(checkedClear, HttpStatusCode.OK, "checkedNoOp");
        }
        Assert.Equal(before, await client.GetByteArrayAsync($"/api/trips/{trip.Id}"));
    }

    /// <summary>Historical evidence remains available to a replacement token after the entire owned graph disappears.</summary>
    [PostgresFact]
    public async Task TypedPlanningHistorySurvivesTripLossAndRejectsChangedBytes()
    {
        var trip = await SeedAsync();
        var place = trip.Regions.Single().Places.First();
        await using var db = fixture.CreateContext();
        await using var app = await HostAsync(db);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);
        var identity = PlanningIdentity(trip, false, "place", place.Id);
        var route = PlanningRoute(trip, false, "place", place.Id);
        var payload = JsonSerializer.Serialize(new
        {
            replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, false),
            expected = new { parentId = place.RegionId, planning = (object?)null },
            operation = "set", value = Plan()
        }, JsonSerializerOptions.Web);
        var body = TripMetadataReceiptHttp.MarkTypedBody(identity.Contract, payload);
        var permit = await TripMetadataReceiptHttp.IssueTypedAsync(client, identity, route, body);
        using var written = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Patch, route, permit, body);
        var applied = await ReadPlanningReceiptAsync(written, HttpStatusCode.OK, "applied");

        await using (var changes = fixture.CreateContext())
        {
            await changes.Trips.Where(row => row.Id == trip.Id).ExecuteDeleteAsync();
            await changes.ApiTokens.Where(row => row.UserId == trip.UserId).ExecuteDeleteAsync();
            changes.ApiTokens.Add(new() { User = null!, UserId = trip.UserId, Name = "replacement", TokenHash = ApiTokenService.HashToken("new-" + trip.UserId) });
            await changes.SaveChangesAsync();
        }

        var lookupPath = route + "/operations/" + permit.GetProperty("operationId").GetString();
        using var revoked = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Get, lookupPath, permit, null);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "new-" + trip.UserId);
        using var lookup = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Get, lookupPath, permit, null);
        Assert.True(JsonElement.DeepEquals(applied, await ReadPlanningReceiptAsync(lookup, HttpStatusCode.OK, "applied")));
        using var replay = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Patch, route, permit, body);
        Assert.True(JsonElement.DeepEquals(applied, await ReadPlanningReceiptAsync(replay, HttpStatusCode.OK, "applied")));
        using var changed = await TripMetadataReceiptHttp.SendAsync(client, HttpMethod.Patch, route, permit, body + "\n");
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.DoesNotContain("planningDigest", await changed.Content.ReadAsStringAsync());
    }

    /// <summary>Locks the matched wire bytes and canonical saved digest to the accepted cross-adapter vectors.</summary>
    [Theory]
    [InlineData("web",
        "52e8f39cb6807fb29e88cbcf925a6917b63bd7a0791f100021b248a97c3af411",
        "99b2b24eae4c8d7cabc1634b00ff0f7a5a408f72c5f605ce2d8c8de85ce7c938",
        "82a59b78be2011ee502815f7746b49448620a7cc803e94ec996f864f5422e993")]
    [InlineData("bearer",
        "045dd0e84a6e9aab9f584d67fabd4132df895899ee0bef7161401a2c73c2bb22",
        "6e4314f1e5bd61175777c2f8fd4d2ff5a40d85b24e29eae956935d6129968a60",
        "eb5d7ba493312c23d607f1eb93be2dcd20227741d15a03e42099fdfd8c301033")]
    public void AcceptedPlanningVectors(string adapter, string setHash, string clearHash, string lineFeedHash)
    {
        const string set = """{"receiptContract":"trip-planning-receipt-1","expected":{"parentId":"44444444-4444-4444-8444-444444444444","planning":null},"operation":"set","value":{"format":1,"entries":[{"id":"11111111-1111-4111-8111-111111111111","when":{"form":"at","value":{"precision":"dateTime","local":"2027-10-31T03:30","zone":"Europe/Athens","selectedOffsetSeconds":10800}},"label":"Αθήνα","kind":"presence","allocationMinutes":0},{"id":"55555555-5555-4555-8555-555555555555","when":{"form":"period","start":{"state":"unknown"},"end":{"state":"known","value":{"precision":"month","local":"2027-11"}}}}]}}""";
        const string clear = """{"receiptContract":"trip-planning-receipt-1","expected":{"parentId":"44444444-4444-4444-8444-444444444444","planning":{"format":1,"entries":[{"id":"11111111-1111-4111-8111-111111111111","when":{"form":"at","value":{"precision":"dateTime","local":"2027-10-31T03:30","zone":"Europe/Athens","selectedOffsetSeconds":10800}},"label":"Αθήνα","kind":"presence","allocationMinutes":0},{"id":"55555555-5555-4555-8555-555555555555","when":{"form":"period","start":{"state":"unknown"},"end":{"state":"known","value":{"precision":"month","local":"2027-11"}}}}]}},"operation":"clear"}""";
        var identity = new TripMetadataIdentity(TripMetadataIdentity.PlanningVersion, "planning-vector-owner", adapter,
            TripMetadataIdentity.PlanningKind, Guid.Parse("22222222-2222-4222-8222-222222222222"), "", Guid.Empty, default)
        { Target = new("place", Guid.Parse("33333333-3333-4333-8333-333333333333")) };

        var bytes = Encoding.UTF8.GetBytes(set);
        Assert.Equal("sha256:" + setHash, identity.StructureDigest(bytes));
        Assert.Equal("sha256:" + clearHash, identity.StructureDigest(Encoding.UTF8.GetBytes(clear)));
        Assert.Equal("sha256:" + lineFeedHash, identity.StructureDigest(Encoding.UTF8.GetBytes(clear + "\n")));
        var request = PlanningMutationRequest.Read(TripStructureBodies.ReadWrite(bytes, identity.Contract));
        Assert.Equal("sha256:b993ff5e6aec0ff4335d5ae1c13cad849418f8226dbf320fe1f471d53e0c1b5b",
            TripStructureDigests.Planning(request.Value));
    }

    /// <summary>Freezes the actual bytes consumed by the typed Planning writer.</summary>
    private static Task<HttpResponseMessage> SendPlanningAsync(HttpClient client, Trip trip, bool web, string kind, Guid target, object payload) =>
        TripMetadataReceiptHttp.DispatchTypedAsync(client, PlanningIdentity(trip, web, kind, target), HttpMethod.Patch,
            PlanningRoute(trip, web, kind, target), JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));

    /// <summary>Builds the typed identity independently of the response.</summary>
    private static TripMetadataIdentity PlanningIdentity(Trip trip, bool web, string kind, Guid target) =>
        new(TripMetadataIdentity.PlanningVersion, trip.UserId, web ? "web" : "bearer",
            TripMetadataIdentity.PlanningKind, trip.Id, "", Guid.Empty, default) { Target = new(kind, target) };

    /// <summary>Selects the literal adapter route for one Planning target.</summary>
    private static string PlanningRoute(Trip trip, bool web, string kind, Guid target) =>
        $"/api/trips/{trip.Id}/{(web ? "editor/" : "")}planning/{kind}/{target}/receipt";

    /// <summary>Checks that settled Planning evidence omits unrelated freshness and private authored values.</summary>
    private static async Task<JsonElement> ReadPlanningReceiptAsync(HttpResponseMessage response, HttpStatusCode status, string state)
    {
        Assert.True(response.StatusCode == status, $"Expected {status}, received {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var receipt = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(TripMetadataIdentity.PlanningVersion, receipt.GetProperty("contract").GetString());
        Assert.Equal(state, receipt.GetProperty("state").GetString());
        Assert.False(receipt.GetProperty("futureEffects").GetBoolean());
        Assert.False(receipt.TryGetProperty("updatedAtUtc", out _));
        Assert.False(receipt.TryGetProperty("errors", out _));
        return receipt;
    }
}
