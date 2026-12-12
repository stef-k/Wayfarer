using Microsoft.Playwright;
using System.Security.Cryptography;
using Wayfarer.CommandLine;

// Use the actual application maintenance command with its resolved package.
if (PlaywrightCli.TryHandle(args, out var result)) return result;
using var driver = await Playwright.CreateAsync();
// Request only the sandboxed configuration.
var switches = new List<string> { "--host-resolver-rules=MAP capture.example.com 127.0.0.1" };
switches.AddRange(["--disable-dev-shm-usage", "--disable-gpu"]);
Console.WriteLine($"pid={Environment.ProcessId} sandbox=true args={string.Join(" ", switches)}");
IBrowser browser;
try
{
    browser = await driver.Chromium.LaunchAsync(new()
    {
        Headless = true, Args = switches, Timeout = 30000, ChromiumSandbox = true
    });
}
catch (PlaywrightException error)
{
    // Never print the driver launch command or retry without isolation.
    Console.WriteLine(error.GetType().Name);
    foreach (var reason in new[] { "No usable sandbox", "Operation not permitted", "Permission denied",
                                   "Executable doesn't exist", "SIGTRAP", "Timeout" })
        if (error.Message.Contains(reason)) Console.WriteLine(reason);
    return 42;
}

// Keep the page alive until the host observer has recorded the process tree.
await using (browser)
{
    var page = await browser.NewPageAsync(new() { ServiceWorkers = ServiceWorkerPolicy.Block, AcceptDownloads = false });
    await page.SetContentAsync("<body style='background:#224466;color:white'>Wayfarer 681</body>");
    var png = await page.ScreenshotAsync();
    if (await page.InnerTextAsync("body") != "Wayfarer 681" || png.Length < 1000 ||
        !png.AsSpan().EndsWith(new byte[] { 73, 69, 78, 68, 174, 66, 96, 130 })) return 2;
    Console.WriteLine($"rendered {browser.Version} bytes={png.Length} sha256={Convert.ToHexString(SHA256.HashData(png))}");
    // Chromium reports host PIDs even when a child rewrites its command line.
    var session = await browser.NewBrowserCDPSessionAsync();
    var report = await session.SendAsync("SystemInfo.getProcessInfo")
        ?? throw new InvalidOperationException("Missing browser process report.");
    foreach (var process in report.GetProperty("processInfo").EnumerateArray())
    {
        var role = process.GetProperty("type").GetString()?.ToLowerInvariant();
        if (role is "browser" or "renderer")
            Console.WriteLine($"cdp {role} {process.GetProperty("id").GetInt32()}");
    }
    Console.WriteLine("inspect");
    Console.Out.Flush();
    if (await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)) != "observed") return 3;
}
return 0;
