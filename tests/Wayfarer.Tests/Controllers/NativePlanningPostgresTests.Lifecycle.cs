using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Wayfarer.Middleware;
using Wayfarer.Models;
using Wayfarer.Models.Planning;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class NativePlanningPostgresTests
{
    private const string ImportPath = "/api/trip-lifecycle/bearer/kml-import";

    /// <summary>Same-ID replacement replays its scalar and association effects after a later independent edit.</summary>
    [PostgresFact]
    public async Task LifecycleImport_LostReplyRecoversPhysicalReplacementAndRefusesChangedBytes()
    {
        var trip = await SeedAsync();
        await using var verify = fixture.CreateContext();
        var incoming = await NativeTripGraph.Query(verify).SingleAsync(t => t.Id == trip.Id);
        var place = incoming.Regions.Single().Places.First();
        var fallback = incoming.Segments.Single(row => row.RouteGeometry == null);
        var deletedVia = Assert.Single(fallback.Waypoints).PlaceId;
        fallback.Waypoints.Clear();
        var custom = incoming.Segments.Single(row => row.RouteGeometry != null);
        var reinsertedVia = Assert.Single(custom.Waypoints).PlaceId;
        var visit = new PlaceVisitEvent { Id = Guid.NewGuid(), UserId = trip.UserId, PlaceId = place.Id,
            TripIdSnapshot = trip.Id, PlaceNameSnapshot = place.Name };
        verify.PlaceVisitEvents.Add(visit);
        verify.PlaceVisitCandidates.Add(new PlaceVisitCandidate { Id = Guid.NewGuid(), UserId = trip.UserId, PlaceId = place.Id });
        verify.ApiTokens.Add(new ApiToken { UserId = trip.UserId, User = null!, Name = "native import", TokenHash = ApiTokenService.HashToken(trip.UserId) });
        await verify.SaveChangesAsync();
        incoming.Name = "Imported scalar name";
        incoming.Notes = "<p>Private imported receipt sentinel</p>";
        incoming.CoverImageUrl = "https://example.test/import-cover.jpg";
        incoming.CenterLat = 37.987654321;
        incoming.CenterLon = 23.765432198;
        incoming.Zoom = 12;
        incoming.Planning = new(1, [new(Guid.NewGuid(), new("at", new("date", "2028-02-29")), "Replacement")]);
        var bytes = Encoding.UTF8.GetBytes(TripWayfarerKmlExporter.BuildKml(incoming, true));

        var drop = true;
        var writerStatus = 0;
        await using var app = await StartLifecycleImportHostAsync(verify, host => host.Use(async (context, next) =>
        {
            if (!drop || context.Request.Path != ImportPath + "/write") { await next(); return; }
            drop = false;
            var transport = context.Response.Body;
            await using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            try { await next(); writerStatus = context.Response.StatusCode; }
            finally { context.Response.Body = transport; }
            throw new IOException("Controlled lost native KML response after commit");
        }));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", trip.UserId);
        using var reviewReply = await client.PostAsync("/api/trips/native/review", Multipart(bytes, null, null));
        Assert.True(reviewReply.StatusCode == HttpStatusCode.OK, await reviewReply.Content.ReadAsStringAsync());
        var reviewRoot = await reviewReply.Content.ReadFromJsonAsync<JsonElement>();
        var review = reviewRoot.GetProperty("review").Deserialize<NativeImportReview>(JsonSerializerOptions.Web)!;
        var choice = review.Planning.Single(row => row.Kind == "trip" && row.Field == "planning").Choices.Single(c => c.Action == "use");
        var keep = review.Planning.First(row => row.Kind == "place").Choices.Single(c => c.Action == "keep");
        var approval = new NativeImportApproval(review.Token, [choice.Token, keep.Token]);
        using var input = Multipart(bytes, trip.Id, approval);
        var digest = await MultipartDigestAsync(input, trip.UserId);
        using var issue = await client.PostAsJsonAsync(ImportPath + "/operations",
            new { contract = TripLifecycleWire.Contract, scope = new[] { trip.Id }, requestDigest = digest });
        Assert.True(issue.StatusCode == HttpStatusCode.OK, await issue.Content.ReadAsStringAsync());
        var permit = await issue.Content.ReadFromJsonAsync<JsonElement>();

        using var lost = await SendImportAsync(client, permit, Multipart(bytes, trip.Id, approval));
        Assert.Equal(HttpStatusCode.InternalServerError, lost.StatusCode);
        Assert.Equal(200, writerStatus);
        var replaced = await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id);
        Assert.NotEqual(trip.ReplacementId, replaced.ReplacementId);
        Assert.Equal(trip.TripInstanceId, replaced.TripInstanceId);
        // A physical child rebuild preserves this logical Schedule key through the retained root.
        using var opened = await client.PostAsJsonAsync("/api/trips/planning/schedule/v1/open", new
        {
            tripId = trip.Id, trip.TripInstanceId, type = "place", place.Id, entryId = place.Planning!.Entries[0].Id
        });
        opened.EnsureSuccessStatusCode();
        var selected = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("target");
        Assert.Equal(incoming.Name, selected.GetProperty("tripName").GetString());
        using var edit = await client.PatchAsJsonAsync($"/api/trips/{trip.Id}/conditional", new
        {
            replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, trip.Id, false),
            expected = new { name = replaced.Name, notes = replaced.Notes },
            changes = new { name = "Independent owner edit", notes = "<p>Later Notes</p>" }
        });
        Assert.True(edit.StatusCode == HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
        var laterFreshness = await verify.Trips.AsNoTracking().Where(t => t.Id == trip.Id).Select(t => t.UpdatedAt).SingleAsync();
        Assert.True(laterFreshness > replaced.UpdatedAt);
        using var lookup = await SendImportAsync(client, permit);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var saved = await lookup.Content.ReadFromJsonAsync<JsonElement>();
        AssertScalarReplacement(saved, trip, replaced);
        await AssertReplacementAsync(verify, saved, trip.Id, place.Id, visit.Id, incoming.Planning);
        await AssertWaypointReplacementAsync(verify, saved, fallback.Id, deletedVia, []);
        await AssertWaypointReplacementAsync(verify, saved, custom.Id, reinsertedVia, [reinsertedVia]);
        await verify.ApiTokens.Where(row => row.UserId == trip.UserId).ExecuteDeleteAsync();
        var replacement = Guid.NewGuid().ToString("N");
        verify.ApiTokens.Add(new ApiToken { UserId = trip.UserId, User = null!, Name = "replacement", TokenHash = ApiTokenService.HashToken(replacement) });
        await verify.SaveChangesAsync();
        using var revoked = await SendImportAsync(client, permit);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", replacement);
        using var replay = await SendImportAsync(client, permit, Multipart(bytes, trip.Id, approval));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(saved.GetRawText(), await replay.Content.ReadAsStringAsync());
        var current = await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id);
        Assert.Equal("Independent owner edit", current.Name);
        Assert.Equal("<p>Later Notes</p>", current.Notes);
        Assert.Equal(laterFreshness, current.UpdatedAt);
        Assert.Equal(replaced.ReplacementId, current.ReplacementId);
        Assert.DoesNotContain(replaced.ReplacementId.ToString(), saved.GetRawText());
        using var altered = await SendImportAsync(client, permit, Multipart([.. bytes, (byte)'\n'], trip.Id, approval));
        Assert.Equal(HttpStatusCode.Conflict, altered.StatusCode);
        Assert.Equal("trip-attempt-digest-mismatch", (await altered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var reversed = approval with { Choices = approval.Choices.Reverse().ToArray() };
        using var changedOrder = await SendImportAsync(client, permit, Multipart(bytes, trip.Id, reversed));
        Assert.Equal(HttpStatusCode.Conflict, changedOrder.StatusCode);
        Assert.Equal("trip-attempt-digest-mismatch", (await changedOrder.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    /// <summary>Checks canonical values from the import commit and their bounded representation.</summary>
    private static void AssertScalarReplacement(JsonElement evidence, Trip before, Trip imported)
    {
        Assert.Equal("Imported scalar name", imported.Name);
        Assert.Equal("<p>Private imported receipt sentinel</p>", imported.Notes);
        Assert.Equal("https://example.test/import-cover.jpg", imported.CoverImageUrl);
        Assert.Equal(37.987654321, imported.CenterLat);
        Assert.Equal(23.765432198, imported.CenterLon);
        Assert.Equal(12, imported.Zoom);
        var rows = evidence.GetProperty("result").GetProperty("effects").EnumerateArray()
            .Where(row => row.GetProperty("kind").GetString() == "tripField").ToArray();
        string[] fields = ["name", "notes", "coverImage", "center", "zoom"];
        Assert.Equal(fields, rows.Select(row => row.GetProperty("field").GetString()));
        foreach (var (field, row) in fields.Zip(rows))
        {
            Assert.Equal(TripMetadataResultDigests.For(field, before), row.GetProperty("beforeDigest").GetString());
            Assert.Equal(TripMetadataResultDigests.For(field, imported), row.GetProperty("afterDigest").GetString());
        }
        Assert.DoesNotContain("Private imported receipt sentinel", evidence.GetRawText());
        Assert.DoesNotContain("<kml", evidence.GetRawText());
    }

    /// <summary>Confirms physical deletion and insertion evidence independently of the final same-ID route.</summary>
    private static async Task AssertWaypointReplacementAsync(ApplicationDbContext db, JsonElement evidence,
        Guid segment, Guid deletedVia, Guid[] insertedVias)
    {
        var persisted = await db.Segments.AsNoTracking().Include(row => row.Waypoints).SingleAsync(row => row.Id == segment);
        Assert.Equal(insertedVias, persisted.Waypoints.OrderBy(row => row.Position).Select(row => row.PlaceId));
        var effect = evidence.GetProperty("result").GetProperty("effects").EnumerateArray()
            .Single(row => row.GetProperty("kind").GetString() == "segment" && row.GetProperty("id").GetGuid() == segment);
        Assert.Equal("retained", effect.GetProperty("logical").GetString());
        var waypoints = effect.GetProperty("route").GetProperty("waypoints").EnumerateArray();
        Assert.Equal(insertedVias, waypoints.Select(row => row.GetProperty("placeId").GetGuid()));
        var replacement = effect.GetProperty("waypointReplacement");
        Assert.Equal(deletedVia, Assert.Single(replacement.GetProperty("deletedPlaceIds").EnumerateArray()).GetGuid());
        Assert.Equal(insertedVias, replacement.GetProperty("insertedPlaceIds").EnumerateArray().Select(row => row.GetGuid()));
    }

    /// <summary>The protected Web importer accepts generic KML while the bearer endpoint keeps native-only scope.</summary>
    [PostgresFact]
    public async Task LifecycleImport_GenericCreatesOnlyThroughWeb()
    {
        var user = await fixture.CreateUserAsync();
        await using var verify = fixture.CreateContext();
        verify.ApiTokens.Add(new ApiToken { UserId = user.Id, User = null!, Name = "native import", TokenHash = ApiTokenService.HashToken(user.Id) });
        await verify.SaveChangesAsync();
        await using var app = await StartLifecycleImportHostAsync(verify);
        using var web = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(web, app.Services, user.Id);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(web);
        web.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
        using var bearer = app.GetTestClient();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Id);
        const string webPath = "/api/trip-lifecycle/web/kml-import";
        var file = """
            <kml xmlns="http://www.opengis.net/kml/2.2"><Document><name>Athens</name>
            <Placemark><name>Pin</name><Point><coordinates>23,37,0</coordinates></Point></Placemark></Document></kml>
            """u8.ToArray();
        using var webInput = Multipart(file, null, null, protectedInput: true);
        using var bearerInput = Multipart(file, null, null, protectedInput: true);
        // A trusted Planning-only proxy still cannot admit the protected lifecycle writer.
        web.DefaultRequestHeaders.Remove("X-Wayfarer-Verified-Trip-Ingress");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "5");
        using var floorFiveInput = Multipart(file, null, null, protectedInput: true);
        var digest = await MultipartDigestAsync(floorFiveInput, user.Id, "web");
        using var upgrade = await web.PostAsJsonAsync(webPath + "/operations",
            new { contract = TripLifecycleWire.Contract, scope = new Guid?[] { null }, requestDigest = digest });
        Assert.Equal(HttpStatusCode.Conflict, upgrade.StatusCode);
        Assert.Equal("trip-write-upgrade-required", (await upgrade.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        web.DefaultRequestHeaders.Remove("X-Wayfarer-Verified-Trip-Ingress");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
        var webPermit = await IssueCreateImportAsync(web, webPath, webInput, "web", user.Id);
        var bearerPermit = await IssueCreateImportAsync(bearer, ImportPath, bearerInput, "bearer", user.Id);
        using var forbidden = await SendImportAsync(bearer, bearerPermit, Multipart(file, null, null, protectedInput: true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forbidden.StatusCode);
        Assert.False(await verify.Trips.AnyAsync(trip => trip.UserId == user.Id));
        using var accepted = await SendImportAsync(web, webPermit, Multipart(file, null, null, protectedInput: true), webPath);
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        var evidence = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        var saved = evidence.GetProperty("result");
        Assert.Equal("generic", saved.GetProperty("formatClass").GetString());
        Assert.True(await verify.Trips.AnyAsync(trip => trip.Id == saved.GetProperty("tripId").GetGuid() && !trip.IsPublic));

        // A new cookie for the same account can look up the earlier import without uploading anything.
        using var manager = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(manager, app.Services, user.Id, "Manager");
        using var recovered = await SendImportAsync(manager, webPermit, path: webPath);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(evidence.GetRawText(), await recovered.Content.ReadAsStringAsync());
        using var confirmation = await manager.GetAsync($"/User/Trip/DeleteConfirmation/{saved.GetProperty("tripId").GetGuid():D}");
        Assert.Equal(HttpStatusCode.Forbidden, confirmation.StatusCode);
        using var recoveryPage = await manager.GetAsync("/User/Trip/SaveRecovery");
        Assert.Equal(HttpStatusCode.OK, recoveryPage.StatusCode);
        Assert.True(recoveryPage.Headers.CacheControl?.Private);
        Assert.True(recoveryPage.Headers.CacheControl?.NoStore);
        Assert.Contains("data-read-only", await recoveryPage.Content.ReadAsStringAsync());

        var other = await fixture.CreateUserAsync();
        using var otherAccount = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(otherAccount, app.Services, other.Id, "Manager");
        using var denied = await SendImportAsync(otherAccount, webPermit, path: webPath);
        Assert.False(denied.IsSuccessStatusCode);
        Assert.DoesNotContain("historicalOutcome", await denied.Content.ReadAsStringAsync());
        Assert.Equal(1, await verify.Trips.CountAsync(trip => trip.UserId == user.Id));
    }

    /// <summary>Starts the real application route and upload policies with a test transport size feature.</summary>
    private Task<WebApplication> StartLifecycleImportHostAsync(ApplicationDbContext verify, Action<WebApplication>? fault = null)
    {
        var settings = new ApplicationSettings { UploadSizeLimitMB = 10 };
        return IdentityRouteHost.StartAsync(verify, CreateTestDirectory(), services =>
        {
            services.AddScoped(_ => fixture.CreateContext());
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new Factory(fixture));
            services.AddSingleton(Mock.Of<IIconColorProvider>());
            // Exercise the real Google download alongside the protected Auto upload.
            services.AddScoped<ITripExportService>(s => new TripExportService(s.GetRequiredService<ApplicationDbContext>(),
                null!, s.GetRequiredService<IHttpContextAccessor>(), null!, null!,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<TripExportService>.Instance,
                s.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), null!, null!));
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton(Mock.Of<IApplicationSettingsService>(s => s.GetSettings() == settings));
        }, configureApp: fault, configureAuthorized: host =>
        {
            host.Use(async (context, next) =>
            {
                context.Features.Set<IHttpMaxRequestBodySizeFeature>(new WritableUploadLimit());
                await next();
            });
            host.UseMiddleware<UserFileUploadMiddleware>();
        });
    }

    /// <summary>Issues a create import with the explicit null destination slot.</summary>
    private static async Task<JsonElement> IssueCreateImportAsync(HttpClient client, string path, MultipartFormDataContent body,
        string adapter, string subject)
    {
        var digest = await MultipartDigestAsync(body, subject, adapter);
        using var issued = await client.PostAsJsonAsync(path + "/operations",
            new { contract = TripLifecycleWire.Contract, scope = new Guid?[] { null }, requestDigest = digest });
        Assert.True(issued.StatusCode == HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
        return await issued.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Confirms exact private choices and the two physical association effects in both the store and receipt.</summary>
    private static async Task AssertReplacementAsync(ApplicationDbContext db, JsonElement evidence, Guid trip, Guid place, Guid visit,
        PlanningAggregate? expected)
    {
        var result = evidence.GetProperty("result");
        Assert.Equal("importReplaced", result.GetProperty("outcome").GetString());
        Assert.Equal(trip, result.GetProperty("tripId").GetGuid());
        var effects = result.GetProperty("effects").EnumerateArray().ToArray();
        var row = effects.Single(e => e.GetProperty("kind").GetString() == "place" && e.GetProperty("id").GetGuid() == place);
        Assert.Equal("retained", row.GetProperty("logical").GetString());
        Assert.True(row.GetProperty("physicallyDeleted").GetBoolean() && row.GetProperty("physicallyInserted").GetBoolean());
        Assert.Contains(effects, e => e.GetProperty("kind").GetString() == "choice" && e.GetProperty("action").GetString() == "use");
        Assert.Equal(1, effects.Single(e => e.GetProperty("kind").GetString() == "visitUnlinks").GetProperty("count").GetInt32());
        Assert.Equal(1, effects.Single(e => e.GetProperty("kind").GetString() == "candidateDeletes").GetProperty("count").GetInt32());
        Assert.Null(await db.PlaceVisitEvents.Where(v => v.Id == visit).Select(v => v.PlaceId).SingleAsync());
        Assert.False(await db.PlaceVisitCandidates.AnyAsync(candidate => candidate.PlaceId == place));
        Assert.True(PlanningCodec.Equal(expected, await db.Trips.Where(t => t.Id == trip).Select(t => t.Planning).SingleAsync()));
    }

    /// <summary>Uses a fresh boundary on each dispatch while retaining the same transport-independent fields.</summary>
    private static MultipartFormDataContent Multipart(byte[] bytes, Guid? target, NativeImportApproval? approval, bool protectedInput = false)
    {
        var content = new MultipartFormDataContent();
        if (target.HasValue || protectedInput) content.Add(new StringContent(TripLifecycleWire.Contract), "receiptContract");
        if (target.HasValue)
        {
            content.Add(new StringContent("Upsert"), "mode");
            content.Add(new StringContent(target.Value.ToString("D")), "targetTripId");
            content.Add(new StringContent(approval!.Token), "reviewToken");
            foreach (var choice in approval.Choices) content.Add(new StringContent(choice), "choices");
        }
        content.Add(new ByteArrayContent(bytes), "file", "native.kml");
        return content;
    }

    /// <summary>Reads exact incoming file and text frames to construct the matching permit request.</summary>
    private static async Task<string> MultipartDigestAsync(MultipartFormDataContent content, string subject, string adapter = "bearer")
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = content.Headers.ContentType!.ToString();
        context.Request.Body = await content.ReadAsStreamAsync();
        var input = await TripLifecycleMultipart.ReadAsync(context.Request, new FormOptions(), default);
        return TripLifecycleWire.Digest("kml-import", adapter, subject, "multipart", [input.Target], input.Frames);
    }

    /// <summary>Sends the frozen proof with either bytes or a lookup-only request.</summary>
    private static async Task<HttpResponseMessage> SendImportAsync(HttpClient client, JsonElement permit, MultipartFormDataContent? body = null, string path = ImportPath)
    {
        using var request = body == null
            ? new HttpRequestMessage(HttpMethod.Get, path + "/operations/" + permit.GetProperty("operationId").GetGuid())
            : new HttpRequestMessage(HttpMethod.Post, path + "/write") { Content = body };
        request.Headers.Add(TripMetadataIdentity.ProofHeader, permit.GetProperty("proof").GetString());
        return await client.SendAsync(request);
    }

    /// <summary>Provides the request-size feature normally supplied by Kestrel to the actual upload middleware.</summary>
    private sealed class WritableUploadLimit : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;
        public long? MaxRequestBodySize { get; set; }
    }
}
