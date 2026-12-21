using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wayfarer.Models;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Infrastructure;

/// <summary>Small v3.4.2 wire peer for deterministic cutover, lifecycle and continuity tests. Not Immich qualification.</summary>
internal sealed partial class TripPhotoImmichFixture : IAsyncDisposable
{
    internal static readonly IPAddress Lan = IPAddress.Parse("192.168.241.8");
    internal static readonly Guid Account = Guid.NewGuid();
    internal static readonly Guid OtherAccount = Guid.NewGuid();
    internal static readonly Guid Album = Guid.NewGuid();
    private const string Host = "trip-photos.fixture.test";
    private readonly WebApplication app;
    private readonly X509Certificate2 certificate;
    private readonly int port;
    private readonly TestOptions options;

    /// <summary>Mutable provider evidence available at the same asset identifier and provider URL.</summary>
    internal ConcurrentDictionary<Guid, Asset> Assets { get; } = new();
    /// <summary>Records actual TLS HTTP dispatch, not a local service call or DNS lookup.</summary>
    internal ConcurrentQueue<string> Credentials { get; } = new();
    /// <summary>Override generated preview evidence independently of the asset metadata.</summary>
    internal byte[]? PreviewBody { get; set; }
    internal int PreviewStatus { get; set; } = 200;
    internal long PreviewBytes;
    internal long MetadataBytes;
    internal Func<Task>? BeforeMetadata { get; set; }

    /// <summary>Provider failure after transport admission.</summary>
    internal bool Outage { get; set; }
    /// <summary>Pause a generated preview after the provider has received the credential.</summary>
    internal Func<Task>? PausePreview { get; set; }
    /// <summary>Observe or hold one asset's captured preview before sending its bytes.</summary>
    internal Func<Guid, bool, Task>? BeforePreview { get; set; }
    /// <summary>Observes the real metadata request and supplies per-page Nearby fixture results.</summary>
    internal Func<int, Task>? PauseNearby { get; set; }
    internal ConcurrentQueue<int> NearbyPages { get; } = new();
    internal int NearbyPageCount { get; set; } = 1;
    /// <summary>External HTTPS base path retained for every request.</summary>
    internal string Endpoint => $"https://{Host}:{port}/immich";
    /// <summary>Origin without its provider prefix.</summary>
    private string Origin => $"https://{Host}:{port}";

    private TripPhotoImmichFixture(WebApplication app, X509Certificate2 certificate, int port)
    {
        this.app = app;
        this.certificate = certificate;
        this.port = port;
        options = new(new TripPhotoOptions { Enabled = true, Origins = [new() { Origin = Origin, PrivateNetworks = ["192.168.241.8/32"] }] });
    }

    /// <summary>Builds a dedicated provider listener and leaves TLS hostname validation enabled.</summary>
    internal static async Task<TripPhotoImmichFixture> StartAsync()
    {
        var certificate = Certificate();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0,
            endpoint => endpoint.UseHttps(certificate)));
        var app = builder.Build();
        TripPhotoImmichFixture? fixture = null;
        app.Run(context => (fixture ?? throw new InvalidOperationException("Provider fixture not ready.")).ServeAsync(context));
        await app.StartAsync();
        return fixture = new(app, certificate, new Uri(app.Urls.Single()).Port);
    }

    /// <summary>Runs production dispatch with a scripted DNS response and observed pinned socket port.</summary>
    internal ImmichTransport Transport(IDbContextFactory<ApplicationDbContext> factory, PhotoOutboundPolicy policy)
    {
        var trust = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        trust.CustomTrustStore.Add(certificate);
        return new(factory, policy)
        {
            CertificateChainPolicy = trust,
            Resolve = (_, _) => Task.FromResult(new[] { Lan }),
            Connect = (peer, selectedPort, ct) =>
            {
                Assert.Equal(Lan, peer);
                Assert.Equal(port, selectedPort);
                return ImageOriginTransport.ConnectAsync(IPAddress.Loopback, port, ct);
            }
        };
    }

    /// <summary>Installation options are replaceable to exercise real post-TLS and response fences.</summary>
    internal IOptionsMonitor<TripPhotoOptions> Options => options;

    /// <summary>Retires the LAN grant while preserving ordinary public HTTPS authority.</summary>
    internal void WithdrawLan() => options.Value = new() { Enabled = true };

    /// <summary>Creates one owned image with stable path, identity and generated representation.</summary>
    internal Guid Add(string path = "/library/photos/Crete/post/beach.jpg")
    {
        var id = Guid.NewGuid();
        Assets[id] = new(Account, path, "timeline", false, false, false);
        return id;
    }

    /// <summary>Provides two deterministic real image files for the production raster helper.</summary>
    internal static byte[] Image(bool changed = false) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
        "Fixtures", "Imaging", changed ? "quality.jpeg" : "static.jpeg"));

    /// <summary>Stops and disposes the owned provider listener and certificate.</summary>
    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        certificate.Dispose();
    }

    /// <summary>Responds to the minimum version-pinned provider wire contract only.</summary>
    private async Task ServeAsync(HttpContext context)
    {
        var key = context.Request.Headers["x-api-key"].ToString();
        Credentials.Enqueue(key);
        if (Outage || key is not ("original-key" or "replacement-key" or "missing-view" or "other-account"))
        {
            context.Response.StatusCode = Outage ? 503 : 401;
            return;
        }
        var account = key == "other-account" ? OtherAccount : Account;
        var path = context.Request.Path.Value ?? "";
        switch (path)
        {
            case "/immich/api/users/me":
                await context.Response.WriteAsJsonAsync(new { id = account });
                return;
            case "/immich/api/api-keys/me":
                string[] scopes = key == "missing-view" ? ["user.read", "asset.read", "album.read"] :
                    ["user.read", "asset.read", "album.read", "asset.view"];
                await context.Response.WriteAsJsonAsync(new { id = Guid.NewGuid(), permissions = scopes });
                return;
            case "/immich/api/albums":
                await context.Response.WriteAsJsonAsync(new[] { AlbumBody(Album, Account), AlbumBody(Guid.NewGuid(), OtherAccount) });
                return;
            case "/immich/api/search/metadata":
                await SearchAsync(context);
                return;
        }
        await ReadAssetAsync(context, path, key);
    }

    /// <summary>Search intentionally includes another owner's asset to exercise the app's defensive filter.</summary>
    private async Task SearchAsync(HttpContext context)
    {
        using var request = await JsonDocument.ParseAsync(context.Request.Body);
        if (request.RootElement.TryGetProperty("filter", out var filter))
        {
            await SearchTimelineAsync(context, request.RootElement, filter);
            return;
        }
        Assert.Equal("IMAGE", request.RootElement.GetProperty("type").GetString());
        if (request.RootElement.TryGetProperty("albumIds", out var album))
            Assert.Equal(Album, album[0].GetGuid());
        if (request.RootElement.TryGetProperty("withExif", out var exif) && exif.GetBoolean())
        {
            var page = request.RootElement.GetProperty("page").GetInt32();
            Assert.Equal(100, request.RootElement.GetProperty("size").GetInt32());
            Assert.DoesNotContain(request.RootElement.EnumerateObject(), field => field.Name is not ("page" or "size" or "type" or "withExif"));
            NearbyPages.Enqueue(page);
            if (PauseNearby is { } paused) await paused(page);
            var matches = page == 1 ? Assets.OrderBy(item => item.Key).Select(item => AssetBody(item.Key, item.Value)).ToArray() : [];
            await context.Response.WriteAsJsonAsync(new { assets = new { items = matches,
                nextPage = page < NearbyPageCount ? (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : null } });
            return;
        }
        var items = Assets.OrderBy(item => item.Key).Select(item => AssetBody(item.Key, item.Value)).ToArray();
        await context.Response.WriteAsJsonAsync(new { assets = new { items, nextPage = (string?)null } });
    }

    /// <summary>Checks the preview recipe without allowing an original or full-resolution fallback.</summary>
    private async Task ReadAssetAsync(HttpContext context, string path, string key)
    {
        var pieces = path.Split('/');
        if (pieces.Length < 5 || pieces[3] != "assets" || !Guid.TryParse(pieces[4], out var id) ||
            !Assets.TryGetValue(id, out var item))
        {
            context.Response.StatusCode = 404;
            return;
        }
        if (pieces.Length == 5)
        {
            if (BeforeMetadata is { } beforeMetadata) await beforeMetadata();
            var metadata = JsonSerializer.SerializeToUtf8Bytes(AssetBody(id, item), JsonSerializerOptions.Web);
            Interlocked.Add(ref MetadataBytes, metadata.Length);
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(metadata, context.RequestAborted);
            return;
        }
        Assert.Equal("thumbnail", pieces[5]);
        Assert.Equal("?size=preview&edited=false", context.Request.QueryString.Value);
        Assert.Equal("image/*", context.Request.Headers.Accept);
        if (key == "missing-view") { context.Response.StatusCode = 403; return; }
        if (PausePreview is { } pause) await pause();
        if (BeforePreview is { } before) await before(id, item.Changed);
        context.Response.ContentType = "image/jpeg";
        context.Response.StatusCode = PreviewStatus;
        var bytes = PreviewBody ?? Image(item.Changed);
        Interlocked.Add(ref PreviewBytes, bytes.Length);
        await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
    }

    /// <summary>Immich 3.4.2 album ownership is in the first albumUsers entry, not top-level ownerId.</summary>
    private static object AlbumBody(Guid id, Guid owner) =>
        new { id, albumName = "Fixture album", albumUsers = new[] { new { role = "owner", user = new { id = owner } } } };

    /// <summary>Allows a missing lifecycle flag by omitting the field, not by returning false.</summary>
    private static Dictionary<string, object?> AssetBody(Guid id, Asset item)
    {
        var data = new Dictionary<string, object?>
        {
            ["id"] = id, ["ownerId"] = item.Owner, ["type"] = "IMAGE", ["originalPath"] = item.Path,
            ["originalFileName"] = "private-beach-name.jpg", ["visibility"] = item.Visibility, ["isTrashed"] = item.Trashed
        };
        if (item.Latitude.HasValue) data.Add("exifInfo", new { latitude = item.Latitude, longitude = item.Longitude,
            dateTimeOriginal = item.ExifInstant ?? item.IndexedInstant, timeZone = item.Zone });
        if (item.IndexedInstant.HasValue) data.Add("fileCreatedAt", item.IndexedInstant);
        if (item.Offline.HasValue) data.Add("isOffline", item.Offline);
        return data;
    }

    /// <summary>Fixture CA and SAN isolate TLS trust to this outbound test transport.</summary>
    private static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(Host);
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    /// <summary>Versioned by replacement, like a reloaded installation options snapshot.</summary>
    private sealed class TestOptions(TripPhotoOptions value) : IOptionsMonitor<TripPhotoOptions>
    {
        internal TripPhotoOptions Value = value;
        public TripPhotoOptions CurrentValue => Volatile.Read(ref Value);
        public TripPhotoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TripPhotoOptions, string?> listener) => null;
    }

    /// <summary>Private provider evidence, including absent lifecycle and changed preview fixtures.</summary>
    internal sealed record Asset(Guid Owner, string Path, string Visibility, bool Trashed, bool? Offline, bool Changed, double? Latitude = null, double Longitude = 25.16,
        DateTimeOffset? IndexedInstant = null, string? Zone = null, DateTimeOffset? ExifInstant = null);
}
