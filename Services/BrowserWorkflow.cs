using System.Runtime.InteropServices;
using Microsoft.Playwright;

namespace Wayfarer.Services;

/// <summary>Nonqueued process-wide admission, independent of request/service lifetimes.</summary>
internal sealed class BrowserAdmission
{
    internal static BrowserAdmission Shared { get; } = new();
    private int _active;

    /// <summary>Immediately claims one of two slots; no waiting tasks are retained.</summary>
    internal IDisposable? TryAcquire()
    {
        while (true)
        {
            var active = Volatile.Read(ref _active);
            if (active >= 2) return null;
            if (Interlocked.CompareExchange(ref _active, active + 1, active) == active)
                return new Lease(this);
        }
    }

    /// <summary>Releases its slot exactly once, even under concurrent disposal.</summary>
    private sealed class Lease(BrowserAdmission owner) : IDisposable
    {
        private BrowserAdmission? _owner = owner;
        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner != null) Interlocked.Decrement(ref owner._active);
        }
    }
}

/// <summary>Signals bounded unavailability without exposing browser or destination details.</summary>
public sealed class BrowserUnavailableException(string message, Exception? cause = null) : Exception(message, cause);

/// <summary>Owns one Chromium process for one admitted workflow, with active cancellation and bounded cleanup.</summary>
internal sealed class BrowserWorkflow : IAsyncDisposable
{
    private readonly IPlaywright _playwright;
    private readonly IBrowser _browser;
    private readonly CancellationTokenRegistration _cancellation;
    private readonly object _closeLock = new();
    private Task? _closeTask;
    internal BrowserCapturePolicy Policy { get; }

    private BrowserWorkflow(IPlaywright playwright, IBrowser browser, BrowserCapturePolicy policy, CancellationToken token)
    {
        _playwright = playwright;
        _browser = browser;
        Policy = policy;
        _cancellation = token.Register(() => { _ = CloseAsync(); });
    }

    /// <summary>Launches once; startup failures dispose the driver and never retain a browser.</summary>
    internal static async Task<BrowserWorkflow> StartAsync(BrowserCapturePolicy policy, CancellationToken token,
        Func<Task<IPlaywright>>? factory = null, ILogger? logger = null)
    {
        token.ThrowIfCancellationRequested();
        var playwright = await (factory?.Invoke() ?? Playwright.CreateAsync());
        try
        {
            token.ThrowIfCancellationRequested();
            var options = LaunchOptions(policy, OperatingSystem.IsLinux(), RuntimeInformation.OSArchitecture,
                Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"));
            var browser = await BrowserRuntime.LaunchAsync(playwright, options, logger).WaitAsync(token);
            return new BrowserWorkflow(playwright, browser, policy, token);
        }
        catch
        {
            try { playwright.Dispose(); }
            catch (Exception) { logger?.LogWarning("Playwright driver cleanup failed after launch failure."); }
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>Only the shipped .NET image's exact marker retains container isolation on Linux ARM64.</summary>
    internal static BrowserTypeLaunchOptions LaunchOptions(BrowserCapturePolicy policy, bool linux,
        Architecture architecture, string? container)
    {
        var args = new List<string> { $"--host-resolver-rules={policy.HostResolverRule}" };
        var options = new BrowserTypeLaunchOptions { Headless = true, Args = args, Timeout = 30000 };
        if (linux && architecture == Architecture.Arm64)
        {
            if (container == "true") args.Add("--no-sandbox");
            else options.ChromiumSandbox = true;
            args.AddRange(["--disable-dev-shm-usage", "--disable-gpu"]);
        }
        return options;
    }

    /// <summary>Every isolated capture context receives the same policy before cookies or pages.</summary>
    internal async Task<BrowserCaptureContext> NewContextAsync(int width, int height, IEnumerable<Cookie>? cookies = null)
    {
        var context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = height },
            ServiceWorkers = ServiceWorkerPolicy.Block, AcceptDownloads = false, Locale = Localization.WebLocales.English
        });
        try
        {
            await Policy.ConfigureAsync(context);
            if (cookies != null) await context.AddCookiesAsync(cookies);
            return new BrowserCaptureContext(context);
        }
        catch { await new BrowserCaptureContext(context).DisposeAsync(); throw; }
    }

    /// <summary>Cancellation and ordinary disposal share one bounded close operation.</summary>
    private Task CloseAsync()
    {
        lock (_closeLock) return _closeTask ??= CloseCoreAsync();
    }

    private async Task CloseCoreAsync()
    {
        try { await _browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception) { /* Driver disposal below is the final cleanup; preserve the workflow's primary failure. */ }
        finally { _playwright.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _cancellation.DisposeAsync();
        await CloseAsync();
    }
}

/// <summary>Bounds context teardown; the workflow closes the owning process if a context cannot close promptly.</summary>
internal sealed class BrowserCaptureContext(IBrowserContext context) : IAsyncDisposable
{
    internal IBrowserContext Context { get; } = context;
    private int _disposed;

    /// <summary>Closes once without masking capture failure; browser disposal remains the final resource boundary.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { await Context.CloseAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception) { /* The workflow still closes the browser and disposes its driver. */ }
    }
}
