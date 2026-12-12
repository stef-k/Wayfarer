using Microsoft.Playwright;

namespace Wayfarer.Services;

/// <summary>Launches deployment-provisioned Chromium without installing or changing browser discovery.</summary>
internal static class BrowserRuntime
{
    /// <summary>
    /// Uses Playwright's version-matched bundle and externally supplied PLAYWRIGHT_BROWSERS_PATH.
    /// Playwright owns and cleans its process-scoped profiles/downloads in the OS temporary directory.
    /// </summary>
    internal static async Task<IBrowser> LaunchAsync(IPlaywright playwright, BrowserTypeLaunchOptions options,
        ILogger? logger = null)
    {
        try
        {
            return await playwright.Chromium.LaunchAsync(options);
        }
        catch (PlaywrightException exception)
        {
            // Driver output may contain private data. Retain the cause only for internal inspection.
            const string guidance =
                "The preinstalled Wayfarer Chromium runtime could not launch. Provision Chromium with this " +
                "release's 'dotnet Wayfarer.dll playwright install chromium' command and its required OS libraries " +
                "('playwright install-deps chromium', including libasound.so.2 on Linux); " +
                "set PLAYWRIGHT_BROWSERS_PATH to that bundle before starting Wayfarer. " +
                "Check service access, writable temporary storage and native Linux ARM64 namespace, AppArmor " +
                "and systemd restrictions. Wayfarer does not install browsers at runtime. See docs/self-hosting/native-manual.md#provision-playwright-chromium.";
            logger?.LogWarning("{Guidance}", guidance);
            throw new BrowserUnavailableException(guidance, exception);
        }
    }
}
