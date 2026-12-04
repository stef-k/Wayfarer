using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Models.Dtos;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>The pending detail response must withhold only the cover withdrawn during its Region lookup.</summary>
    [PostgresFact]
    public async Task TripDetailRechecksEarlierCoverBeforeReturning()
    {
        await using var scenario = await StartAsync();
        var (region, _) = await scenario.AddPlanningAsync();
        await EnableCoverPhotosAsync(scenario);
        var root = new PlanningPhotoScope("trip-cover", scenario.Trip.Id);
        var child = new PlanningPhotoScope("region-cover", region.Id);
        var rootAttachment = await ShareCoverAsync(scenario, root);
        await ShareCoverAsync(scenario, child);
        var route = $"/api/trips/{scenario.Trip.Id:D}";
        var warm = Assert.IsType<ApiTripDto>(await scenario.Visitor.GetFromJsonAsync<ApiTripDto>(route));
        var rootUrl = Assert.IsType<string>(warm.LiveCoverPreviewUrl);
        var childUrl = Assert.IsType<string>(warm.Regions!.Single(item => item.Id == region.Id).LiveCoverPreviewUrl);
        await scenario.AssertImageAsync(rootUrl, HttpStatusCode.OK, conditional: false);

        using var response = await ReadDuringCoverWithdrawalAsync(scenario, route, root, rootAttachment, rootUrl);
        var returned = Assert.IsType<ApiTripDto>(await response.Content.ReadFromJsonAsync<ApiTripDto>());
        Assert.Equal(scenario.Trip.Name, returned.Name);
        Assert.Equal(childUrl, returned.Regions!.Single(item => item.Id == region.Id).LiveCoverPreviewUrl);
        Assert.True(returned.LiveCoverPreviewUrl == null, $"Held detail JSON exposed {returned.LiveCoverPreviewUrl}");
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    /// <summary>The pending catalogue keeps the later live cover, ordinary URL and map fields, not the withdrawn link.</summary>
    [PostgresFact]
    public async Task PublicCatalogueRechecksEarlierCoverBeforeReturning()
    {
        await using var scenario = await StartAsync();
        var prefix = $"Cover catalogue {scenario.Trip.Id:N}";
        const string authoredUrl = "https://images.example.test/canonical.jpg";
        var later = new Trip { Id = Guid.NewGuid(), UserId = scenario.Trip.UserId, Name = $"{prefix} 2", IsPublic = true };
        var authored = new Trip { Id = Guid.NewGuid(), UserId = scenario.Trip.UserId, Name = $"{prefix} 3", IsPublic = true,
            CoverImageUrl = authoredUrl };
        fixture.RegisterTrip(later.Id);
        fixture.RegisterTrip(authored.Id);
        await using (var db = fixture.CreateContext())
        {
            var first = await db.Trips.SingleAsync(item => item.Id == scenario.Trip.Id);
            first.Name = $"{prefix} 1";
            first.CenterLat = 35.30;
            first.CenterLon = 25.16;
            first.Zoom = 12;
            db.AddRange(later, authored);
            await db.SaveChangesAsync();
        }

        await EnableCoverPhotosAsync(scenario);
        var earlierCover = new PlanningPhotoScope("trip-cover", scenario.Trip.Id);
        var earlierAttachment = await ShareCoverAsync(scenario, earlierCover);
        await ShareCoverAsync(scenario, new PlanningPhotoScope("trip-cover", later.Id));
        var route = $"/api/trips/public?sort=name&q={Uri.EscapeDataString(prefix)}";
        var warm = Assert.IsType<CataloguePage>(await scenario.Visitor.GetFromJsonAsync<CataloguePage>(route));
        var earlierUrl = Assert.IsType<string>(warm.Items[0].LiveCoverPreviewUrl);
        var laterUrl = Assert.IsType<string>(warm.Items[1].LiveCoverPreviewUrl);

        using var response = await ReadDuringCoverWithdrawalAsync(scenario, route, earlierCover, earlierAttachment, earlierUrl);
        var returned = Assert.IsType<CataloguePage>(await response.Content.ReadFromJsonAsync<CataloguePage>());
        Assert.Equal(new[] { scenario.Trip.Id, later.Id, authored.Id }, returned.Items.Select(item => item.Id));
        Assert.Equal(3, returned.TotalCount);
        Assert.Equal((35.30, 25.16, 12), (returned.Items[0].CenterLat, returned.Items[0].CenterLon, returned.Items[0].Zoom));
        Assert.Equal(laterUrl, returned.Items[1].LiveCoverPreviewUrl);
        Assert.Equal(authoredUrl, returned.Items[2].CoverImageUrl);
        Assert.Null(returned.Items[2].LiveCoverPreviewUrl);
        Assert.True(returned.Items[0].LiveCoverPreviewUrl == null, $"Held catalogue JSON exposed {returned.Items[0].LiveCoverPreviewUrl}");
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    /// <summary>Seeds an eligible asset shared by the independent cover uses.</summary>
    private static async Task EnableCoverPhotosAsync(TripPhotoScenario scenario)
    {
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
    }

    /// <summary>Attaches and shares through the real protected owner routes.</summary>
    private static async Task<Guid> ShareCoverAsync(TripPhotoScenario scenario, PlanningPhotoScope scope)
    {
        var id = Assert.Single((await scenario.EditAsync("cover-photo", scope: scope,
            selections: await scenario.SelectionsAsync(scope))).Changed);
        Assert.Equal("applied", (await scenario.EditAsync("share", id, true, scope: scope)).State);
        return id;
    }

    /// <summary>Holds the original visitor response during the second preview while the first cover is unshared.</summary>
    private static async Task<HttpResponseMessage> ReadDuringCoverWithdrawalAsync(TripPhotoScenario scenario, string route,
        PlanningPhotoScope scope, Guid attachment, string url)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previews = 0;
        scenario.Provider.PausePreview = () =>
        {
            if (Interlocked.Increment(ref previews) != 2) return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task;
        };
        var held = scenario.Visitor.GetAsync(route);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("applied", (await scenario.EditAsync("share", attachment, false, scope: scope)).State);
            await scenario.AssertImageAsync(url, HttpStatusCode.NotFound);
        }
        finally
        {
            scenario.Provider.PausePreview = null;
            release.TrySetResult();
        }
        return (await held).EnsureSuccessStatusCode();
    }

    /// <summary>Only the catalogue envelope fields this test consumes.</summary>
    private sealed record CataloguePage(ApiPublicTripSummaryDto[] Items, int TotalCount);
}
