using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

/// <summary>Routed Trip-photo policy against PostgreSQL, actual protected writes and a controlled TLS provider.</summary>
[Collection(PostgresImportTestCollection.Name)]
public sealed partial class TripPhotoPostgresTests(PostgresImportTestFixture fixture) : TestBase
{
    /// <summary>Invalid path-like edits cannot revoke a working policy, unlike a deliberate deny-all edit.</summary>
    [PostgresFact]
    public async Task InvalidDirectoryRulePreservesPolicyAndPublicImage()
    {
        await using var scenario = await StartAsync();
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        var selection = Assert.Single(await scenario.SelectionsAsync());
        var attached = Assert.Single((await scenario.EditAsync("add", selections: [selection])).Changed);
        Assert.Equal("applied", (await scenario.EditAsync("share", attached, true)).State);
        await scenario.RulesAsync(true);
        var original = await scenario.OwnerAsync();
        var warm = Assert.Single(await scenario.PublicAsync());
        await scenario.AssertImageAsync(warm.Url, HttpStatusCode.OK, conditional: false);

        var invalid = original.FolderRules with { Rules = [new("Crete/post", null)] };
        var response = await scenario.SaveRulesAsync(original.ProfileRevision, invalid);
        var after = await scenario.OwnerAsync();
        var gallery = await scenario.PublicAsync();
        using var image = await scenario.Visitor.GetAsync(warm.Url);
        Assert.Equal((HttpStatusCode.BadRequest, original.ProfileRevision, warm, HttpStatusCode.OK),
            (response, after.ProfileRevision, gallery.SingleOrDefault(), image.StatusCode));

        await scenario.RulesAsync(false);
        Assert.Empty(await scenario.PublicAsync());
        await scenario.AssertImageAsync(warm.Url, HttpStatusCode.NotFound, conditional: false);
    }

    /// <summary>A warm URL and consecutive visitor positions follow current path, digest, lifecycle and deny-all policy.</summary>
    [PostgresFact]
    public async Task WarmGalleryAndConditionalUrlWithholdRevokedImages()
    {
        await using var scenario = await StartAsync();
        var provider = scenario.Provider;
        var ids = Enumerable.Range(0, 5).Select(_ => provider.Add()).ToArray();
        provider.Assets[ids[0]] = provider.Assets[ids[0]] with { Visibility = "archive" };
        await scenario.ConnectAsync("original-key");
        var selected = await scenario.SelectionsAsync();
        var added = await scenario.EditAsync("add", selections: selected);
        Assert.Equal("applied", added.State);
        Assert.Empty(await scenario.PublicAsync());
        foreach (var id in added.Changed) Assert.Equal("applied", (await scenario.EditAsync("share", id, true)).State);
        await scenario.RulesAsync(true);

        var warm = await scenario.PublicAsync();
        Assert.Equal(5, warm.Length);
        var movedPhoto = scenario.LastSelectionIds[0];
        await scenario.AssertImageAsync(warm[0].Url, HttpStatusCode.OK, conditional: false);
        var asset = provider.Assets[movedPhoto];
        provider.Assets[movedPhoto] = asset with { Path = "/library/photos/Crete/post-old/beach.jpg" };
        var four = await scenario.PublicAsync();
        Assert.Equal(warm.Skip(1).Select(item => item.Url), four.Select(item => item.Url));
        Assert.Equal([1, 2, 3, 4], four.Select(item => item.Position));
        Assert.All(four, item => Assert.Equal(4, item.Count));
        await scenario.AssertImageAsync(warm[0].Url, HttpStatusCode.NotFound);

        provider.Assets[movedPhoto] = asset;
        Assert.Equal(5, (await scenario.PublicAsync()).Length);
        provider.Outage = true;
        Assert.Empty(await scenario.PublicAsync());
        await scenario.AssertImageAsync(warm[0].Url, HttpStatusCode.NotFound);
        provider.Outage = false;
        Assert.Equal(5, (await scenario.PublicAsync()).Length);

        await scenario.SetPublicAsync(false);
        Assert.Empty(await scenario.PublicAsync());
        Assert.All((await scenario.OwnerAsync()).Photos, photo => Assert.Equal("trip-private", photo.VisitorState));
        await scenario.AssertImageAsync(warm[0].Url, HttpStatusCode.NotFound);
        await scenario.SetPublicAsync(true);
        await AssertLifecycleWithheldAsync(scenario, ids.Where(id => id != movedPhoto).ToArray());

        provider.Assets[movedPhoto] = asset with { Changed = true };
        Assert.Equal(4, (await scenario.PublicAsync()).Length);
        await scenario.AssertImageAsync(warm[0].Url, HttpStatusCode.NotFound);
        var changed = (await scenario.OwnerAsync()).Photos.Single(photo => photo.Id == added.Changed[0]);
        Assert.Equal("preview-changed", changed.Availability);
        Assert.True(changed.Shared);
        var replacement = (await scenario.SelectionsAsync())[Array.IndexOf(scenario.LastSelectionIds, movedPhoto)];
        var replaced = await scenario.EditAsync("add", selections: [replacement]);
        Assert.Single(replaced.Changed);
        Assert.NotEqual(changed.Id, replaced.Changed[0]);
        Assert.False((await scenario.OwnerAsync()).Photos.Single(photo => photo.Id == replaced.Changed[0]).Shared);
        await scenario.AssertImageAsync(warm[0].Url, HttpStatusCode.NotFound);

        await scenario.RulesAsync(false);
        Assert.Empty(await scenario.PublicAsync());
        await scenario.AssertImageAsync(warm[1].Url, HttpStatusCode.NotFound);
        using var tripPage = await scenario.Visitor.GetAsync($"/Public/Trips/{scenario.Trip.Id:D}");
        var html = await tripPage.Content.ReadAsStringAsync();
        Assert.True(tripPage.IsSuccessStatusCode, $"Trip page returned {tripPage.StatusCode}.");
        Assert.Contains("Coast photo trip", html);
    }

    /// <summary>Explicitly missing or negative lifecycle evidence never enters the public projection.</summary>
    private static async Task AssertLifecycleWithheldAsync(TripPhotoScenario scenario, Guid[] ids)
    {
        var assets = scenario.Provider.Assets;
        var before = ids.Select(id => assets[id]).ToArray();
        assets[ids[0]] = before[0] with { Visibility = "locked" };
        assets[ids[1]] = before[1] with { Visibility = "hidden" };
        assets[ids[2]] = before[2] with { Trashed = true };
        assets[ids[3]] = before[3] with { Offline = null };
        Assert.Single(await scenario.PublicAsync());
        for (var index = 0; index < ids.Length; index++) assets[ids[index]] = before[index];
    }

    /// <summary>A refused multi-add keeps original indices and its correction preserves an already saved choice.</summary>
    [PostgresFact]
    public async Task MultiAddReceiptIdentifiesExactFailuresAndCorrectionPersistsPrivatelyInOrder()
    {
        await using var scenario = await StartAsync();
        var assets = scenario.Provider.Assets;
        for (var index = 0; index < 3; index++) scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        var selections = await scenario.SelectionsAsync();
        var ids = scenario.LastSelectionIds;
        var before = await scenario.OwnerAsync();
        var attempt = await scenario.PrepareAsync("add", selections: [selections[0], selections[1], selections[1], selections[2]]);
        assets[ids[1]] = assets[ids[1]] with { Changed = true };
        var third = assets[ids[2]];
        assets[ids[2]] = third with { Offline = true };

        using (var response = await scenario.SendAsync(attempt))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var lookup = await scenario.LookupAsync(attempt);
        var refused = Assert.IsType<PhotoOutcome>(await lookup.Content.ReadFromJsonAsync<PhotoOutcome>());
        Assert.Equal(("refused", "selection-changed"), (refused.State, refused.Reason));
        var failures = Assert.IsType<PhotoSelectionFailure[]>(refused.SelectionFailures);
        Assert.Equal([new(1, "selection-changed"), new(2, "selection-changed"), new(3, "photo-unavailable")], failures);
        Assert.Empty(refused.Changed);
        var unchanged = await scenario.OwnerAsync();
        Assert.Equal(before.Revision, unchanged.Revision);
        Assert.Empty(unchanged.Photos);

        var savedFirst = await scenario.EditAsync("add", selections: [selections[0]]);
        Assert.Equal("applied", savedFirst.State);
        var firstAttachment = Assert.Single(savedFirst.Changed);
        assets[ids[2]] = third;
        var fresh = (await scenario.SelectionsAsync())[1];
        var corrected = await scenario.EditAsync("add", selections: [selections[0], fresh, fresh]);
        Assert.Equal("applied", corrected.State);
        var reloaded = await scenario.OwnerAsync();
        Assert.Equal([firstAttachment, Assert.Single(corrected.Changed)], reloaded.Photos.Select(photo => photo.Id));
        Assert.All(reloaded.Photos, photo => Assert.False(photo.Shared));
        Assert.Empty(await scenario.PublicAsync());

        await using var db = fixture.CreateContext();
        var store = new TripPhotoStore(db);
        var trip = Assert.IsType<PhotoTrip>(await store.TripAsync(scenario.Trip.Id, locked: false, default));
        var persisted = await store.GalleryAsync(scenario.Trip.Id, trip, default);
        Assert.Equal(ids[..2], persisted.Photos.Select(photo => photo.AssetId));
    }

    /// <summary>Atomic multi-add, duplicate outcome, current read after reorder, and offline unshare/removal.</summary>
    [PostgresFact]
    public async Task LostReplyReceiptDoesNotReplaceNewerSavedOrder()
    {
        await using var scenario = await StartAsync();
        var first = scenario.Provider.Add();
        var second = scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        var selection = await scenario.SelectionsAsync();
        var original = scenario.Provider.Assets[second];
        scenario.Provider.Assets[second] = original with { Offline = true };
        var refused = await scenario.EditAsync("add", selections: selection);
        Assert.Equal("refused", refused.State);
        Assert.Empty((await scenario.OwnerAsync()).Photos);

        scenario.Provider.Assets[second] = original;
        var add = await scenario.PrepareAsync("add", selections: selection);
        using (var unobserved = await scenario.LookupAsync(add)) Assert.Equal(HttpStatusCode.NoContent, unobserved.StatusCode);
        // Dispatch succeeds, but no response body is observed by the first tab.
        using (var discarded = await scenario.SendAsync(add)) Assert.Equal(HttpStatusCode.OK, discarded.StatusCode);
        var firstRead = await scenario.OwnerAsync();
        Assert.Equal(2, firstRead.Photos.Length);
        var reordered = firstRead.Photos.Reverse().Select(photo => photo.Id).ToArray();
        Assert.Equal("applied", (await scenario.EditAsync("order", order: reordered)).State);
        using var lookup = await scenario.LookupAsync(add);
        var receipt = await lookup.Content.ReadFromJsonAsync<PhotoOutcome>() ?? throw new InvalidOperationException();
        Assert.Equal("applied", receipt.State);
        Assert.Equal(firstRead.Revision, receipt.SavedRevision);
        Assert.Equal(firstRead.Photos.Select(photo => photo.Id), receipt.Changed);
        using var repeat = await scenario.SendAsync(add);
        Assert.Equal(receipt.SavedRevision, (await repeat.Content.ReadFromJsonAsync<PhotoOutcome>())?.SavedRevision);
        Assert.Equal(reordered, (await scenario.OwnerAsync()).Photos.Select(photo => photo.Id));

        var attached = reordered[0];
        await scenario.EditAsync("share", attached, true);
        scenario.Provider.Outage = true;
        Assert.Equal("applied", (await scenario.EditAsync("share", attached, false)).State);
        Assert.Equal("applied", (await scenario.EditAsync("remove", reordered[1])).State);
        var last = Assert.Single((await scenario.OwnerAsync()).Photos);
        Assert.False(last.Shared);
        Assert.Equal("media-unavailable", last.Availability);
        Assert.Contains(first, scenario.LastSelectionIds);
    }

    /// <summary>Same-account renewal, account isolation and a real post-TLS LAN cutover while a response is outstanding.</summary>
    [PostgresFact]
    public async Task RevokedLanGrantBlocksNewDispatchAndRejectsLateResponse()
    {
        await using var scenario = await StartAsync();
        var id = scenario.Provider.Add();
        var partner = scenario.Provider.Add();
        scenario.Provider.Assets[partner] = scenario.Provider.Assets[partner] with { Owner = TripPhotoImmichFixture.OtherAccount };
        await scenario.ConnectAsync("original-key");
        await scenario.AssertOwnedAlbumAsync();
        var item = Assert.Single(await scenario.SelectionsAsync());
        var attached = Assert.Single((await scenario.EditAsync("add", selections: [item])).Changed);
        await scenario.EditAsync("share", attached, true);
        await scenario.RulesAsync(true);
        var warm = Assert.Single(await scenario.PublicAsync());
        await scenario.ConnectAsync("missing-view", HttpStatusCode.BadRequest);
        Assert.Single(await scenario.PublicAsync());
        Assert.Equal("original-key", scenario.Provider.Credentials.Last());
        await scenario.ConnectAsync("replacement-key");
        Assert.Single(await scenario.PublicAsync());
        Assert.Equal("replacement-key", scenario.Provider.Credentials.Last());

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.PausePreview = async () => { entered.TrySetResult(); await release.Task; };
        var pending = scenario.AssertImageAsync(warm.Url, HttpStatusCode.NotFound);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            scenario.Provider.WithdrawLan();
            var sent = scenario.Provider.Credentials.Count;
            await scenario.AssertImageAsync(warm.Url, HttpStatusCode.NotFound);
            Assert.Equal(sent, scenario.Provider.Credentials.Count);
        }
        finally { release.TrySetResult(); }
        await pending;
        Assert.Empty(await scenario.PublicAsync());
        Assert.Equal("applied", (await scenario.EditAsync("remove", attached)).State);
        Assert.Equal(id, Assert.Single(scenario.LastSelectionIds));
    }

    /// <summary>Matching provider IDs do not bridge account switches, disconnects or another Wayfarer owner.</summary>
    [PostgresFact]
    public async Task ReconnectingToAnotherAccountCannotResolveOldPhotoUrl()
    {
        await using var scenario = await StartAsync();
        var asset = scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        var tokens = await scenario.SelectionsAsync();
        var attached = Assert.Single((await scenario.EditAsync("add", selections: tokens)).Changed);
        await scenario.EditAsync("share", attached, true);
        await scenario.RulesAsync(true);
        var visible = Assert.Single(await scenario.PublicAsync());
        using var ownerDenied = await scenario.Visitor.GetAsync($"/trip-photos/{scenario.Trip.Id:D}/owner");
        Assert.Equal(HttpStatusCode.NotFound, ownerDenied.StatusCode);

        await scenario.ConnectAsync("other-account");
        scenario.Provider.Assets[asset] = scenario.Provider.Assets[asset] with { Owner = TripPhotoImmichFixture.OtherAccount };
        await scenario.RulesAsync(true);
        Assert.Empty(await scenario.PublicAsync());
        await scenario.AssertImageAsync(visible.Url, HttpStatusCode.NotFound);
        await scenario.DisconnectAsync();
        Assert.Equal("applied", (await scenario.EditAsync("remove", attached)).State);
        Assert.Empty((await scenario.OwnerAsync()).Photos);
    }

    /// <summary>Binds to the guarded database and existing authenticated route fixture.</summary>
    private async Task<TripPhotoScenario> StartAsync(TimeProvider? clock = null,
        Func<ReadOnlyMemory<byte>, int, CancellationToken, Task<Wayfarer.Util.ImageTransformResult>>? validation = null,
        params IInterceptor[] interceptors)
    {
        var user = await fixture.CreateUserAsync();
        var other = await fixture.CreateUserAsync();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Coast photo trip", IsPublic = true };
        fixture.RegisterTrip(trip.Id);
        var db = fixture.CreateContext();
        db.Add(trip);
        await db.SaveChangesAsync();
        var provider = await TripPhotoImmichFixture.StartAsync();
        var factory = new FixtureFactory(fixture, interceptors);
        // Editor icon discovery needs an asset root separate from private fixture storage.
        var webRoot = CreateTestDirectory();
        var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            IdentityRouteHost.WithStartupSettings(services);
            services.AddSingleton<TripThumbnailStorage>();
            // The public API controller's optional warmup belongs to Quartz, which this route host does not run.
            services.AddSingleton(Moq.Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(factory);
            services.AddScoped(_ => factory.CreateDbContext());
            services.AddSingleton(provider.Options);
            if (clock != null) services.AddSingleton(clock);
            if (validation != null)
                services.AddScoped(sp => new PhotoAdmission(sp.GetRequiredService<ImmichMediaProvider>()) { ValidateChange = validation });
            services.AddSingleton(sp => provider.Transport(factory, sp.GetRequiredService<PhotoOutboundPolicy>()));
        }, app => app.Environment.WebRootPath = webRoot);
        var owner = app.GetTestClient();
        var cookie = IdentityRouteHost.Cookie(app.Services, user.Id);
        owner.DefaultRequestHeaders.Add("Cookie", cookie);
        var antiforgery = await IdentityRouteHost.AntiforgeryAsync(owner);
        var antiCookie = owner.DefaultRequestHeaders.GetValues("Cookie").Single();
        owner.DefaultRequestHeaders.Remove("Cookie");
        owner.DefaultRequestHeaders.Add("Cookie", cookie + "; " + antiCookie);
        owner.DefaultRequestHeaders.Add("RequestVerificationToken", antiforgery);
        var visitor = app.GetTestClient();
        visitor.DefaultRequestHeaders.Add("Cookie", IdentityRouteHost.Cookie(app.Services, other.Id));
        return new(app, provider, owner, visitor, trip, db);
    }

    /// <summary>Independent real database connections for parallel provider dispatch transactions.</summary>
    private sealed class FixtureFactory(PostgresImportTestFixture fixture, params IInterceptor[] interceptors) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => fixture.CreateContext(interceptors);
    }
}
