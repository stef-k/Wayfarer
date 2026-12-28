using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Routed aliases cannot reach legacy Web writers after trusted lifecycle admission.</summary>
    [PostgresFact]
    public async Task LifecycleLegacyWeb_RefusesAllNineWriterFamiliesAndAliases()
    {
        var trip = await SeedAsync();
        await using var verify = fixture.CreateContext();
        await using var app = await StartAsync(verify);
        using var web = await WebAsync(app, trip.UserId);
        web.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
        string[] routes =
        [
            "/uSeR/tRiP/cReAtE/", $"/USER/TRIP/DELETE/{trip.Id:D}/", $"/User/Trip/Clone/{trip.Id:D}",
            "/user/trip/IMPORT/", "/API/TRIP-COMPOSITIONS/versions/", "/api/TRIP-COMPOSITIONS/",
            $"/api/trip-compositions/{trip.Id:N}/ACTIONS/", $"/api/trip-compositions/{trip.Id:D}/finish/", "/api/trip-compositions/COPY/"
        ];
        foreach (var route in routes)
        {
            using var refused = await web.PostAsJsonAsync(route, new { id = trip.Id });
            Assert.True(refused.StatusCode == HttpStatusCode.Conflict, $"{route}: {refused.StatusCode} {await refused.Content.ReadAsStringAsync()}");
            Assert.Equal("trip-write-upgrade-required", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        Assert.Equal(1, await verify.Trips.CountAsync(t => t.UserId == trip.UserId));
        Assert.False(await verify.Set<TripComposition>().AnyAsync(row => row.UserId == trip.UserId));
    }

    /// <summary>A stale confirmation cannot delete a new lifetime, and a fresh Delete records the actual cascades.</summary>
    [PostgresFact]
    public async Task LifecycleDelete_ConfirmedInstanceSurvivesIdReuse_ThenRecordsFreshCascades()
    {
        var original = await SeedAsync();
        await using var verify = fixture.CreateContext();
        await using var app = await StartAsync(verify);
        using var web = await WebAsync(app, original.UserId);
        web.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
        var instance = await ConfirmAsync(web, original.Id);
        var (stalePermit, staleBody) = await IssueDeleteAsync(web, original.UserId, original.Id, instance);
        await verify.Trips.Where(t => t.Id == original.Id).ExecuteDeleteAsync();

        var createFields = new Dictionary<string, string>
        {
            ["receiptContract"] = TripLifecycleWire.Contract, ["Id"] = original.Id.ToString("D"), ["Name"] = "Replacement"
        };
        var createPermit = await IssueFormLifecycleAsync(web, "trip-create", original.UserId, [], createFields,
            ["receiptContract", "Id", "Name", "Notes", "IsPublic", "ShareProgressEnabled", "CenterLat", "CenterLon", "Zoom", "CoverImageUrl", "submitAction"]);
        using var recreated = await SendFormLifecycleAsync(web, "trip-create", createPermit, createFields);
        Assert.True(recreated.StatusCode == HttpStatusCode.OK, await recreated.Content.ReadAsStringAsync());

        var replacement = await ConfirmAsync(web, original.Id);
        Assert.NotEqual(instance, replacement);
        var recreatedRoot = await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == original.Id);
        Assert.NotEqual(original.ReplacementId, recreatedRoot.ReplacementId);
        Assert.NotEqual(Guid.Empty, recreatedRoot.ReplacementId);
        using var stale = await SendFormLifecycleAsync(web, "trip-delete", stalePermit, staleBody);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var refused = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("terminalUnapplied", refused.GetProperty("state").GetString());
        Assert.Equal("mutation-base-stale", refused.GetProperty("code").GetString());
        Assert.Equal(replacement, await ConfirmAsync(web, original.Id));

        var place = new Place { Id = Guid.NewGuid(), Name = "Visit", UserId = original.UserId,
            RegionId = await verify.Regions.Where(r => r.TripId == original.Id).Select(r => r.Id).SingleAsync() };
        var visit = new PlaceVisitEvent { Id = Guid.NewGuid(), UserId = original.UserId, PlaceId = place.Id,
            TripIdSnapshot = original.Id, TripNameSnapshot = "Replacement" };
        verify.Places.Add(place);
        verify.PlaceVisitEvents.Add(visit);
        verify.PlaceVisitCandidates.Add(new PlaceVisitCandidate { Id = Guid.NewGuid(), UserId = original.UserId, PlaceId = place.Id });
        await verify.SaveChangesAsync();
        var (permit, body) = await IssueDeleteAsync(web, original.UserId, original.Id, replacement);
        using var deleted = await SendFormLifecycleAsync(web, "trip-delete", permit, body);
        Assert.True(deleted.StatusCode == HttpStatusCode.OK, await deleted.Content.ReadAsStringAsync());
        var deletedJson = await deleted.Content.ReadFromJsonAsync<JsonElement>();
        var cascades = deletedJson.GetProperty("result").GetProperty("cascades");
        Assert.Equal(1, cascades.GetProperty("visitUnlinks").GetProperty("count").GetInt32());
        Assert.Equal(1, cascades.GetProperty("candidateDeletes").GetProperty("count").GetInt32());
        Assert.False(await verify.Trips.AnyAsync(t => t.Id == original.Id));
        Assert.False(await verify.Regions.AnyAsync(r => r.TripId == original.Id));
        var retainedVisit = await verify.PlaceVisitEvents.AsNoTracking().SingleAsync(v => v.Id == visit.Id);
        Assert.Null(retainedVisit.PlaceId);
        Assert.Equal("Replacement", retainedVisit.TripNameSnapshot);
        Assert.False(await verify.PlaceVisitCandidates.AnyAsync(candidate => candidate.PlaceId == place.Id));

        using var manager = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(manager, app.Services, original.UserId, "Manager");
        using var recovered = await SendLifecycleAsync(manager, "/api/trip-lifecycle/web/trip-delete", permit);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(deletedJson.GetRawText(), await recovered.Content.ReadAsStringAsync());
        Assert.Single(_thumbnails.Invocations);
    }

    /// <summary>Reads the lifetime from the authorized confirmation route.</summary>
    private static async Task<Guid> ConfirmAsync(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/User/Trip/DeleteConfirmation/{id:D}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tripInstanceId").GetGuid();
    }

    /// <summary>Freezes the exact confirmed lifetime and list continuation.</summary>
    private static async Task<(JsonElement Permit, Dictionary<string, string> Fields)> IssueDeleteAsync(
        HttpClient client, string subject, Guid id, Guid instance)
    {
        var fields = new Dictionary<string, string>
        {
            ["receiptContract"] = TripLifecycleWire.Contract, ["id"] = id.ToString("D"),
            ["tripInstanceId"] = instance.ToString("D"), ["returnMode"] = "list"
        };
        var issued = await IssueFormLifecycleAsync(client, "trip-delete", subject, [id, instance], fields,
            ["receiptContract", "id", "tripInstanceId", "returnMode"]);
        return (issued, fields);
    }

    /// <summary>Uses the significant decoded form fields in the exact contract registry order.</summary>
    private static async Task<JsonElement> IssueFormLifecycleAsync(HttpClient client, string kind, string subject, Guid?[] scope,
        Dictionary<string, string> fields, string[] registry)
    {
        using var wire = new FormUrlEncodedContent(fields);
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.ContentType = wire.Headers.ContentType!.ToString();
        context.Request.Body = await wire.ReadAsStreamAsync();
        var frozen = await TripLifecycleForm.ReadAsync(context.Request, new FormOptions(), registry, default);
        var digest = TripLifecycleWire.Digest(kind, "web", subject, "form", scope, frozen.Frames(registry));
        using var issued = await client.PostAsJsonAsync($"/api/trip-lifecycle/web/{kind}/operations",
            new { contract = TripLifecycleWire.Contract, scope, requestDigest = digest });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        return await issued.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Uses the actual URL-encoded write rather than an alternate submitter or query.</summary>
    private static async Task<HttpResponseMessage> SendFormLifecycleAsync(HttpClient client, string kind,
        JsonElement permit, Dictionary<string, string> form)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/trip-lifecycle/web/{kind}/write")
        { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add(TripMetadataIdentity.ProofHeader, permit.GetProperty("proof").GetString());
        return await client.SendAsync(request);
    }
}
