using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Wayfarer.Models;
using Wayfarer.Models.LocationProviders;
using Wayfarer.Services;
using Wayfarer.Services.ExternalRouting;
using Wayfarer.Services.LocationProviders;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Controllers;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Services;

public sealed partial class PersonalRouteSavePostgresTests
{
    /// <summary>Routes a hosted same-Save Manual choice, provenance receipt and exact no-contact Reset on both adapters.</summary>
    [PostgresFact]
    public async Task Receipt_HostedManualRetainsExactProviderEstimateAcrossBothAdapters()
    {
        var user = await fixture.CreateUserAsync();
        var protection = new EphemeralDataProtectionProvider();
        var credentials = CredentialTestFactory.Create(protection);
        var seed = await SeedAsync(user.Id, credentials);
        await using var db = fixture.CreateContext();
        db.ApiTokens.Add(new ApiToken { UserId = user.Id, User = null!, Name = "Segment receipt", TokenHash = ApiTokenService.HashToken(user.Id) });
        await db.SaveChangesAsync();
        var clock = new ProposalClock();
        var provider = new CountingDurationProvider(12.1254329);
        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddScoped(_ => fixture.CreateContext());
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new ReceiptContexts(fixture));
            services.AddSingleton(sp => new ExternalRouteProposalContextService(sp.GetRequiredService<IDataProtectionProvider>(), clock));
            services.AddSingleton(Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton(Mock.Of<IIconColorProvider>());
            services.AddSingleton(Mock.Of<IWebHostEnvironment>(env => env.WebRootPath == Directory.GetCurrentDirectory()));
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ITripEditorGeocodeSearchService>());
            services.AddScoped(sp => new AuthoritativeRoutingProviderResolver(sp.GetRequiredService<ApplicationDbContext>(), credentials));
        });
        var persistentProtection = app.Services.GetRequiredService<IDataProtectionProvider>();
        var tokens = new SegmentAggregateTokenService(persistentProtection);
        var contexts = app.Services.GetRequiredService<ExternalRouteProposalContextService>();
        var segment = await SegmentReceiptEffects.ReadAsync(db, seed.SegmentId, default);
        var generated = await GenerateForReceiptAsync(db, credentials, user.Id, segment, tokens, contexts, provider);
        using var web = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(web, app.Services, user.Id);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(web);
        web.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "4");
        using var bearer = app.GetTestClient();
        bearer.DefaultRequestHeaders.Authorization = new("Bearer", user.Id);
        var editor = $"/api/trips/{seed.TripId}/editor";
        var saveRoute = $"{editor}/segments/{seed.SegmentId}/receipt";
        var bearerRoute = $"/api/trips/{seed.TripId}/conditional/segments/{seed.SegmentId}/duration/receipt";
        var originalDuration = new SegmentReceiptTokens(persistentProtection, TimeProvider.System);
        var durationToken = JsonSerializer.SerializeToElement(SegmentDuration.Original(segment, originalDuration))
            .GetProperty("durationToken").GetString();
        var save = await HostedBodyAsync(segment, tokens, generated, new { kind = "setManual", minutes = 1.125 }, durationToken);
        save["replacementBase"] = await ReplacementAsync(segment.Id);
        var specification = new TripMetadataIdentity(TripMetadataIdentity.SegmentVersion, user.Id, "web", "segment-save",
            seed.TripId, "", Guid.Empty, default) { Target = new("segment", seed.SegmentId) };
        var body = JsonSerializer.Serialize(save, JsonSerializerOptions.Web);
        var permit = await TripMetadataReceiptHttp.IssueTypedAsync(web, specification, saveRoute, body);
        using (var lost = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Put, saveRoute, permit, body))
            Assert.True(lost.StatusCode == HttpStatusCode.OK, await lost.Content.ReadAsStringAsync());

        var lookup = saveRoute + "/operations/" + permit.GetProperty("operationId").GetString();
        using var history = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Get, lookup, permit, null);
        var original = await history.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("applied", original.GetProperty("state").GetString());
        var result = original.GetProperty("result");
        Assert.Equal(generated.ProposalId, result.GetProperty("routeApplication").GetProperty("proposalId").GetGuid());
        Assert.Equal(9, result.GetProperty("segment").GetProperty("provenanceDigests").EnumerateObject().Count());
        AssertSavedDuration(result, "680000000", "Manual", "121254330");
        Assert.Equal("Committed Notes", (await SegmentReceiptEffects.ReadAsync(db, seed.SegmentId, default)).Notes);

        await ResetAndRepeatAsync(web, bearer, seed, user.Id, editor, bearerRoute, saveRoute, tokens);
        await CheckProposalRefreshAsync(db, credentials, web, segment.Id, saveRoute, specification, tokens, contexts);
        clock.Now = generated.ExpiresAt.AddTicks(1);
        using var replay = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Put, saveRoute, permit, body);
        Assert.True(JsonElement.DeepEquals(original, await replay.Content.ReadFromJsonAsync<JsonElement>()));
        using var substitution = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Put, saveRoute, permit, body + " ");
        Assert.NotEqual(HttpStatusCode.OK, substitution.StatusCode);
        Assert.Equal(1, provider.Calls);
    }

    /// <summary>Verifies bearer Reset, then Web Set and Reset with the unchanged stored-route dialect.</summary>
    private async Task ResetAndRepeatAsync(HttpClient web, HttpClient bearer, SeededAuthority seed, string subject,
        string editor, string bearerRoute, string saveRoute, SegmentAggregateTokenService tokens)
    {
        var originals = await bearer.GetFromJsonAsync<JsonElement>($"/api/trips/{seed.TripId}/conditional/segments/originals");
        var duration = originals.GetProperty("segments")[0].GetProperty("duration");
        Assert.Equal("providerRetained", duration.GetProperty("savedInputs").GetString());
        var payload = new
        {
            expected = new { durationToken = duration.GetProperty("durationToken").GetString() },
            change = new { kind = "resetAutomatic" }
        };
        var response = await SendReceiptAsync(bearer, subject, seed, "bearer", "segment-duration", HttpMethod.Patch, bearerRoute, payload);
        AssertSavedDuration(response.GetProperty("result"), "121254330", "Automatic", "121254330");

        await using var db = fixture.CreateContext();
        foreach (var change in new object[] { new { kind = "setManual", minutes = 2d }, new { kind = "resetAutomatic" } })
        {
            var segment = await SegmentReceiptEffects.ReadAsync(db, seed.SegmentId, default);
            using var owner = await web.GetAsync(editor);
            Assert.True(owner.StatusCode == HttpStatusCode.OK, await owner.Content.ReadAsStringAsync());
            Assert.Equal("4", owner.Headers.GetValues("X-Wayfarer-Trip-Dispatch").Single());
            var graph = await owner.Content.ReadFromJsonAsync<JsonElement>();
            var control = graph.GetProperty("segmentReceiptOriginals").GetProperty("durations").GetProperty(seed.SegmentId.ToString());
            var value = await HostedBodyAsync(segment, tokens, null, change, control.GetProperty("durationToken").GetString(), notes: false);
            var permit = await TripMetadataReceiptHttp.IssueTypedAsync(web,
                new(TripMetadataIdentity.SegmentVersion, subject, "web", "segment-save", seed.TripId, "", default, default)
                { Target = new("segment", seed.SegmentId) }, saveRoute, value.ToJsonString());
            using var reply = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Put, saveRoute, permit, value.ToJsonString());
            Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync());
        }
        var saved = await SegmentReceiptEffects.ReadAsync(db, seed.SegmentId, default);
        Assert.Equal(121254330, saved.EstimatedDuration?.Ticks);
        Assert.Equal(121254330, saved.ProviderAutomaticTicks);
    }

    /// <summary>An identical route refresh supplies a new Automatic value, then absence explicitly clears it.</summary>
    private async Task CheckProposalRefreshAsync(ApplicationDbContext db, PersonalProviderCredentialService credentials,
        HttpClient web, Guid segmentId, string route, TripMetadataIdentity identity, SegmentAggregateTokenService tokens,
        ExternalRouteProposalContextService contexts)
    {
        var original = await SegmentReceiptEffects.ReadAsync(db, segmentId, default);
        var line = SegmentReceiptEffects.GeometryDigest(original.RouteGeometry);
        var provider = new CountingDurationProvider(30.1254329);
        var proposal = await GenerateForReceiptAsync(db, credentials, original.UserId, original, tokens, contexts, provider);
        var body = (await HostedBodyAsync(original, tokens, proposal, null, notes: false)).ToJsonString();
        var permit = await TripMetadataReceiptHttp.IssueTypedAsync(web, identity, route, body);
        using var refreshed = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Put, route, permit, body);
        Assert.True(refreshed.IsSuccessStatusCode, await refreshed.Content.ReadAsStringAsync());
        var result = (await refreshed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
        AssertSavedDuration(result, "301254330", "Automatic", "301254330");
        Assert.Equal(line, result.GetProperty("segment").GetProperty("route").GetProperty("storedDigest").GetString());
        Assert.Equal(1, provider.Calls);

        var latest = await SegmentReceiptEffects.ReadAsync(db, segmentId, default);
        var missing = new CountingDurationProvider(null);
        proposal = await GenerateForReceiptAsync(db, credentials, latest.UserId, latest, tokens, contexts, missing);
        body = (await HostedBodyAsync(latest, tokens, proposal, null, notes: false)).ToJsonString();
        permit = await TripMetadataReceiptHttp.IssueTypedAsync(web, identity, route, body);
        using var cleared = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Put, route, permit, body);
        Assert.True(cleared.IsSuccessStatusCode, await cleared.Content.ReadAsStringAsync());
        var clearedSegment = (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result").GetProperty("segment");
        Assert.Equal(JsonValueKind.Null, clearedSegment.GetProperty("estimatedDurationTicks").ValueKind);
        Assert.Equal(JsonValueKind.Null, clearedSegment.GetProperty("durationBasis").GetProperty("providerAutomaticTicks").ValueKind);
        Assert.Equal(1, missing.Calls);
    }

    /// <summary>Uses the existing controlled provider generator with the exact locked editor original.</summary>
    private static async Task<ExternalRouteProposalDto> GenerateForReceiptAsync(ApplicationDbContext db,
        PersonalProviderCredentialService credentials, string owner, Segment segment, SegmentAggregateTokenService tokens,
        ExternalRouteProposalContextService contexts, IProviderRouteClient provider)
    {
        var generator = new ExternalRouteProposalGenerator(db, tokens, provider, new ControlledGeometryValidator(),
            contexts, new RoutingRequestBudget(), new(db, credentials));
        var generated = await generator.GenerateAsync(owner, segment.TripId, segment.Id,
            tokens.IssueRoute(owner, segment.TripId, segment), "drive", default, independentRoute: true);
        Assert.True(generated.Succeeded, generated.ErrorCode);
        return generated.Proposal!;
    }

    /// <summary>Builds the strict full Save dialect with SQL-precision anchor originals.</summary>
    private async Task<JsonObject> HostedBodyAsync(Segment segment, SegmentAggregateTokenService tokens,
        ExternalRouteProposalDto? proposal, object? change, string? durationToken = null, bool notes = true)
    {
        using var source = await BodyAsync(segment.Id, "unused", proposal);
        var value = (await JsonNode.ParseAsync(source))!.AsObject();
        value.Remove("notesHtml");
        value.Remove("aggregateConcurrencyToken");
        value["contract"] = "segment-route-notes-1";
        value["originalRouteToken"] = tokens.IssueRoute(segment.UserId, segment.TripId, segment);
        if (notes)
        {
            value["expected"] = JsonSerializer.SerializeToNode(new { notesHtml = segment.Notes });
            value["changes"] = JsonSerializer.SerializeToNode(new { notesHtml = "Committed Notes" });
        }
        if (value["route"] == null && segment.RouteGeometry != null) throw new InvalidOperationException();
        var expected = JsonSerializer.SerializeToNode(new
        {
            anchors = SegmentReceiptEffects.Anchors(segment).Select(SegmentReceiptEffects.Anchor)
        }, JsonSerializerOptions.Web)!.AsObject();
        if (change != null)
        {
            value["durationChange"] = JsonSerializer.SerializeToNode(change);
            expected["durationToken"] = durationToken ?? throw new InvalidOperationException("Duration original is required.");
        }
        return new() { ["receiptContract"] = TripMetadataIdentity.SegmentVersion, ["expected"] = expected, ["value"] = value };
    }

    /// <summary>Routes a complete typed operation and retains the correlated response.</summary>
    private static async Task<JsonElement> SendReceiptAsync(HttpClient client, string subject, SeededAuthority seed,
        string adapter, string kind, HttpMethod method, string route, object payload)
    {
        var identity = new TripMetadataIdentity(TripMetadataIdentity.SegmentVersion, subject, adapter, kind, seed.TripId, "", default, default)
        {
            Target = new("segment", seed.SegmentId)
        };
        using var reply = await TripMetadataReceiptHttp.DispatchTypedAsync(client, identity, method, route, JsonSerializer.Serialize(payload));
        Assert.True(reply.IsSuccessStatusCode, await reply.Content.ReadAsStringAsync());
        return await reply.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Verifies the independent current active measurement and retained provider estimate in one receipt.</summary>
    private static void AssertSavedDuration(JsonElement result, string ticks, string source, string basis)
    {
        var segment = result.GetProperty("segment");
        Assert.Equal(ticks, segment.GetProperty("estimatedDurationTicks").GetString());
        Assert.Equal(source, segment.GetProperty("estimatedDurationSource").GetString());
        Assert.Equal(basis, segment.GetProperty("durationBasis").GetProperty("providerAutomaticTicks").GetString());
        Assert.Matches("^sha256:[0-9a-f]{64}$", segment.GetProperty("durationBasis").GetProperty("providerRouteDigest").GetString()!);
    }

    /// <summary>Gives Serializable execution a second connection to the same migrated PostgreSQL fixture.</summary>
    private sealed class ReceiptContexts(PostgresMigrationTestFixture fixture) : IDbContextFactory<ApplicationDbContext>
    {
        /// <inheritdoc />
        public ApplicationDbContext CreateDbContext() => fixture.CreateContext();
    }

    /// <summary>Counts the only provider call in the generation and Save workflow.</summary>
    private sealed class CountingDurationProvider(double? seconds) : IProviderRouteClient
    {
        internal int Calls { get; private set; }

        /// <inheritdoc />
        public Task<ProviderRouteResult> RouteAsync(ResolvedRoutingProviderExecution execution, IReadOnlyList<RouteCoordinate> anchors,
            Func<CancellationToken, Task<bool>> validateAuthority, CancellationToken token)
        {
            Calls++;
            return new ControlledRouteClient(seconds).RouteAsync(execution, anchors, validateAuthority, token);
        }
    }
}
