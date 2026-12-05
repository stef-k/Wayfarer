using System.Net;
using System.Net.Http.Json;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>A pending exact image is independent of siblings but cannot survive loss of its own shared use.</summary>
    [PostgresTheory]
    [InlineData(false, "sibling")]
    [InlineData(true, "sibling")]
    [InlineData(false, "unshare")]
    [InlineData(true, "remove")]
    [InlineData(false, "replace")]
    public async Task HeldVisitorImageRequiresOnlyItsOwnUnchangedShare(bool planning, string edit)
    {
        await using var scenario = await StartAsync();
        PlanningPhotoScope? scope = planning ? new("place", (await scenario.AddPlanningAsync()).Place.Id) : null;
        scenario.Provider.Add();
        scenario.Provider.Add();
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var selections = await scenario.SelectionsAsync(scope);
        var asset = scenario.LastSelectionIds[0];
        var saved = (await scenario.EditAsync("add", scope: scope, selections: selections)).Changed;
        foreach (var id in saved)
            Assert.Equal("applied", (await scenario.EditAsync("share", id, true, scope: scope)).State);
        var listing = scope == null ? await scenario.PublicAsync() : await scenario.PublicPlanningAsync(scope);
        var url = listing[0].Url;
        Assert.EndsWith(saved[0].ToString("D"), url);
        var warm = await scenario.Visitor.GetByteArrayAsync(url);
        Assert.NotEmpty(warm);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        scenario.Provider.PausePreview = () =>
        {
            if (Interlocked.Increment(ref reads) != 1) return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task;
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        var held = scenario.Visitor.SendAsync(request);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await EditDuringImageReadAsync(scenario, scope, edit, saved, asset);
        }
        finally
        {
            scenario.Provider.PausePreview = null;
            release.TrySetResult();
        }
        using var response = await held;
        var expected = edit == "sibling" ? HttpStatusCode.OK : HttpStatusCode.NotFound;
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Null(response.Headers.Location);
        Assert.Null(response.Headers.ETag);
        Assert.Equal(edit == "sibling" ? warm : [], await response.Content.ReadAsByteArrayAsync());
        await scenario.AssertImageAsync(url, expected);
    }

    /// <summary>Commits the owner edit over the protected route while the visitor still holds the old preview.</summary>
    private static async Task EditDuringImageReadAsync(TripPhotoScenario scenario, PlanningPhotoScope? scope, string edit,
        Guid[] saved, Guid asset)
    {
        if (edit == "replace")
        {
            scenario.Provider.Assets[asset] = scenario.Provider.Assets[asset] with { Changed = true };
            var selections = await scenario.SelectionsAsync(scope);
            var replacement = await scenario.EditAsync("add", scope: scope,
                selections: [selections[Array.IndexOf(scenario.LastSelectionIds, asset)]]);
            Assert.Equal("applied", replacement.State);
            var replacementId = Assert.Single(replacement.Changed);
            Assert.NotEqual(saved[0], replacementId);
            Assert.Equal("applied", (await scenario.EditAsync("share", replacementId, true, scope: scope)).State);
            return;
        }
        var outcome = edit == "remove" ? await scenario.EditAsync("remove", saved[0], scope: scope)
            : await scenario.EditAsync("share", edit == "sibling" ? saved[1] : saved[0], false, scope: scope);
        Assert.Equal("applied", outcome.State);
    }
}
