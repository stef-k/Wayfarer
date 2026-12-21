using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    /// <summary>Resume only the missing detail and rediscover order, additions, removals and changed credentials.</summary>
    [PostgresFact]
    public async Task MobileRefreshReconcilesEachSavedUse()
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        s.Provider.Add();
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        var ids = (await s.EditAsync("add", selections: await s.SelectionsAsync())).Changed;
        await ContextAsync(owner, s.Trip.Id);
        var batch = await ListMobile(s, owner);
        Assert.Equal(ids, batch.Select(i => i.GetProperty("useId").GetGuid()));
        await FetchMobile(s, owner, batch[0], 200);
        s.Provider.Outage = true;
        await FetchMobile(s, owner, batch[1], 503, "preview_unavailable");
        s.Provider.Outage = false;
        await ContextAsync(owner, s.Trip.Id);
        batch = await ListMobile(s, owner);
        await FetchMobile(s, owner, batch[0], 204, check: true);
        await FetchMobile(s, owner, batch[1], 200);
        for (var refresh = 0; refresh < 2; refresh++)
        {
            await ContextAsync(owner, s.Trip.Id);
            foreach (var item in await ListMobile(s, owner))
                await FetchMobile(s, owner, item, 204, check: true);
        }

        // Edit once during provider I/O. Subsequent reads must use current order and fresh proofs.
        s.Provider.PausePreview = async () =>
        {
            s.Provider.PausePreview = null;
            await s.EditAsync("order", order: ids.Reverse().ToArray());
        };
        await FetchMobile(s, owner, batch[0], 409, "refresh_required", true);
        var ordered = await ListMobile(s, owner);
        Assert.Equal(ids.Reverse(), ordered.Select(i => i.GetProperty("useId").GetGuid()));
        await FetchMobile(s, owner, ordered[1], 204, check: true);
        await s.EditAsync("remove", ids[0]);
        await FetchMobile(s, owner, ordered[1], 409, "refresh_required");
        Assert.Equal(ids[1], Assert.Single(await ListMobile(s, owner)).GetProperty("useId").GetGuid());
        var added = Assert.Single((await s.EditAsync("add", selections: [(await s.SelectionsAsync())[0]])).Changed);
        Assert.NotEqual(ids[0], added);
        var fresh = await ListMobile(s, owner);
        await FetchMobile(s, owner, fresh[1], 200);
        await s.EditAsync("share", added, true);
        await s.EditAsync("share", added, false);
        await FetchMobile(s, owner, fresh[1], 409, "refresh_required");
        await FetchMobile(s, owner, (await ListMobile(s, owner))[1], 204, check: true);
    }

    /// <summary>Only a committed cutover marks an existing saved use retired.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MobileConnectionRetirementRequiresPositiveEvidence(bool disconnect)
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        await s.EditAsync("add", selections: await s.SelectionsAsync());
        var initial = Assert.Single(await ListMobile(s, owner));
        await s.ConnectAsync("replacement-key");
        await FetchMobile(s, owner, initial, 409, "refresh_required", true);
        var renewed = Assert.Single(await ListMobile(s, owner));
        await FetchMobile(s, owner, renewed, 204, check: true);
        if (disconnect)
        {
            await using var db = fixture.CreateContext();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE public.trip_photo_profiles SET protected_key = 'unreadable' WHERE subject_id = {s.Trip.UserId}");
            Assert.Equal("unavailable", Assert.Single(await ListMobile(s, owner)).GetProperty("state").GetString());
            await s.DisconnectAsync();
            Assert.Equal("retired", Assert.Single(await ListMobile(s, owner)).GetProperty("state").GetString());
            await s.ConnectAsync("original-key");
        }
        else
        {
            s.Provider.Options.CurrentValue.Enabled = false;
            var capability = await MobileJson(owner, new(HttpMethod.Get, Mobile));
            Assert.False(capability.GetProperty("enabled").GetBoolean());
            Assert.Equal("unavailable", Assert.Single(await ListMobile(s, owner)).GetProperty("state").GetString());
            s.Provider.Options.CurrentValue.Enabled = true;
            await s.ConnectAsync("other-account");
        }
        var retired = Assert.Single(await ListMobile(s, owner));
        Assert.Equal(initial.GetProperty("useId").GetGuid(), retired.GetProperty("useId").GetGuid());
        Assert.Equal("retired", retired.GetProperty("state").GetString());
        var trip = (await ContextAsync(owner, s.Trip.Id)).GetProperty("trip");
        Assert.True(trip.GetProperty("photoHint").GetProperty("gallery").GetBoolean());
    }

    /// <summary>Exact proof expiry, cover edit, Trip replacement and revocation take precedence over warm bytes.</summary>
    [PostgresFact]
    public async Task MobileWaitRechecksLifetimeCoverAndToken()
    {
        var clock = new TimelineFixtureClock(DateTimeOffset.UtcNow);
        await using var s = await StartAsync(clock);
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        var root = s.Trip.Id;
        var cover = new PlanningPhotoScope("trip-cover", root);
        await s.EditAsync("cover-photo", selections: await s.SelectionsAsync(cover), scope: cover);
        var item = Assert.Single(await ListMobile(s, owner, cover.Kind));
        s.Provider.PausePreview = () =>
        {
            clock.Now = clock.Now.AddMinutes(5);
            return Task.CompletedTask;
        };
        await FetchMobile(s, owner, item, 409, "refresh_required", true);
        s.Provider.PausePreview = async () =>
        {
            s.Provider.PausePreview = null;
            await s.EditAsync("cover-url", scope: cover, url: "https://example.org/cover.jpg");
        };
        await FetchMobile(s, owner, Assert.Single(await ListMobile(s, owner, cover.Kind)), 409, "refresh_required");
        Assert.Empty(await ListMobile(s, owner, cover.Kind));
        await s.EditAsync("add", selections: await s.SelectionsAsync());
        item = Assert.Single(await ListMobile(s, owner));
        s.Provider.PausePreview = () => db.ApiTokens.Where(t => t.UserId == s.Trip.UserId).ExecuteDeleteAsync();
        await FetchMobile(s, owner, item, 401, "unauthorized");
        using var renewed = await s.BearerAsync();
        var replacement = Guid.NewGuid();
        s.Provider.PausePreview = () => db.Trips.Where(t => t.Id == root)
            .ExecuteUpdateAsync(q => q.SetProperty(t => t.TripInstanceId, replacement));
        await FetchMobile(s, renewed, item, 409, "refresh_required", true);
        var current = (await ContextAsync(renewed, root)).GetProperty("trip");
        Assert.Equal(replacement, current.GetProperty("photoInstanceId").GetGuid());
        Assert.False(current.TryGetProperty("photoHint", out _));
        await ListMobile(s, renewed, status: 409, error: "refresh_required");
    }
}
