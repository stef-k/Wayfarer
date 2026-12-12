using Microsoft.Playwright;
using System.Security.Cryptography;
using Wayfarer.CommandLine;

// Use the actual application maintenance command with its resolved package.
if (PlaywrightCli.TryHandle(args, out var result)) return result;
using var driver = await Playwright.CreateAsync();
var control = args.Contains("control");
var switches = new List<string> { "--host-resolver-rules=MAP capture.example.com 127.0.0.1" };
if (control) switches.Add("--no-sandbox");
switches.AddRange(["--disable-dev-shm-usage", "--disable-gpu"]);
Console.WriteLine($"pid={Environment.ProcessId} control={control} args={string.Join(" ", switches)}");
IBrowser browser;
try
{
    browser = await driver.Chromium.LaunchAsync(new()
    {
        Headless = true, Args = switches, Timeout = 30000, ChromiumSandbox = control ? null : true
    });
}
catch (PlaywrightException error)
{
    // Only the launch failure permits a separate compatibility control.
    Console.WriteLine(error.GetType().Name);
    foreach (var line in error.Message.Split('\n').Where(line =>
        new[] { "<launching>", "<launched>", "FATAL", "ERROR:", "Operation not permitted",
            "sandbox", "exitCode=", "Executable doesn't exist" }.Any(line.Contains)).Distinct())
        Console.WriteLine(line);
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
    Console.Out.Flush();
    if (await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)) != "observed") return 3;
}
return 0;
