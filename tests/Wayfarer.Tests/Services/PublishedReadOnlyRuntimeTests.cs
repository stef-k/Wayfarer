using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Identity;
using NetTopologySuite.Geometries;
using Wayfarer.Services;
using Wayfarer.Util;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Opt-in Linux qualification of the actual published host with a read-only application payload.</summary>
[Collection(PlaywrightEnvironmentTestCollection.Name)]
public sealed class PublishedReadOnlyRuntimeTests
{
    /// <summary>Exercises public thumbnails and private owner PDFs against a disposable database and external writable roots.</summary>
    [PublishedRuntimeFact]
    [Trait("Category", "RequiresPlaywright")]
    [Trait("Category", "RequiresPublishedRuntime")]
    public async Task PublishedHostGeneratesThumbnailWithoutChangingReadOnlyPayload()
    {
        var source = Environment.GetEnvironmentVariable("WAYFARER_TEST_PUBLISH_DIRECTORY");
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(source))
            throw new InvalidOperationException("Published runtime qualification requires a Linux publish directory.");
        using var directory = new TestDirectory();
        var database = new PostgresMigrationTestFixture();
        await database.InitializeAsync();
        try
        {
            database.RequireAvailable();
            var app = Path.Combine(directory.Path, "app");
            CopyPublish(source, app);
            var before = Snapshot(app);
            SetWritable(app, false);
            try
            {
                // A privileged process must not silently turn chmod into false read-only evidence.
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(app, ".probe"), "probe"));
                await RunPublishedHostAsync(app, directory.Path, database);
                Assert.Equal(before, Snapshot(app));
            }
            finally { SetWritable(app, true); }
        }
        finally { await database.DisposeAsync(); }
    }

    /// <summary>Seed distinct map overlays under the bootstrapped owner with the normal User role.</summary>
    private static async Task<(Trip Public, Trip Private)> SeedAsync(PostgresMigrationTestFixture database, string root)
    {
        await using var db = database.CreateContext();
        var owner = db.Users.Single(user => user.UserName == "runtime-operator");
        var role = db.Roles.Single(item => item.Name == "User");
        if (!db.UserRoles.Any(item => item.UserId == owner.Id && item.RoleId == role.Id))
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = owner.Id, RoleId = role.Id });

        Trip CreateTrip(bool visible)
        {
            var trip = new Trip
            {
                Id = Guid.NewGuid(), UserId = owner.Id, Name = visible ? "Public Delta" : "Cobalt Route 681",
                IsPublic = visible, CenterLat = 0, CenterLon = 0, Zoom = 4, UpdatedAt = DateTime.UtcNow
            };
            var region = new Region { Id = Guid.NewGuid(), UserId = owner.Id, Trip = trip, Name = "Survey" };
            db.Areas.Add(new Area
            {
                Id = Guid.NewGuid(), Region = region, Name = "Triangle", FillHex = visible ? "#FF5500" : "#0044FF",
                Geometry = new Polygon(new LinearRing([new(-21, -12), new(21, -12), new(0, 15), new(-21, -12)]))
                { SRID = 4326 }
            });
            db.Places.Add(new Place
            {
                Id = Guid.NewGuid(), Region = region, UserId = owner.Id, Name = "Meridian Station",
                Location = new Point(0, 0) { SRID = 4326 }, IconName = "marker", MarkerColor = "bg-red"
            });
            return trip;
        }

        var trips = (CreateTrip(true), CreateTrip(false));
        // A neutral PNG beneath the trip shapes keeps all three capture zooms independent of live tiles.
        var tile = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        var provider = TileProviderCatalog.CreateCacheIdentity(ApplicationSettings.DefaultTileProviderKey,
            ApplicationSettings.DefaultTileProviderUrlTemplate).Fingerprint;
        var tiles = TestDirectory.Storage(root).Tiles;
        Directory.CreateDirectory(Path.Combine(tiles, provider));
        foreach (var zoom in new[] { 3, 4, 15 })
        {
            var center = 1 << (zoom - 1);
            for (var x = center - 2; x < center + 2; x++)
            for (var y = center - 2; y < center + 2; y++)
            {
                var reference = TileCacheStorage.CreateReference(provider, zoom, x, y);
                await File.WriteAllBytesAsync(Path.Combine(tiles, reference), tile);
                db.TileCacheMetadata.Add(new TileCacheMetadata
                {
                    Zoom = zoom, X = x, Y = y, TileLocation = new Point(x, y), Size = tile.Length,
                    TileFilePath = reference, ProviderIdentity = provider, LastAccessed = DateTime.UtcNow,
                    ExpiresAtUtc = DateTime.UtcNow.AddDays(1)
                });
            }
        }
        await db.SaveChangesAsync();
        return trips;
    }

    /// <summary>Explicitly prepares the disposable database using the same published maintenance executable.</summary>
    private static async Task PreparePublishedHostAsync(ProcessStartInfo start, string password)
    {
        start.RedirectStandardInput = true;
        foreach (var command in new[] { new[] { "database", "migrate" }, new[] { "database", "seed" },
                     new[] { "admin", "bootstrap", "runtime-operator", "--stdin" } })
        {
            foreach (var argument in command) start.ArgumentList.Add(argument);
            using var maintenance = Process.Start(start)!;
            var output = maintenance.StandardOutput.ReadToEndAsync();
            var error = maintenance.StandardError.ReadToEndAsync();
            if (command[0] == "admin")
                await maintenance.StandardInput.WriteLineAsync(password);
            maintenance.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try { await maintenance.WaitForExitAsync(timeout.Token); }
            catch { maintenance.Kill(true); throw; }
            Assert.True(maintenance.ExitCode == 0, await output + await error);
            while (start.ArgumentList.Count > 1) start.ArgumentList.RemoveAt(1);
        }
    }

    /// <summary>Exercises HTTP/static serving and the production loopback browser path; always stops the owned host.</summary>
    private static async Task RunPublishedHostAsync(string app, string root, PostgresMigrationTestFixture database)
    {
        var port = FreePort();
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = app, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(app, "Wayfarer.dll"));
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production", ["DOTNET_ENVIRONMENT"] = "Production",
            ["Kestrel__Endpoints__Http__Url"] = $"http://127.0.0.1:{port}",
            ["AllowedHosts"] = "wayfarer.example.com",
            ["ConnectionStrings__DefaultConnection"] = database.ConnectionString,
            ["Storage__DataRoot"] = Path.Combine(root, "data"),
            ["Storage__CacheRoot"] = Path.Combine(root, "cache"),
            ["Storage__LogRoot"] = Path.Combine(root, "logs"),
            ["Storage__TempRoot"] = Path.Combine(root, "temp"),
            ["DataProtection__KeyRingPath"] = Path.Combine(root, "ring"),
            ["TMPDIR"] = Path.Combine(root, "temp")
        }) start.Environment[key] = value;
        // Profile-photo housekeeping also expects the external data mount to exist at startup.
        Directory.CreateDirectory(Path.Combine(root, "data"));
        Directory.CreateDirectory(Path.Combine(root, "temp"));
        var password = "Runtime-" + Guid.NewGuid().ToString("N") + "!7";
        await PreparePublishedHostAsync(start, password);
        var trips = await SeedAsync(database, root);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.Host = "wayfarer.example.com";
            await WaitForHostAsync(http, process);
            using var asset = await http.GetAsync("/lib/leaflet/leaflet-1.9.4.js");
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
            await CaptureAsync(http, root, trips.Public.Id, trips.Private.Id, password);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(root, "ring"), "key-*.xml"));
        }
        finally
        {
            if (!process.HasExited)
            {
                using var signal = Process.Start("kill", $"-INT {process.Id}")!;
                await signal.WaitForExitAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { process.Kill(true); await process.WaitForExitAsync(); }
            }
            var output = await stdout + await stderr;
            // Retain failure diagnostics without writing into the immutable application tree.
            var evidence = Environment.GetEnvironmentVariable("WAYFARER_TEST_ARTIFACT_DIRECTORY");
            if (!string.IsNullOrEmpty(evidence))
            {
                Directory.CreateDirectory(evidence);
                await File.WriteAllTextAsync(Path.Combine(evidence, "read-only-host.log"), output);
            }
        }
        Assert.Equal(0, process.ExitCode);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(root, "logs"), "*", SearchOption.AllDirectories));
    }

    /// <summary>Reject redirects as capture successes and retain only synthetic outputs for visual review.</summary>
    private static async Task CaptureAsync(HttpClient http, string root, Guid tripId, Guid privateId, string password)
    {
        var path = Path.Combine(root, "cache", "thumbnails", "trips", $"{tripId}-800x450.jpg");
        Assert.False(File.Exists(path));
        using var snapshot = await http.GetAsync($"/Public/Trips/{tripId}/MapSnapshot");
        Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);
        Assert.Equal("image/jpeg", snapshot.Content.Headers.ContentType?.MediaType);
        var bytes = await snapshot.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 1000);
        Assert.Equal(new byte[] { 0xff, 0xd8 }, bytes.Take(2));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));

        var export = $"/Trip/ExportPdf/{privateId}";
        using var denied = await http.GetAsync(export);
        if (denied.StatusCode == HttpStatusCode.Redirect)
            Assert.Contains("/Identity/Account/AccessDenied", denied.Headers.Location?.ToString());
        else Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        const string login = "/Identity/Account/Login";
        var form = new HtmlParser().ParseDocument(await http.GetStringAsync(login));
        var token = form.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value");
        Assert.False(string.IsNullOrEmpty(token));
        using var response = await http.PostAsync(login, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Username"] = "runtime-operator", ["Input.Password"] = password,
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        using var pdf = await http.GetAsync(export);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        var document = await pdf.Content.ReadAsByteArrayAsync();
        Assert.True(document.AsSpan().StartsWith("%PDF-"u8));
        Assert.True(document.AsSpan().TrimEnd((byte)'\n').EndsWith("%%EOF"u8));
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_ARTIFACT_DIRECTORY") is { Length: > 0 } evidence)
        {
            Directory.CreateDirectory(evidence);
            await File.WriteAllBytesAsync(Path.Combine(evidence, "public.jpg"), bytes);
            await File.WriteAllBytesAsync(Path.Combine(evidence, "owner.pdf"), document);
        }
    }

    /// <summary>Bounds readiness without requiring Chromium during startup.</summary>
    private static async Task WaitForHostAsync(HttpClient http, Process process)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            Assert.False(process.HasExited, "Published host exited before readiness; inspect read-only-host.log.");
            try
            {
                using var response = await http.GetAsync("/Identity/Account/Login");
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(250);
        }
        throw new TimeoutException("Published host did not become ready.");
    }

    /// <summary>Allocates a loopback port for the owned host.</summary>
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Copies release files and executable permissions into the fixture-owned tree.</summary>
    [SupportedOSPlatform("linux")]
    private static void CopyPublish(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var path in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, path)));
        foreach (var path in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(source, path));
            File.Copy(path, copy);
            File.SetUnixFileMode(copy, File.GetUnixFileMode(path));
        }
    }

    /// <summary>Removes all write bits; restores owner writes only for fixture cleanup.</summary>
    [SupportedOSPlatform("linux")]
    private static void SetWritable(string root, bool writable)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Prepend(root))
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, writable ? mode | UnixFileMode.UserWrite
                : mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        }
    }

    /// <summary>Records every relative entry and file digest to detect new directories and changed bytes.</summary>
    private static string[] Snapshot(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(root, path) + (File.Exists(path)
            ? ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : "/"))
        .Order(StringComparer.Ordinal).ToArray();
}

/// <summary>Marks unavailable qualification prerequisites as discovery-time skips for the xUnit v2 runner.</summary>
public sealed class PublishedRuntimeFactAttribute : FactAttribute
{
    /// <summary>Requires Linux, an explicit publish and the established guarded PostgreSQL connection.</summary>
    public PublishedRuntimeFactAttribute()
    {
        if (!OperatingSystem.IsLinux()
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYFARER_TEST_PUBLISH_DIRECTORY"))
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYFARER_TEST_POSTGRES_CONNECTION")))
            Skip = "Requires Linux, WAYFARER_TEST_PUBLISH_DIRECTORY and WAYFARER_TEST_POSTGRES_CONNECTION.";
    }
}
