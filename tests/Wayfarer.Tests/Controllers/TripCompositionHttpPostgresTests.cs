using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

/// <summary>Real routed lifecycle authority, antiforgery, mobile bearer transport and public/private boundaries.</summary>
[Collection(PostgresImportTestCollection.Name)]
public sealed partial class TripCompositionHttpPostgresTests(PostgresImportTestFixture fixture) : TestBase
{
    [PostgresFact]
    public async Task CookieAndBearerResumeSameCWithoutPublicWorkspaceOrPlanningFreshness()
    {
        var owner = await fixture.CreateUserAsync(); var foreign = await fixture.CreateUserAsync();
        await using var db = fixture.CreateContext();
        var a = new Trip { Id = Guid.NewGuid(), UserId = owner.Id, Name = "Private A" };
        var b = new Trip { Id = Guid.NewGuid(), UserId = foreign.Id, Name = "Reusable B", IsPublic = true, ContributionPolicy = "CC-BY-4.0",
            Planning = new(1, [new(Guid.NewGuid(), new("unknown"), "foreign-secret")]) };
        fixture.RegisterTrip(a.Id); fixture.RegisterTrip(b.Id);
        db.AddRange(a, b, new ApiToken { Name = "composition", Token = owner.Id, UserId = owner.Id, User = await db.Users.SingleAsync(u => u.Id == owner.Id) });
        await db.SaveChangesAsync();
        var logs = new TestLogProvider();
        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddLogging(l => l.AddProvider(logs));
            services.AddScoped(_ => fixture.CreateContext());
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new Factory(fixture));
            services.AddSingleton(Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton(Mock.Of<IIconColorProvider>());
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
        });
        using var browser = app.GetTestClient(); using var mobile = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(browser, app.Services, owner.Id);
        var request = new { sourceA = a.Id, sourceB = b.Id, name = "Public result" };
        using var csrf = await browser.PostAsJsonAsync("/api/trip-compositions", request);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode); Assert.True(csrf.Headers.CacheControl!.NoStore);
        // A cookie cannot authorize the mobile surface.
        using var noBearer = await browser.PostAsJsonAsync("/api/trips/compositions", request);
        Assert.True(noBearer.StatusCode == HttpStatusCode.Unauthorized, await noBearer.Content.ReadAsStringAsync() + string.Join("\n", logs.Entries.Select(e => e.Exception?.ToString()))); Assert.True(noBearer.Headers.CacheControl!.NoStore);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(browser);
        using var start = await browser.PostAsJsonAsync("/api/trip-compositions", request);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        using var created = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        var c = created.RootElement.GetProperty("tripId").GetGuid(); fixture.RegisterTrip(c);
        var workspace = created.RootElement.GetProperty("compositionId").GetGuid();
        mobile.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", owner.Id);
        using var foreignVersion = await mobile.PostAsJsonAsync("/api/trips/versions", new { sourceA = b.Id });
        Assert.Equal(HttpStatusCode.NotFound, foreignVersion.StatusCode);
        mobile.DefaultRequestHeaders.Add("X-Wayfarer-Trip-Replacement", "1");
        using var resumed = await mobile.GetAsync($"/api/trips/compositions/{workspace}");
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode); Assert.True(resumed.Headers.CacheControl!.NoStore);
        using var comparison = JsonDocument.Parse(await resumed.Content.ReadAsStringAsync());
        Assert.Equal(c, comparison.RootElement.GetProperty("tripId").GetGuid());
        var destination = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == c);
        Assert.EndsWith(destination.ReplacementId.ToString(), comparison.RootElement.GetProperty("replacementBase").GetString());
        Assert.DoesNotContain("replacementBase", comparison.RootElement.GetProperty("sourceB").GetRawText());
        Assert.False(comparison.RootElement.GetProperty("sourceB").TryGetProperty("planning", out _));
        Assert.DoesNotContain("foreign-secret", comparison.RootElement.ToString());
        using var list = await mobile.GetAsync($"/api/trips/compositions?sourceA={a.Id}&sourceB={b.Id}");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(workspace.ToString(), await list.Content.ReadAsStringAsync());
        Assert.DoesNotContain("replacementBase", await list.Content.ReadAsStringAsync());
        // Publication uses the normal conditional writer and remains independent of Finish.
        var publication = TripControlWrite.Create(c, "editor/metadata/conditional", HttpMethod.Patch, "metadata", true, new
        {
            expected = new { isPublic = false, contributionPolicy = (string?)null },
            changes = new { isPublic = true, contributionPolicy = "CC0-1.0" }
        });
        var issued = await publication.IssueAsync(browser, owner.Id, c);
        using var published = await publication.DispatchAsync(browser, await issued.Content.ReadFromJsonAsync<JsonElement>());
        issued.Dispose();
        Assert.True(published.StatusCode == HttpStatusCode.OK, await published.Content.ReadAsStringAsync());
        var publicBefore = await browser.GetByteArrayAsync($"/api/trips/{c}");
        var publicText = System.Text.Encoding.UTF8.GetString(publicBefore);
        Assert.DoesNotContain("planning", publicText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("composition", publicText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Private A", publicText);
        Assert.DoesNotContain(a.Id.ToString(), publicText);
        Assert.DoesNotContain("origin", publicText, StringComparison.OrdinalIgnoreCase);
        using var planning = await mobile.PatchAsJsonAsync($"/api/trips/{c}/planning/trip/{c}", new
        {
            replacementBase = comparison.RootElement.GetProperty("replacementBase"),
            expected = new { parentId = c, planning = (object?)null }, operation = "set",
            value = new { format = 1, entries = new[] { new { id = Guid.NewGuid(), when = new { form = "unknown" }, label = "owner-secret" } } }
        });
        Assert.Equal(HttpStatusCode.OK, planning.StatusCode);
        Assert.Equal(publicBefore, await browser.GetByteArrayAsync($"/api/trips/{c}"));
        // New cookie actions retain CSRF and bearer actions require the incoming token; suggestions never apply content.
        var action = new { source = "b", items = new[] { new { kind = "trip", sourceId = b.Id, decision = "reuse", destinationId = c } } };
        using var anonymous = app.GetTestClient();
        using var unauthenticated = await anonymous.PostAsJsonAsync($"/api/trip-compositions/{workspace}/actions", action);
        Assert.True(unauthenticated.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        using var cookieOnly = await browser.PostAsJsonAsync($"/api/trips/compositions/{workspace}/actions", action);
        Assert.Equal(HttpStatusCode.Unauthorized, cookieOnly.StatusCode);
        using var noCsrfBrowser = app.GetTestClient(); UserConnectionTokenHttpTests.Cookie(noCsrfBrowser, app.Services, owner.Id);
        using var noCsrf = await noCsrfBrowser.PostAsJsonAsync($"/api/trip-compositions/{workspace}/actions", action);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var foreignRead = app.GetTestClient(); UserConnectionTokenHttpTests.Cookie(foreignRead, app.Services, foreign.Id);
        using var concealedWorkspace = await foreignRead.GetAsync($"/api/trip-compositions/{workspace}");
        Assert.Equal(HttpStatusCode.NotFound, concealedWorkspace.StatusCode); Assert.True(concealedWorkspace.Headers.CacheControl!.NoStore);
        using var concealed = await foreignRead.GetAsync($"/api/trip-compositions/{workspace}/candidates?source=b&kind=place&sourceId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, concealed.StatusCode);
        using var applied = await mobile.PostAsJsonAsync($"/api/trips/compositions/{workspace}/actions", action);
        Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        Assert.True(applied.Headers.CacheControl!.NoStore);
        Assert.DoesNotContain("foreign-secret", await applied.Content.ReadAsStringAsync());
        Assert.Equal(publicBefore, await browser.GetByteArrayAsync($"/api/trips/{c}"));
        using var cookieApplied = await browser.PostAsJsonAsync($"/api/trip-compositions/{workspace}/actions", new
        { source = "b", items = new[] { new { kind = "trip", sourceId = b.Id, decision = "reuse", destinationId = c, expectedDecision = new { destinationId = c, decision = "reuse" } } } });
        Assert.True(cookieApplied.StatusCode == HttpStatusCode.OK, await cookieApplied.Content.ReadAsStringAsync());
        using var malformed = await mobile.PostAsJsonAsync($"/api/trips/compositions/{workspace}/actions", new { source = "b", items = new[] { new { kind = "trip", sourceId = b.Id, decision = "reuse", destinationId = c, extra = true } } });
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        var beforeSelectedPublicEdit = publicBefore;
        using var selectedPublicEdit = await browser.PostAsJsonAsync($"/api/trip-compositions/{workspace}/actions", new
        {
            replacementBase = comparison.RootElement.GetProperty("replacementBase"),
            source = "b", items = new[] { new { kind = "trip", sourceId = b.Id, decision = "reuse", destinationId = c,
                expectedDecision = new { destinationId = c, decision = "reuse" },
                fields = new { notes = new { operation = "edit", expected = (string?)null, value = "<p>Public selected content</p>" } } } }
        });
        Assert.True(selectedPublicEdit.StatusCode == HttpStatusCode.OK, await selectedPublicEdit.Content.ReadAsStringAsync());
        publicBefore = await browser.GetByteArrayAsync($"/api/trips/{c}");
        Assert.False(beforeSelectedPublicEdit.AsSpan().SequenceEqual(publicBefore));
        Assert.Contains("Public selected content", System.Text.Encoding.UTF8.GetString(publicBefore));
        using var finish = await mobile.PostAsync($"/api/trips/compositions/{workspace}/finish", null);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);
        Assert.Equal(publicBefore, await browser.GetByteArrayAsync($"/api/trips/{c}"));
        using var closed = await browser.GetAsync($"/api/trip-compositions/{workspace}");
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode); Assert.True(closed.Headers.CacheControl!.NoStore);
    }

    /// <summary>Apply acknowledgement reads current C and detects Finish without reconciling missing destinations.</summary>
    [PostgresFact]
    public async Task CurrentComparisonReadLeavesMappingsForExplicitReviewAndHidesFinishedSources()
    {
        var owner = await fixture.CreateUserAsync();
        var other = await fixture.CreateUserAsync();
        var source = Source(owner.Id, "Captured source", false, null, 23);
        fixture.RegisterTrip(source.Id);
        await using var db = fixture.CreateContext();
        db.Trips.Add(source);
        await db.SaveChangesAsync();
        var service = new TripCompositionService(db);
        var comparison = await service.CreateAsync(owner.Id, source.Id, source.Id, "Current destination", null);
        fixture.RegisterTrip(comparison.TripId);
        var id = comparison.CompositionId!.Value;
        var headers = db.Set<TripComposition>().Where(w => w.Id == id);
        var before = await headers.Select(w => w.Mappings).SingleAsync();
        Assert.Equal(1, await db.Places.Where(p => p.Region.TripId == comparison.TripId).ExecuteDeleteAsync());

        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
            services.AddScoped(_ => fixture.CreateContext()));
        using var browser = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(browser, app.Services, owner.Id);
        var detail = $"/api/trip-compositions/{id}";
        using var current = await browser.GetAsync(detail + "/current");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.True(current.Headers.CacheControl!.NoStore);
        var payload = await current.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(comparison.TripId, payload.GetProperty("current").GetProperty("graph").GetProperty("id").GetGuid());
        Assert.False(payload.TryGetProperty("sourceA", out _));
        Assert.False(payload.TryGetProperty("sourceB", out _));
        Assert.Equal(before, await headers.Select(w => w.Mappings).SingleAsync());
        using var foreign = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(foreign, app.Services, other.Id);
        using var denied = await foreign.GetAsync(detail + "/current");
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        Assert.False(payload.TryGetProperty("replacementBase", out _));
        browser.DefaultRequestHeaders.Add("X-Wayfarer-Trip-Replacement", "1");
        var recovery = await browser.GetFromJsonAsync<JsonElement>(detail);
        var live = await browser.GetFromJsonAsync<JsonElement>(detail + "/current");
        var destination = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == comparison.TripId);
        Assert.NotEqual(source.ReplacementId, destination.ReplacementId);
        var value = recovery.GetProperty("replacementBase").GetString();
        Assert.EndsWith(destination.ReplacementId.ToString(), value);
        Assert.Equal(value, live.GetProperty("replacementBase").GetString());
        Assert.Contains("destinationRemoved", recovery.GetProperty("mappings").GetRawText());
        Assert.Equal(before, await headers.Select(w => w.Mappings).SingleAsync());
        browser.DefaultRequestHeaders.Remove("X-Wayfarer-Trip-Replacement");
        using var reviewed = await browser.GetAsync(detail);
        Assert.Equal(HttpStatusCode.OK, reviewed.StatusCode);
        Assert.Contains("destinationRemoved", await reviewed.Content.ReadAsStringAsync());
        Assert.NotEqual(before, await headers.Select(w => w.Mappings).SingleAsync());
        await service.FinishAsync(owner.Id, id);
        using var closed = await browser.GetAsync(detail + "/current");
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal("composition-closed", (await closed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    /// <summary>Production full reads receive fresh contexts, as in the established routed planning fixtures.</summary>
    private sealed class Factory(PostgresImportTestFixture fixture) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => fixture.CreateContext();
    }
}
