using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiTripSnapshotPostgresTests
{
    /// <summary>Only a verified bearer on the planning route can confirm this specific Trip is absent.</summary>
    [PostgresFact]
    public async Task VerifiedPlanningAbsenceIsDistinctFromGenericNotFound()
    {
        var user = await fixture.CreateUserAsync();
        await TokenAsync(user.Id);
        var absent = Guid.NewGuid();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, new ReadGate(pause: false));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Id);
        using var response = await client.GetAsync($"/api/trips/{absent}/planning");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.True(json.RootElement.TryGetProperty("code", out var code), body);
        Assert.Equal("trip_not_found", code.GetString());
        Assert.Equal(absent, json.RootElement.GetProperty("tripId").GetGuid());
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);

        foreach (var path in new[] { $"/api/trips/{absent}", $"/api/unmatched/{absent}" })
        {
            using var generic = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, generic.StatusCode);
            using var error = JsonDocument.Parse(await generic.Content.ReadAsStringAsync());
            Assert.Equal(404, error.RootElement.GetProperty("status").GetInt32());
            Assert.False(error.RootElement.TryGetProperty("code", out _));
        }
    }

    /// <summary>Missing and invalid credentials cannot confirm absence on the planning route.</summary>
    [PostgresTheory]
    [InlineData(null)]
    [InlineData("invalid-bearer")]
    public async Task UnverifiedPlanningAbsenceIsDenied(string? bearer)
    {
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, new ReadGate(pause: false));
        using var client = app.GetTestClient();
        if (bearer != null) client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
        using var denied = await client.GetAsync($"/api/trips/{Guid.NewGuid()}/planning");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.DoesNotContain("trip_not_found", await denied.Content.ReadAsStringAsync());
    }

    /// <summary>An existing public Trip exposes its graph and planning together only to its owner.</summary>
    [PostgresFact]
    public async Task ExistingPlanningReadRequiresOwnerEvenForPublicTrip()
    {
        var trip = await SeedAsync();
        var other = await fixture.CreateUserAsync();
        await TokenAsync(other.Id);
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, new ReadGate(pause: false));
        using var client = app.GetTestClient();
        var path = $"/api/trips/{trip.Id}/planning";
        client.DefaultRequestHeaders.Add(ReplacementHeader, "1");
        client.DefaultRequestHeaders.Authorization = new("Bearer", other.Id);
        using var denied = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.DoesNotContain("trip_not_found", await denied.Content.ReadAsStringAsync());

        Assert.DoesNotContain("replacementBase", await denied.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Remove(ReplacementHeader);
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        using var owner = await client.GetAsync(path);
        using var envelope = await ReadJsonAsync(owner);
        Assert.True(owner.Headers.CacheControl?.Private);
        Assert.True(owner.Headers.CacheControl?.NoStore);
        using var detail = await client.GetAsync($"/api/trips/{trip.Id}");
        using var graph = await ReadJsonAsync(detail);
        Assert.True(JsonElement.DeepEquals(graph.RootElement, envelope.RootElement.GetProperty("trip")));
        Assert.False(envelope.RootElement.TryGetProperty("replacementBase", out _));
        var planning = envelope.RootElement.GetProperty("planning");
        Assert.Equal(Place(trip).Id.ToString(), Assert.Single(planning.GetProperty("places").EnumerateObject()).Name);
        Assert.Equal(trip.Segments.Single().Id.ToString(), Assert.Single(planning.GetProperty("segments").EnumerateObject()).Name);
    }

    /// <summary>A lookup failure and a preparation deadline cannot certify root loss or session revocation.</summary>
    [PostgresTheory]
    [InlineData("fault")]
    [InlineData("timeout")]
    [InlineData("cancel")]
    public async Task MobilePhotoLookupFailure(string mode)
    {
        var trip = await SeedAsync();
        var gate = new ReadGate(identity: true);
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        client.BaseAddress = new("https://wayfarer.test");
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        client.DefaultRequestHeaders.Add("X-Wayfarer-Photo-Context", "1");
        using var cancel = new CancellationTokenSource();
        var planning = $"/api/trips/{trip.Id}/planning";
        var pending = client.GetAsync(mode == "fault" ? planning : "/api/mobile/photos/v1", cancel.Token);
        await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (mode == "cancel")
        {
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            return;
        }
        if (mode == "fault") gate.Release.SetException(new IOException("Simulated lookup fault"));
        using var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        Assert.True(result.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("{\"code\":\"unavailable\"}", await result.Content.ReadAsStringAsync());
        if (mode == "fault") Assert.True(result.Headers.Contains("X-Wayfarer-Photo-Contract"));
        using var fresh = await client.GetAsync(planning);
        using var graph = await ReadJsonAsync(fresh);
        var segment = Assert.Single(graph.RootElement.GetProperty("trip").GetProperty("segments").EnumerateArray());
        Assert.False(segment.TryGetProperty("photoInstanceId", out _));
    }

    /// <summary>A rename committed between root and child queries cannot split selected and graph facts.</summary>
    [PostgresFact]
    public async Task ScheduleOpenUsesOneSnapshotThroughChildHydration()
    {
        var trip = await SeedAsync(false);
        var gate = new ReadGate();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var reader = app.GetTestClient();
        reader.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        reader.DefaultRequestHeaders.Add(ReplacementHeader, "1");
        const string path = "/api/trips/planning/schedule/v1/open";
        var key = new { tripId = trip.Id, trip.TripInstanceId, type = "place", Place(trip).Id, entryId = (Guid?)null };
        var pending = reader.PostAsJsonAsync(path, key);
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await db.Places.Where(p => p.Id == key.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, "After"));
        }
        finally { gate.Release.TrySetResult(); }
        using var before = await pending;
        using var after = await reader.PostAsJsonAsync(path, key);
        foreach (var (response, name) in new[] { (before, "Before"), (after, "After") })
        {
            using var json = await ReadJsonAsync(response);
            Assert.DoesNotContain("replacementBase", json.RootElement.GetRawText());
            Assert.Equal(name, json.RootElement.GetProperty("target").GetProperty("name").GetString());
            Assert.Equal(name, json.RootElement.GetProperty("trip").GetProperty("regions")[0]
                .GetProperty("places")[0].GetProperty("name").GetString());
        }
        Assert.Equal(System.Data.IsolationLevel.RepeatableRead, gate.Isolation);
        Assert.Equal("on", gate.ReadOnly);
        AssertNoWrites(gate);
    }
}
