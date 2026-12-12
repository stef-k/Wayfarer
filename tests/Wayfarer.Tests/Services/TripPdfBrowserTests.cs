using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using Moq;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Models.ViewModels;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Exercises production PDF orchestration with controlled Playwright transport and real model loading.</summary>
[Collection(PlaywrightEnvironmentTestCollection.Name)]
public sealed class TripPdfBrowserTests : TestBase
{
    /// <summary>Checks the HTML delivered to capture, including one HTML decode and one proxy encoding.</summary>
    [Fact]
    public async Task PdfImageSourcesPreserveDecodedQueriesAndLocalImages()
    {
        using var db = CreateDbContext();
        var trip = Seed(db, 0);
        var runtime = Runtime();
        const string origin = "http://wayfarer.example.org:5500";
        const string source = "https://images.example.test/photo?a=1&b=two+words%20here";
        const string literal = "https://images.example.test/photo?entity=&amp;&copy;&q=\"quoted\"";
        var proxy = "/Public/ProxyImage?url=" + Uri.EscapeDataString(source);
        var razor = new Mock<IRazorViewRenderer>();
        var sources = new[] { source, literal, proxy, origin + proxy, "/thumbs/trips/map.jpg?v=1&b=2", "data:image/png;base64,AQI=", origin + "/icons/local.png", "ftp://images.example.test/a" };
        razor.Setup(r => r.RenderViewToStringAsync(It.IsAny<string>(), It.IsAny<object>()))
            .ReturnsAsync("<html><head></head><body>" + string.Concat(sources.Select(src =>
                $"<img src=\"{System.Net.WebUtility.HtmlEncode(src)}\">")) + "</body></html>");
        string? captured = null;
        runtime.Page.Setup(p => p.SetContentAsync(It.IsAny<string>(), It.IsAny<PageSetContentOptions>()))
            .Callback<string, PageSetContentOptions>((html, _) => captured = html).Returns(Task.CompletedTask);

        using var pdf = await Service(db, runtime.Playwright.Object, razor.Object).GeneratePdfGuideAsync(trip.Id);

        var document = new HtmlParser().ParseDocument(captured!);
        var images = document.QuerySelectorAll("img");
        Assert.Equal(sources.Length, images.Length);
        for (var i = 0; i < 4; i++)
        {
            var url = new Uri(new Uri(origin), images[i].GetAttribute("src")!);
            Assert.Equal(origin, url.GetLeftPart(UriPartial.Authority));
            Assert.Equal("/Public/ProxyImage", url.AbsolutePath);
            Assert.Equal(i == 1 ? literal : source, QueryHelpers.ParseQuery(url.Query)["url"]);
        }
        for (var i = 4; i < sources.Length; i++) Assert.Equal(sources[i], images[i].GetAttribute("src"));
    }

    /// <summary>The 64-map limit leaves every textual region in the template and launches exactly one browser.</summary>
    [Fact]
    public async Task PdfReusesOneBrowserAndKeepsTextAfterMapBudget()
    {
        using var db = CreateDbContext();
        var trip = Seed(db, 70);
        var runtime = Runtime();
        var razor = new Mock<IRazorViewRenderer>();
        TripPrintViewModel? rendered = null;
        razor.Setup(r => r.RenderViewToStringAsync(It.IsAny<string>(), It.IsAny<object>()))
            .Callback<string, object>((_, model) => rendered = (TripPrintViewModel)model)
            .ReturnsAsync("<head></head><body>complete itinerary</body>");
        var service = Service(db, runtime.Playwright.Object, razor.Object);

        using var pdf = await service.GeneratePdfGuideAsync(trip.Id);

        Assert.Equal(70, rendered!.Regions.Count);
        Assert.Equal(64, rendered.Snap.Count);
        Assert.Contains("trip", rendered.Snap.Keys);
        Assert.DoesNotContain("region_" + rendered.Regions.Last().Id, rendered.Snap.Keys);
        runtime.Chromium.Verify(c => c.LaunchAsync(It.IsAny<BrowserTypeLaunchOptions>()), Times.Once);
        runtime.Browser.Verify(b => b.NewContextAsync(It.Is<BrowserNewContextOptions>(o =>
            o.ServiceWorkers == ServiceWorkerPolicy.Block && o.AcceptDownloads == false && o.Locale == "en-US")), Times.Exactly(65));
        runtime.Page.Verify(p => p.EvaluateAsync<string>(It.IsAny<string>(), It.IsAny<object>()), Times.Exactly(64));
        runtime.Page.Verify(p => p.PdfAsync(It.IsAny<PagePdfOptions>()), Times.Once);
        runtime.Browser.Verify(b => b.CloseAsync(It.IsAny<BrowserCloseOptions>()), Times.Once);
        runtime.Playwright.Verify(p => p.Dispose(), Times.Once);
    }

    /// <summary>A rejected launch releases the only free slot and leaves the next export usable.</summary>
    [Fact]
    public async Task RejectedLaunchFailsOnceAndNextExportCanRecover()
    {
        using var db = CreateDbContext();
        var trip = Seed(db, 0);
        using var occupied = BrowserAdmission.Shared.TryAcquire();
        Assert.NotNull(occupied);
        var rejected = Runtime();
        rejected.Chromium.Setup(c => c.LaunchAsync(It.IsAny<BrowserTypeLaunchOptions>()))
            .ThrowsAsync(new PlaywrightException("No usable sandbox"));
        var razor = new Mock<IRazorViewRenderer>();
        razor.Setup(r => r.RenderViewToStringAsync(It.IsAny<string>(), It.IsAny<object>()))
            .ReturnsAsync("<head></head><body>itinerary</body>");
        var service = Service(db, rejected.Playwright.Object, razor.Object);
        await Assert.ThrowsAsync<BrowserUnavailableException>(() => service.GeneratePdfGuideAsync(trip.Id));
        rejected.Chromium.Verify(c => c.LaunchAsync(It.IsAny<BrowserTypeLaunchOptions>()), Times.Once);
        rejected.Playwright.Verify(p => p.Dispose(), Times.Once);
        rejected.Page.Verify(p => p.PdfAsync(It.IsAny<PagePdfOptions>()), Times.Never);

        var recovered = Service(db, Runtime().Playwright.Object, razor.Object);
        using var pdf = await recovered.GeneratePdfGuideAsync(trip.Id);
        Assert.True(pdf.Length > 0);
    }

    /// <summary>Both caller disconnect and the fixed server deadline interrupt an active navigation and release admission.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveCancellationClosesBrowserAndReturnsNoPartialPdf(bool serverDeadline)
    {
        using var db = CreateDbContext();
        var trip = Seed(db, 0);
        var runtime = Runtime();
        using var caller = new CancellationTokenSource();
        var clock = new DeadlineClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<IResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.Page.Setup(p => p.GotoAsync(It.IsAny<string>(), It.IsAny<PageGotoOptions>()))
            .Returns(() => { entered.SetResult(); return pending.Task; });
        runtime.Browser.Setup(b => b.CloseAsync(It.IsAny<BrowserCloseOptions>()))
            .Returns(() => { pending.TrySetException(new PlaywrightException("closed")); return Task.CompletedTask; });
        var service = Service(db, runtime.Playwright.Object, Mock.Of<IRazorViewRenderer>(), clock);
        var export = service.GeneratePdfGuideAsync(trip.Id, cancellationToken: caller.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (serverDeadline) clock.Expire(); else caller.Cancel();
        if (serverDeadline) await Assert.ThrowsAsync<BrowserUnavailableException>(() => export);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export);
        runtime.Browser.Verify(b => b.CloseAsync(It.IsAny<BrowserCloseOptions>()), Times.Once);
        runtime.Playwright.Verify(p => p.Dispose(), Times.Once);
        runtime.Page.Verify(p => p.PdfAsync(It.IsAny<PagePdfOptions>()), Times.Never);
        using var first = BrowserAdmission.Shared.TryAcquire();
        using var second = BrowserAdmission.Shared.TryAcquire();
        Assert.NotNull(first);
        Assert.NotNull(second);
    }

    /// <summary>Creates a public itinerary with stable display order and later text beyond the map budget.</summary>
    private static Trip Seed(ApplicationDbContext db, int regions)
    {
        var user = TestDataFixtures.CreateUser();
        var trip = new Trip { Id = Guid.NewGuid(), Name = "PDF boundary", UserId = user.Id, IsPublic = true, ContributionPolicy = "CC-BY-4.0" };
        db.Users.Add(user);
        db.Trips.Add(trip);
        for (var i = 0; i < regions; i++) db.Regions.Add(new Region
        {
            Id = Guid.NewGuid(), TripId = trip.Id, UserId = user.Id, Name = "Region " + i,
            DisplayOrder = i, Center = new Point(23, 37) { SRID = 4326 }
        });
        db.SaveChanges();
        return trip;
    }

    /// <summary>Injects only browser creation and time; all PDF decisions remain production code.</summary>
    private static TripExportService Service(ApplicationDbContext db, IPlaywright runtime,
        IRazorViewRenderer razor, TimeProvider? clock = null)
    {
        var config = BrowserCaptureBoundaryTests.Configuration("wayfarer.example.org", "http://*:5500");
        return new TripExportService(db, new MapSnapshotService(NullLogger<MapSnapshotService>.Instance, config),
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, null!, razor,
            NullLogger<TripExportService>.Instance, config, new SseService(), Mock.Of<IImageProxyService>())
        { BrowserFactory = () => Task.FromResult(runtime), DeadlineClock = clock ?? TimeProvider.System };
    }

    /// <summary>Successful fixed-size maps and PDF output allow workflow counts to be verified without rendering fixtures.</summary>
    private static (Mock<IPlaywright> Playwright, Mock<IBrowserType> Chromium, Mock<IBrowser> Browser, Mock<IPage> Page) Runtime()
    {
        var runtime = new Mock<IPlaywright>();
        var chromium = new Mock<IBrowserType>();
        var browser = new Mock<IBrowser>();
        var context = new Mock<IBrowserContext>();
        var page = new Mock<IPage>();
        runtime.SetupGet(p => p.Chromium).Returns(chromium.Object);
        chromium.Setup(c => c.LaunchAsync(It.IsAny<BrowserTypeLaunchOptions>())).ReturnsAsync(browser.Object);
        browser.Setup(b => b.NewContextAsync(It.IsAny<BrowserNewContextOptions>())).ReturnsAsync(context.Object);
        context.Setup(c => c.NewPageAsync()).ReturnsAsync(page.Object);
        page.Setup(p => p.GotoAsync(It.IsAny<string>(), It.IsAny<PageGotoOptions>())).ReturnsAsync((string url, PageGotoOptions _) =>
        {
            page.SetupGet(p => p.Url).Returns(url);
            return Mock.Of<IResponse>(r => r.Ok == true && r.Url == url);
        });
        page.Setup(p => p.EvaluateAsync<string>(It.IsAny<string>(), It.IsAny<object>())).ReturnsAsync("data:image/png;base64,AQI=");
        page.Setup(p => p.ScreenshotAsync(It.IsAny<PageScreenshotOptions>())).ReturnsAsync([1, 2]);
        page.Setup(p => p.PdfAsync(It.IsAny<PagePdfOptions>())).ReturnsAsync([3, 4]);
        return (runtime, chromium, browser, page);
    }

    /// <summary>Fires the server's actual timer only after active browser work begins.</summary>
    private sealed class DeadlineClock : TimeProvider
    {
        private Action? _expire;
        public void Expire() => _expire!();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromMinutes(5), dueTime);
            _expire = () => callback(state);
            return Mock.Of<ITimer>();
        }
    }
}
