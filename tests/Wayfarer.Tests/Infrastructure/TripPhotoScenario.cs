using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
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
    internal Guid[] LastSelectionIds { get; private set; } = [];

    /// <summary>Only Wayfarer's Trip ID identifies the routed aggregate.</summary>
    private string Prefix => $"/trip-photos/{trip.Id:D}";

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
    internal async Task<string[]> SelectionsAsync()
    {
        var page = await GetAsync<PickerPage>(owner, $"{Prefix}/picker?page=1");
        LastSelectionIds = provider.Assets.Where(pair => pair.Value.Owner == TripPhotoImmichFixture.Account)
            .Select(pair => pair.Key).Order().ToArray();
        var selected = new List<string>();
        foreach (var item in page.Items)
        {
            using var response = await owner.GetAsync($"{Prefix}/picker-image?handle={Uri.EscapeDataString(item.Handle)}");
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.CacheControl?.NoStore);
            selected.Add(response.Headers.GetValues("X-Wayfarer-Photo-Selection").Single());
        }
        return selected.ToArray();
    }

    /// <summary>Fresh owner gallery; the historical receipt endpoint is never used for current reads.</summary>
    internal Task<OwnerPhotoGallery> OwnerAsync() => GetAsync<OwnerPhotoGallery>(owner, $"{Prefix}/owner");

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
        string[]? selections = null, Guid[]? order = null)
    {
        var state = await OwnerAsync();
        var body = TripPhotoStore.Json(new PhotoEdit(Guid.NewGuid(), state.Instance, state.Revision,
            kind, selections, order, id, shared));
        using var response = await owner.PostAsync($"{Prefix}/prepare", new StringContent(body, Encoding.UTF8, "application/json"));
        var result = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>() ?? throw new InvalidOperationException();
        return (body, result["proof"]);
    }

    /// <summary>Executes a protected gallery edit and reads its terminal outcome.</summary>
    internal async Task<PhotoOutcome> EditAsync(string kind, Guid? id = null, bool? shared = null,
        string[]? selections = null, Guid[]? order = null)
    {
        var attempt = await PrepareAsync(kind, id, shared, selections, order);
        using var response = await SendAsync(attempt);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<PhotoOutcome>() ?? throw new InvalidOperationException();
    }

    /// <summary>Sends the exact protected write, allowing the caller to discard its result.</summary>
    internal Task<HttpResponseMessage> SendAsync((string Body, string Proof) attempt) =>
        AttemptAsync(HttpMethod.Post, "save", attempt);

    /// <summary>Reads operation evidence without any gallery or provider mutation.</summary>
    internal Task<HttpResponseMessage> LookupAsync((string Body, string Proof) attempt) =>
        AttemptAsync(HttpMethod.Get, "receipt", attempt);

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
        await seedContext.DisposeAsync();
    }

    /// <summary>Route binding does not move opaque permits into URLs.</summary>
    private async Task<HttpResponseMessage> AttemptAsync(HttpMethod method, string route, (string Body, string Proof) attempt)
    {
        using var request = new HttpRequestMessage(method, $"{Prefix}/{route}");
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
