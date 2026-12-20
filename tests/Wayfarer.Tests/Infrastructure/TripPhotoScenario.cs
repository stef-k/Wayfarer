using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Areas.User.Controllers;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;
using Xunit;

namespace Wayfarer.Tests.Infrastructure;

/// <summary>Exercises the real Web gallery contract through independently authorized clients.</summary>
internal sealed class TripPhotoScenario(WebApplication app, TripPhotoImmichFixture provider, HttpClient owner,
    HttpClient visitor, Trip trip, ApplicationDbContext seedContext) : IAsyncDisposable
{
    internal Trip Trip => trip;
    internal TripPhotoImmichFixture Provider => provider;
    internal HttpClient Visitor => visitor;
    internal HttpClient OwnerClient => owner;
    /// <summary>Provides the routed host's token protectors for bounded deadline tests.</summary>
    internal IServiceProvider Services => app.Services;

    /// <summary>Uses the same routed host without the owner cookie or antiforgery credential.</summary>
    internal async Task<HttpClient> BearerAsync()
    {
        var token = $"wf_photo_delete_{Guid.NewGuid():N}";
        var user = await seedContext.Users.SingleAsync(row => row.Id == trip.UserId);
        seedContext.ApiTokens.Add(new ApiToken { User = user, UserId = trip.UserId, Token = token, Name = "Photo deletion fixture" });
        await seedContext.SaveChangesAsync();
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private IdentityRole? createdRole;

    /// <summary>Give a bearer real membership independently of the host's synthetic cookie claims.</summary>
    internal async Task GrantUserAsync()
    {
        var role = await seedContext.Roles.SingleOrDefaultAsync(r => r.Name == "User");
        if (role == null)
        {
            createdRole = role = new IdentityRole("User") { NormalizedName = "USER" };
            seedContext.Roles.Add(role);
        }
        seedContext.UserRoles.Add(new IdentityUserRole<string> { UserId = trip.UserId, RoleId = role.Id });
        await seedContext.SaveChangesAsync();
    }

    internal Guid[] LastSelectionIds { get; private set; } = [];

    /// <summary>Only Wayfarer's Trip ID identifies the routed aggregate.</summary>
    private string Prefix => Path();

    /// <summary>A root cover scope already names its Trip, including another Trip of the same owner.</summary>
    internal string Path(PlanningPhotoScope? scope = null) =>
        $"/trip-photos/{(scope is { Kind: "trip-cover" } ? scope.Id : trip.Id):D}/{scope?.Route}".TrimEnd('/');

    /// <summary>Seeds an ordinary Region and its saved Place under the focused authenticated Trip.</summary>
    internal async Task<(Region Region, Place Place)> AddPlanningAsync()
    {
        var region = new Region { Id = Guid.NewGuid(), TripId = trip.Id, UserId = trip.UserId, Name = "Crete" };
        var place = new Place { Id = Guid.NewGuid(), UserId = trip.UserId, RegionId = region.Id, Name = "Knossos",
            Location = new Point(25.16, 35.30) { SRID = 4326 } };
        seedContext.AddRange(region, place);
        await seedContext.SaveChangesAsync();
        return (region, place);
    }

    /// <summary>Changes the saved pin from a separate request's perspective.</summary>
    internal Task MovePinAsync(Guid place, double latitude) => seedContext.Places.Where(p => p.Id == place)
        .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Location, new Point(25.16, latitude) { SRID = 4326 }));

    /// <summary>Starts or renews through the protected candidate-credential route.</summary>
    internal async Task ConnectAsync(string key, HttpStatusCode expected = HttpStatusCode.NoContent)
    {
        using var result = await owner.PostAsJsonAsync("/trip-photos/settings/connect",
            new PhotoConnectRequest(provider.Endpoint, key));
        Assert.True(result.StatusCode == expected, $"{result.StatusCode}: {await result.Content.ReadAsStringAsync()}");
    }

    /// <summary>Uses the existing Trip authority, independent of gallery profile and selection revisions.</summary>
    internal async Task SetPublicAsync(bool visible)
    {
        trip.IsPublic = visible;
        await seedContext.SaveChangesAsync();
    }

    /// <summary>Disconnects without an Immich read.</summary>
    internal async Task DisconnectAsync()
    {
        using var result = await owner.PostAsJsonAsync("/trip-photos/settings/disconnect", new { });
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
    }

    /// <summary>Replaces rules using the current owner revision, including removal of the final rule.</summary>
    internal async Task RulesAsync(bool enabled)
    {
        var current = await OwnerAsync();
        var policy = new PhotoFolderRules([new("photos", "/library/photos")], enabled ? [new("post", ["photos"])] : []);
        Assert.Equal(HttpStatusCode.NoContent, await SaveRulesAsync(current.ProfileRevision, policy));
    }

    /// <summary>Submits the complete draft through the owner settings route.</summary>
    internal async Task<HttpStatusCode> SaveRulesAsync(Guid revision, PhotoFolderRules policy)
    {
        using var result = await owner.PostAsJsonAsync("/trip-photos/settings/rules", new PhotoRulesRequest(revision, policy));
        return result.StatusCode;
    }

    /// <summary>Only owned album and asset results are visible through protected paging and preview routes.</summary>
    internal async Task AssertOwnedAlbumAsync()
    {
        var albums = await GetAsync<PickerPage>(owner, $"{Prefix}/picker?page=1&albums=true");
        var album = Assert.Single(albums.Items);
        Assert.DoesNotContain(TripPhotoImmichFixture.Album.ToString("D"), album.Handle);
        var assets = await GetAsync<PickerPage>(owner, $"{Prefix}/picker?page=1&album={Uri.EscapeDataString(album.Handle)}");
        Assert.Single(assets.Items);
    }

    /// <summary>Returns the tokens shipped with each raster, rather than fabricating a selected provider ID.</summary>
    internal async Task<string[]> SelectionsAsync(PlanningPhotoScope? scope = null)
    {
        var page = await GetAsync<PickerPage>(owner, $"{Path(scope)}/picker?page=1");
        LastSelectionIds = provider.Assets.Where(pair => pair.Value.Owner == TripPhotoImmichFixture.Account)
            .Select(pair => pair.Key).Order().ToArray();
        var selected = new List<string>();
        foreach (var item in page.Items)
        {
            using var response = await owner.GetAsync($"{Path(scope)}/picker-image?handle={Uri.EscapeDataString(item.Handle)}");
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore);
            selected.Add(response.Headers.GetValues("X-Wayfarer-Photo-Selection").Single());
        }
        return selected.ToArray();
    }

    /// <summary>Fresh owner gallery; the historical receipt endpoint is never used for current reads.</summary>
    internal Task<OwnerPhotoGallery> OwnerAsync(PlanningPhotoScope? scope = null) =>
        GetAsync<OwnerPhotoGallery>(owner, $"{Path(scope)}/owner");

    /// <summary>Reads scoped visitor media without a cookie-owner upgrade.</summary>
    internal Task<VisitorPhoto[]> PublicPlanningAsync(PlanningPhotoScope scope) =>
        GetAsync<VisitorPhoto[]>(visitor, $"{Path(scope)}/visitor");

    /// <summary>Invokes a whole-library single-step request with an optional opaque continuation.</summary>
    internal Task<NearbyBatch> NearbyAsync(PlanningPhotoScope scope, string? continuation = null, int radius = 500) =>
        GetAsync<NearbyBatch>(owner, $"{Path(scope)}/nearby?radius={radius}" +
            (continuation == null ? "" : $"&continuation={Uri.EscapeDataString(continuation)}"));

    /// <summary>Uses the separately signed-in visitor projection and checks the wire body for no provider text.</summary>
    internal async Task<VisitorPhoto[]> PublicAsync()
    {
        using var response = await visitor.GetAsync($"{Prefix}/visitor/{trip.TripInstanceId:D}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("private-beach-name", json);
        Assert.DoesNotContain("/library", json);
        Assert.DoesNotContain("fixture.test", json);
        return TripPhotoStore.FromJson<VisitorPhoto[]>(json);
    }

    /// <summary>Prepares a permit from the exact retained JSON, including the reviewed Trip and gallery state.</summary>
    internal async Task<(string Body, string Proof)> PrepareAsync(string kind, Guid? id = null, bool? shared = null,
        string[]? selections = null, Guid[]? order = null, PlanningPhotoScope? scope = null, string? url = null)
    {
        var state = await OwnerAsync(scope);
        var body = TripPhotoStore.Json(new PhotoEdit(Guid.NewGuid(), state.Instance, state.Revision,
            kind, selections, order, id, shared, state.CoverUrl, url, state.CoverVersion));
        using var response = await owner.PostAsync($"{Path(scope)}/prepare", new StringContent(body, Encoding.UTF8, "application/json"));
        var result = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>() ?? throw new InvalidOperationException();
        return (body, result["proof"]);
    }

    /// <summary>Executes a protected gallery edit and reads its terminal outcome.</summary>
    internal async Task<PhotoOutcome> EditAsync(string kind, Guid? id = null, bool? shared = null,
        string[]? selections = null, Guid[]? order = null, PlanningPhotoScope? scope = null, string? url = null)
    {
        var attempt = await PrepareAsync(kind, id, shared, selections, order, scope, url);
        using var response = await SendAsync(attempt, scope);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<PhotoOutcome>() ?? throw new InvalidOperationException();
    }

    /// <summary>Sends the exact protected write, allowing the caller to discard its result.</summary>
    internal Task<HttpResponseMessage> SendAsync((string Body, string Proof) attempt, PlanningPhotoScope? scope = null) =>
        AttemptAsync(HttpMethod.Post, "save", attempt, scope);

    /// <summary>Reads operation evidence without any gallery or provider mutation.</summary>
    internal Task<HttpResponseMessage> LookupAsync((string Body, string Proof) attempt, PlanningPhotoScope? scope = null) =>
        AttemptAsync(HttpMethod.Get, "receipt", attempt, scope);

    /// <summary>Verifies direct and conditional reads do not share stale browser/proxy entries.</summary>
    internal async Task AssertImageAsync(string url, HttpStatusCode status, bool conditional = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (conditional) request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        using var response = await visitor.SendAsync(request);
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Null(response.Headers.ETag);
        if (status == HttpStatusCode.OK) Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>Releases only this test's owner/visitor clients, hosts and change-tracking context.</summary>
    public async ValueTask DisposeAsync()
    {
        owner.Dispose();
        visitor.Dispose();
        await app.DisposeAsync();
        await provider.DisposeAsync();
        await using (var tx = await new TripPhotoStore(seedContext).BeginAsync(CancellationToken.None))
        {
            await PlanningPhotoLoss.EraseAccountMediaAsync(seedContext, trip.UserId, CancellationToken.None);
            await tx.CommitAsync();
        }
        if (createdRole != null)
            await seedContext.Roles.Where(r => r.Id == createdRole.Id).ExecuteDeleteAsync();
        await seedContext.DisposeAsync();
    }

    /// <summary>Route binding does not move opaque permits into URLs.</summary>
    private async Task<HttpResponseMessage> AttemptAsync(HttpMethod method, string route, (string Body, string Proof) attempt,
        PlanningPhotoScope? scope)
    {
        using var request = new HttpRequestMessage(method, $"{Path(scope)}/{route}");
        request.Headers.Add(TripPhotoMutations.ProofHeader, attempt.Proof);
        if (method == HttpMethod.Post) request.Content = new StringContent(attempt.Body, Encoding.UTF8, "application/json");
        return await owner.SendAsync(request);
    }

    /// <summary>Read through real MVC serialization, including the root instance and current gallery revision.</summary>
    private static async Task<T> GetAsync<T>(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new InvalidOperationException();
    }
}
