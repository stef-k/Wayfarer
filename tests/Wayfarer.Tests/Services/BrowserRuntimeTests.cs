using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Wayfarer.Tests.Infrastructure;
using Microsoft.Playwright;
using Moq;
using Wayfarer.Services;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Proves browser operations use the supplied runtime and fail without an installer fallback.</summary>
public sealed class BrowserRuntimeTests
{
    /// <summary>Existing capture options reach the normal version-matched Chromium launcher unchanged.</summary>
    [Theory]
    [InlineData(true, Architecture.Arm64, null, true)]
    [InlineData(true, Architecture.Arm64, "false", true)]
    [InlineData(true, Architecture.Arm64, "true ", true)]
    [InlineData(true, Architecture.Arm64, "true", null)]
    [InlineData(true, Architecture.X64, null, null)]
    [InlineData(true, Architecture.X64, "true", null)]
    [InlineData(false, Architecture.Arm64, null, null)]
    public async Task LaunchUsesSuppliedRuntimeAndOptions(bool linux, Architecture architecture,
        string? marker, bool? sandbox)
    {
        var policy = BrowserCapturePolicy.Resolve(BrowserCaptureBoundaryTests.Configuration(
            "wayfarer.example.org", "http://*:5500"))!;
        var options = BrowserWorkflow.LaunchOptions(policy, linux, architecture, marker);
        Assert.Equal(sandbox, options.ChromiumSandbox);
        var expected = new List<string> { "--host-resolver-rules=MAP wayfarer.example.org 127.0.0.1" };
        if (linux && architecture == Architecture.Arm64)
        {
            if (sandbox != true) expected.Add("--no-sandbox");
            expected.AddRange(["--disable-dev-shm-usage", "--disable-gpu"]);
        }
        Assert.Equal(expected, options.Args);
        var browser = Mock.Of<IBrowser>();
        var chromium = new Mock<IBrowserType>(MockBehavior.Strict);
        chromium.Setup(value => value.LaunchAsync(options)).ReturnsAsync(browser);
        var playwright = new Mock<IPlaywright>(MockBehavior.Strict);
        playwright.SetupGet(value => value.Chromium).Returns(chromium.Object);

        Assert.Same(browser, await BrowserRuntime.LaunchAsync(playwright.Object, options));
        chromium.Verify(value => value.LaunchAsync(options), Times.Once);
    }

    /// <summary>A missing executable or OS library fails once with provisioning guidance and original evidence.</summary>
    [Theory]
    [InlineData("Executable doesn't exist")]
    [InlineData("No usable sandbox! private driver output")]
    [InlineData("libasound.so.2: cannot open shared object file")]
    public async Task MissingRuntimeFailsWithoutRetry(string failure)
    {
        using var logs = new TestLogProvider();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var original = new PlaywrightException(failure);
        var chromium = new Mock<IBrowserType>(MockBehavior.Strict);
        chromium.Setup(value => value.LaunchAsync(It.IsAny<BrowserTypeLaunchOptions>())).ThrowsAsync(original);
        var playwright = new Mock<IPlaywright>(MockBehavior.Strict);
        playwright.SetupGet(value => value.Chromium).Returns(chromium.Object);

        var exception = await Assert.ThrowsAsync<BrowserUnavailableException>(() =>
            BrowserRuntime.LaunchAsync(playwright.Object, new BrowserTypeLaunchOptions(), factory.CreateLogger("test")));

        var entry = Assert.Single(logs.Entries);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(failure, entry.Message);
        Assert.Contains("AppArmor", entry.Message);

        Assert.Same(original, exception.InnerException);
        Assert.Contains("dotnet Wayfarer.dll playwright install chromium", exception.Message);
        Assert.Contains("playwright install-deps chromium", exception.Message);
        Assert.Contains("does not install browsers at runtime", exception.Message);
        chromium.Verify(value => value.LaunchAsync(It.IsAny<BrowserTypeLaunchOptions>()), Times.Once);
        chromium.VerifyNoOtherCalls();
    }
}
