using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging;
using Moq;
using Wayfarer.Areas.Api.Controllers;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripEditorControllerTests
{
    /// <summary>Supplies owner-read protection and the authenticated controller context.</summary>
    private static void ConfigureControllerWithUserRole(ControllerBase controller, string userId, string role = "User")
    {
        var httpContext = BuildHttpContextWithUser(userId, role);
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("example.test");
        var services = new Mock<IServiceProvider>();
        services.Setup(provider => provider.GetService(typeof(IDataProtectionProvider)))
            .Returns(new EphemeralDataProtectionProvider());
        httpContext.RequestServices = services.Object;

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };
    }

    /// <summary>Builds a direct editor controller with deterministic public URL generation.</summary>
    private static TripEditorController BuildController(
        ApplicationDbContext db,
        string? webRoot = null,
        Mock<ITripMapThumbnailGenerator>? thumbnailMock = null,
        Mock<ICacheWarmupScheduler>? warmupMock = null)
    {
        var environment = BuildEnvironment(webRoot);
        var controller = new TripEditorController(
            db,
            environment,
            new IconColorProvider(environment),
            thumbnailMock?.Object ?? Mock.Of<ITripMapThumbnailGenerator>(),
            warmupMock?.Object ?? Mock.Of<ICacheWarmupScheduler>(),
            Mock.Of<ITripTagService>(),
            new TripEditorRegionMutationService(db),
            new TripEditorPlaceMutationService(db, environment, new IconColorProvider(environment), new ReverseGeocodingService(new HttpClient(), Mock.Of<ILogger<BaseApiController>>())),
            new TripEditorAreaMutationService(db),
            new TripEditorSegmentMutationService(db),
            Mock.Of<ILogger<TripEditorController>>());

        var url = new Mock<IUrlHelper>(MockBehavior.Strict);
        url.Setup(u => u.RouteUrl(It.IsAny<UrlRouteContext>()))
            .Returns((UrlRouteContext context) =>
            {
                var id = context.Values?.GetType().GetProperty("id")?.GetValue(context.Values);
                var progress = context.Values?.GetType().GetProperty("progress")?.GetValue(context.Values);
                Assert.Equal(PublicTripViewRouteName, context.RouteName);
                Assert.Equal("https", context.Protocol);
                return progress == null
                    ? $"https://example.test/Public/Trips/{id}"
                    : $"https://example.test/Public/Trips/{id}?progress={progress}";
            });
        controller.Url = url.Object;
        return controller;
    }

    /// <summary>Uses the test web root for editor static assets.</summary>
    private static IWebHostEnvironment BuildEnvironment(string? webRoot = null)
    {
        var mock = new Mock<IWebHostEnvironment>();
        mock.SetupGet(e => e.WebRootPath).Returns(webRoot ?? Path.GetTempPath());
        return mock.Object;
    }
}
