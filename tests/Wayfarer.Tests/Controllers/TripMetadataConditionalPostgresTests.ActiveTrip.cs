using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    private const string Active = "/api/trips/active";
    private const string WebActive = "/api/web/trips/active";

    /// <summary>A bearer discovers its actual account and lifetime. Both adapters share the revision and independent history.</summary>
    [PostgresFact]
    public async Task ActiveTrip_LostSetReplaysOriginalAfterWebSwitchAndRootReplacement()
    {
        var a = await SeedAsync();
        var foreign = await SeedAsync();
        await using var db = fixture.CreateContext();
        var b = new Trip { Id = Guid.NewGuid(), Name = "Coast B", UserId = a.UserId };
        fixture.RegisterTrip(b.Id);
        db.Trips.Add(b);
        await db.SaveChangesAsync();
        await using var app = await StartAsync(db);
        using var phone = Bearer(app, a.UserId);
        using var other = Bearer(app, foreign.UserId);
        using var web = await WebAsync(app, a.UserId);
        var me = await phone.GetFromJsonAsync<JsonElement>("/api/mobile/me");
        Assert.Equal(a.UserId, me.GetProperty("userId").GetString());
        var picker = await phone.GetFromJsonAsync<JsonElement>("/api/trips/search?page=1&pageSize=10");
        Assert.Contains(picker.GetProperty("data").EnumerateArray(), row => row.GetProperty("id").GetGuid() == a.Id
            && row.GetProperty("tripInstanceId").GetGuid() == a.TripInstanceId);
        var empty = await phone.GetFromJsonAsync<JsonElement>(Active);
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("trip").ValueKind);
        var first = await ActivePermit(phone, Active, empty, a);
        var set = await ActiveSend(phone, Active, first);
        Assert.Equal("applied", set.GetProperty("state").GetString());
        var setState = set.GetProperty("selectionAtCommit");
        var stale = await ActivePermit(web, WebActive, empty, foreign);
        var refusal = await ActiveSend(web, WebActive, stale, status: HttpStatusCode.Conflict);
        Assert.Equal("active-trip-selection-stale", refusal.GetProperty("code").GetString());
        Assert.Equal(refusal.ToString(), (await ActiveSend(web, WebActive, stale, lookup: true)).ToString());
        var noOp = await ActiveSend(phone, Active, await ActivePermit(phone, Active, setState, a));
        Assert.Equal("checkedNoOp", noOp.GetProperty("state").GetString());
        Assert.Equal(setState.ToString(), noOp.GetProperty("selectionAtCommit").ToString());
        var rejected = await ActiveSend(phone, Active, await ActivePermit(phone, Active, setState, foreign), status: HttpStatusCode.NotFound);
        Assert.Equal("active-trip-unavailable", rejected.GetProperty("code").GetString());

        Assert.True(JsonElement.DeepEquals(setState, await web.GetFromJsonAsync<JsonElement>(WebActive)));
        var switched = await ActiveSend(web, WebActive, await ActivePermit(web, WebActive, setState, b));
        var bState = switched.GetProperty("selectionAtCommit");
        Assert.Equal(set.ToString(), (await ActiveSend(phone, Active, first)).ToString());
        Assert.True(JsonElement.DeepEquals(bState, await phone.GetFromJsonAsync<JsonElement>(Active)));
        var mismatch = await ActiveSend(other, Active, first, lookup: true, status: HttpStatusCode.Conflict);
        Assert.Equal("trip-attempt-mismatch", mismatch.GetProperty("code").GetString());
        Assert.Single(mismatch.EnumerateObject());
        Assert.Equal("trip-attempt-mismatch", (await ActiveSend(web, WebActive, first, true, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var changed = first with { Body = first.Body + " " };
        Assert.Equal("trip-attempt-digest-mismatch", (await ActiveSend(phone, Active, changed, status: HttpStatusCode.Conflict)).GetProperty("code").GetString());

        var clear = await ActiveSend(phone, Active, await ActivePermit(phone, Active, bState, null));
        var reselected = await ActiveSend(phone, Active, await ActivePermit(phone, Active, clear.GetProperty("selectionAtCommit"), a));
        await db.Trips.Where(t => t.Id == a.Id).ExecuteDeleteAsync();
        db.Trips.Add(new Trip { Id = a.Id, UserId = a.UserId, Name = "Replacement" });
        await db.SaveChangesAsync();
        var lost = await phone.GetFromJsonAsync<JsonElement>(Active);
        Assert.Equal(JsonValueKind.Null, lost.GetProperty("trip").ValueKind);
        Assert.NotEqual(reselected.GetProperty("selectionAtCommit").GetProperty("revision").GetString(), lost.GetProperty("revision").GetString());
        Assert.Equal("active-trip-unavailable", (await ActiveSend(phone, Active, await ActivePermit(phone, Active, lost, a),
            status: HttpStatusCode.NotFound)).GetProperty("code").GetString());
        Assert.Equal(set.ToString(), (await ActiveSend(phone, Active, first, lookup: true)).ToString());
    }

    /// <summary>Checks the literal client digest and rejects malformed permits before allocating history.</summary>
    [PostgresFact]
    public async Task ActiveTrip_IssuanceValidatesEntireGrammarAndProof()
    {
        Assert.Equal("sha256:d4f403b01acc554ad281d99718ad3311b2e3e657ea7eaf3899f2996a12402e62",
            ActiveTripChange.Digest("acct-123", "bearer", """{"expectedRevision":"r1","trip":null}"""u8.ToArray()));
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var client = Bearer(app, trip.UserId);
        foreach (var body in new[] { "{", "{}", """{"expectedRevision":"","trip":null}""",
            """{"trip":null,"expectedRevision":"r","trip":null}""", """{"expectedRevision":"r","trip":{},"extra":null}""",
            """{"expectedRevision":"r","trip":{"id":"bad","tripInstanceId":"bad"}}""" })
        {
            using var invalid = await client.PostAsync(Active + "/operations", new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("active-trip-request-invalid", (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        using var missing = await client.PutAsync(Active, null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("active-trip-proof-required", await missing.Content.ReadAsStringAsync());
        var bad = await ActiveSend(client, Active, new ActiveAttempt("{}", Guid.NewGuid(), "invalid", "unused"), true, HttpStatusCode.Conflict);
        Assert.Equal("trip-attempt-unverifiable", bad.GetProperty("code").GetString());
    }

    private sealed record ActiveAttempt(string Body, Guid Id, string Proof, string Digest);

    /// <summary>Freezes the authenticated request body exactly once, as an independent client would.</summary>
    private static async Task<ActiveAttempt> ActivePermit(HttpClient client, string path, JsonElement snapshot, Trip? trip)
    {
        var body = JsonSerializer.Serialize(new { expectedRevision = snapshot.GetProperty("revision").GetString(),
            trip = trip == null ? null : new { id = trip.Id, tripInstanceId = trip.TripInstanceId } });
        using var issued = await client.PostAsync(path + "/operations", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());
        var json = await issued.Content.ReadFromJsonAsync<JsonElement>();
        return new(body, json.GetProperty("operationId").GetGuid(), json.GetProperty("proof").GetString()!,
            json.GetProperty("requestDigest").GetString()!);
    }

    /// <summary>Uses the original bytes and checks the common receipt envelope through actual routing.</summary>
    private static async Task<JsonElement> ActiveSend(HttpClient client, string path, ActiveAttempt attempt,
        bool lookup = false, HttpStatusCode status = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(lookup ? HttpMethod.Get : HttpMethod.Put,
            lookup ? $"{path}/operations/{attempt.Id}" : path);
        request.Headers.Add(TripMetadataIdentity.ProofHeader, attempt.Proof);
        if (!lookup) request.Content = new StringContent(attempt.Body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {text}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = JsonSerializer.Deserialize<JsonElement>(text);
        if (json.TryGetProperty("state", out _))
        {
            Assert.Equal(5, json.EnumerateObject().Count());
            Assert.Equal(attempt.Id, json.GetProperty("operationId").GetGuid());
            Assert.Equal(attempt.Digest, json.GetProperty("requestDigest").GetString());
        }
        return json;
    }
}
