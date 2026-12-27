using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Wayfarer.Models;
using Wayfarer.Models.Dtos.Editor;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Tests.Services;
using Wayfarer.Util;
using Xunit;
using Xunit.Abstractions;

namespace Wayfarer.Tests.Controllers;

/// <summary>Routed PostgreSQL contracts for paired Segment Notes and the retained complete aggregate writer.</summary>
[Collection(PostgresImportTestCollection.Name)]
public sealed partial class SegmentConditionalPostgresTests(PostgresImportTestFixture fixture, ITestOutputHelper output) : TestBase
{
    private readonly Mock<ICacheWarmupScheduler> _warmup = new();

    /// <summary>Retained F1 protected-first counterexample now requires refusal with every stored field intact.</summary>
    [PostgresFact]
    public async Task SegmentRetainedBearerRejectsAfterProtectedNotes()
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        using var bearer = Bearer(app, seed.UserId);
        var original = await PublishedAsync(app, seed);
        using var first = await PatchAsync(web, seed, true, original.NotesHtml, "Protected committed Notes");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await using var before = fixture.CreateContext();
        var protectedRow = await before.Segments.AsNoTracking().SingleAsync(s => s.Id == seed.SegmentId);
        var protectedValues = before.Entry(protectedRow).CurrentValues.Clone();
        var protectedStamp = await before.Trips.AsNoTracking().Where(t => t.Id == seed.TripId).Select(t => t.UpdatedAt).SingleAsync();
        using var second = await bearer.PutAsJsonAsync($"/api/trips/segments/{seed.SegmentId}", new { notes = original.NotesHtml });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var rejection = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("mutation-originals-required", rejection.GetProperty("code").GetString());
        await using var verify = fixture.CreateContext();
        var stored = await verify.Segments.AsNoTracking().SingleAsync(s => s.Id == seed.SegmentId);
        Assert.Equal("Protected committed Notes", stored.Notes);
        var storedValues = verify.Entry(stored).CurrentValues;
        foreach (var property in protectedValues.Properties)
            Assert.Equal(protectedValues[property], storedValues[property]);
        Assert.Equal(protectedStamp, await verify.Trips.AsNoTracking().Where(t => t.Id == seed.TripId).Select(t => t.UpdatedAt).SingleAsync());
    }

    /// <summary>Either protected adapter rejects a stale same-field base with zero SQL writes, then accepts an explicitly adopted base.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PairedNotes_StaleRejectsAndReviewedRetrySucceeds(bool webFirst)
    {
        var seed = await SeedAsync();
        var probe = new SegmentProbe();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, probe);
        using var web = await WebAsync(app, seed.UserId);
        using var bearer = Bearer(app, seed.UserId);
        var dto = await PublishedAsync(app, seed);
        using var first = await PatchAsync(webFirst ? web : bearer, seed, webFirst, dto.NotesHtml, "First notes");
        Assert.True(first.StatusCode == HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        Assert.Equal(2, probe.Updates.Count);
        var before = await SnapshotAsync(seed);
        using var stale = await PatchAsync(webFirst ? bearer : web, seed, !webFirst, dto.NotesHtml, "Stale notes");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("mutation-base-stale", await stale.Content.ReadAsStringAsync());
        Assert.Equal(before, await SnapshotAsync(seed));
        Assert.Equal(2, probe.Updates.Count);
        using var retry = await PatchAsync(webFirst ? bearer : web, seed, !webFirst, "First notes", "Reviewed notes");
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await using var verify = fixture.CreateContext();
        Assert.Equal("Reviewed notes", (await ReadAsync(verify, seed)).Notes);
        Assert.Empty(_warmup.Invocations);
        foreach (var sql in probe.Updates) output.WriteLine(sql);
    }

    /// <summary>Independent Segment Notes survive in either adapter order without replacing sibling order or root scalars.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisjointSegmentNotes_PreserveBoth(bool webFirst)
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        var second = new Segment { Id = Guid.NewGuid(), TripId = seed.TripId, UserId = seed.UserId, Notes = null, DisplayOrder = 2 };
        db.Segments.Add(second);
        await db.SaveChangesAsync();
        var other = seed with { SegmentId = second.Id };
        await using var app = await StartAsync(db);
        using var web = await WebAsync(app, seed.UserId);
        using var bearer = Bearer(app, seed.UserId);
        async Task Save(bool isWeb)
        {
            using var response = await PatchAsync(isWeb ? web : bearer, isWeb ? seed : other, isWeb,
                isWeb ? "original notes" : null, isWeb ? "Web notes" : "Mobile notes");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        await Save(webFirst);
        await Save(!webFirst);
        await using var verify = fixture.CreateContext();
        Assert.Equal("Web notes", (await ReadAsync(verify, seed)).Notes);
        Assert.Equal("Mobile notes", (await verify.Segments.FindAsync(second.Id))!.Notes);
        Assert.Equal(2, (await verify.Segments.FindAsync(second.Id))!.DisplayOrder);
    }

    /// <summary>Uses the existing scoped Identity host and genuine tokens/cookies; external work stays mocked.</summary>
    private Task<WebApplication> StartAsync(ApplicationDbContext db, params IInterceptor[] interceptors) =>
        IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddScoped(_ => fixture.CreateContext(interceptors));
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new ManagedImportTestScope.Contexts(fixture));
            services.AddSingleton(_warmup.Object);
            services.AddSingleton(Mock.Of<IIconColorProvider>());
            services.AddSingleton(Mock.Of<IWebHostEnvironment>(env => env.WebRootPath == Directory.GetCurrentDirectory()));
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ITripEditorGeocodeSearchService>());
        });

    /// <summary>Installs the real User-role cookie, antiforgery pair and current Web dispatch version.</summary>
    private static async Task<HttpClient> WebAsync(WebApplication app, string userId)
    {
        var client = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, userId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        IdentityRouteHost.UseTripDispatchV4(client);
        return client;
    }

    /// <summary>Uses only the incoming hashed credential, independent of cookie identity.</summary>
    private static HttpClient Bearer(WebApplication app, string userId)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", userId);
        return client;
    }

    /// <summary>Seeds the established routed custom route, ordered waypoints, manual measurements and durable provider provenance.</summary>
    private async Task<SegmentSeed> SeedAsync()
    {
        var seed = await new TripEditorSegmentMutationPostgresTestSupport(fixture).SeedAsync();
        await using var db = fixture.CreateContext();
        db.ApiTokens.Add(new ApiToken { UserId = seed.UserId, User = null!, Name = "853 Slice 6", TokenHash = ApiTokenService.HashToken(seed.UserId) });
        await db.SaveChangesAsync();
        var segment = await SegmentReceiptEffects.WithRoute(db.Segments).AsTracking().SingleAsync(s => s.Id == seed.SegmentId);
        new SegmentRouteProvenance("geoapify", "persistent", "walk", DateTimeOffset.UtcNow, "Provider attribution", "[]",
            seed.FirstProfileId, Guid.NewGuid(), 3).ApplyTo(segment);
        var providerTicks = SegmentProviderDuration.NormalizeTicks(5_600);
        SegmentProviderDuration.Assign(segment, providerTicks);
        Assert.Equal(providerTicks, SegmentProviderDuration.QualifiedTicks(segment));
        await db.SaveChangesAsync();
        return seed;
    }

    /// <summary>Reads the actual published state, including server-issued opaque token and nullable original evidence.</summary>
    private static async Task<EditorSegmentDto> PublishedAsync(WebApplication app, SegmentSeed seed) =>
        (await PublishedStateAsync(app, seed)).SegmentsById[seed.SegmentId!.Value];

    /// <summary>Reads the Segment drafts and their receipt originals in one owner snapshot.</summary>
    private static async Task<EditorTripStateDto> PublishedStateAsync(WebApplication app, SegmentSeed seed)
    {
        using var client = await WebAsync(app, seed.UserId);
        client.DefaultRequestHeaders.Add("X-Wayfarer-Trip-Replacement", "1");
        return (await client.GetFromJsonAsync<EditorTripStateDto>($"/api/trips/{seed.TripId}/editor"))!;
    }

    /// <summary>Locates the Segment in the authenticated Web editor.</summary>
    private static string WebUrl(Guid tripId, Guid segmentId) => $"/api/trips/{tripId}/editor/segments/{segmentId}";

    /// <summary>Locates the retained bearer Notes endpoint.</summary>
    private static string BearerPatchUrl(SegmentSeed seed) => $"/api/trips/{seed.TripId}/conditional/segments/{seed.SegmentId}";

    /// <summary>Binds the Web permit to the exact Segment and write kind.</summary>
    private static TripMetadataIdentity WebIdentity(string userId, Guid tripId, Guid segmentId, string kind) =>
        new(TripMetadataIdentity.SegmentVersion, userId, "web", kind, tripId, "", default, default)
            { Target = new("segment", segmentId) };

    /// <summary>Serializes independently present original Notes including null, with adapter-specific field spelling.</summary>
    private static string NotesPayload(bool web, string? original, string? desired, string replacementBase) =>
        JsonSerializer.Serialize(new
        {
            replacementBase,
            expected = new Dictionary<string, object?> { [web ? "notesHtml" : "notes"] = original },
            changes = new Dictionary<string, object?> { [web ? "notesHtml" : "notes"] = desired }
        });

    /// <summary>Submits a protected Web receipt or the independent retained bearer PATCH.</summary>
    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, SegmentSeed seed, bool web, string? original, string? desired)
    {
        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, seed.TripId, web);
        var body = NotesPayload(web, original, desired, replacementBase);
        if (!web) return await client.PatchAsync(BearerPatchUrl(seed), new StringContent(body, Encoding.UTF8, "application/json"));
        var id = seed.SegmentId!.Value;
        return await TripMetadataReceiptHttp.DispatchTypedAsync(client, WebIdentity(seed.UserId, seed.TripId, id, "segment-fields"),
            HttpMethod.Patch, WebUrl(seed.TripId, id) + "/conditional/receipt", body);
    }

    /// <summary>Issues a Notes permit before the test starts blocking the protected write.</summary>
    private static async Task<(JsonElement Permit, Func<Task<HttpResponseMessage>> Send)> PrepareWebNotesAsync(HttpClient client, string userId,
        Guid tripId, Guid segmentId, string? original, string desired) =>
        await TripMetadataReceiptHttp.PrepareCorrelatedAsync(client, WebIdentity(userId, tripId, segmentId, "segment-fields"),
            HttpMethod.Patch, WebUrl(tripId, segmentId) + "/conditional/receipt", NotesPayload(true, original, desired, await TripMetadataReceiptHttp.ComparisonAsync(client, tripId, true)));

    /// <summary>Checks that a Segment refusal settles the issued operation with no future effects.</summary>
    private static async Task<JsonElement> AssertTerminalRefusalAsync(HttpResponseMessage response, JsonElement permit, int status, string code)
    {
        var receipt = await TripMetadataReceiptHttp.EvidenceAsync(response, permit, "terminalUnapplied", status);
        Assert.Equal(code, receipt.GetProperty("code").GetString());
        Assert.Equal("unapplied", receipt.GetProperty("historicalOutcome").GetString());
        Assert.False(receipt.GetProperty("futureEffects").GetBoolean());
        return receipt;
    }

    /// <summary>Loads fresh persisted values rather than identity-map state.</summary>
    private static Task<Segment> ReadAsync(ApplicationDbContext db, SegmentSeed seed) =>
        TripEditorSegmentMutationPostgresTestSupport.ReadAsync(db, seed.SegmentId!.Value);

    /// <summary>Captures every Segment scalar, waypoint physical version and unrelated Trip scalar for zero-write assertions.</summary>
    private async Task<string> SnapshotAsync(SegmentSeed seed)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("""
            SELECT jsonb_build_object('segment', to_jsonb(s) - 'Notes', 'notes', s."Notes", 'version', s.xmin::text,
              'waypoints', (SELECT jsonb_agg(to_jsonb(w) || jsonb_build_object('version', w.xmin::text) ORDER BY w."Position")
                FROM "SegmentWaypoints" w WHERE w."SegmentId" = s."Id"), 'trip', to_jsonb(t))::text
            FROM "Segments" s JOIN "Trips" t ON t."Id" = s."TripId" WHERE s."Id" = $1
            """, connection);
        command.Parameters.AddWithValue(seed.SegmentId!.Value);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
