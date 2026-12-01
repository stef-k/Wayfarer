using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    private const string PrivateCreatePath = "/api/trip-lifecycle/bearer/private-create";

    /// <summary>Option A survives a post-commit lost reply and allows exact replay only.</summary>
    [PostgresFact]
    public async Task PrivateCreate_LostReplyRecoversOriginalShell_AndRejectsChangedInput()
    {
        var user = await fixture.CreateUserAsync();
        await using var verify = fixture.CreateContext();
        verify.ApiTokens.Add(new ApiToken { UserId = user.Id, User = null!, Name = "Private shell", TokenHash = ApiTokenService.HashToken(user.Id) });
        await verify.SaveChangesAsync();
        var drop = true;
        var writerStatus = 0;
        await using var app = await StartAsync(verify, middleware: app => app.Use(async (context, next) =>
        {
            if (!drop || context.Request.Path != PrivateCreatePath + "/write") { await next(); return; }
            drop = false;
            var transport = context.Response.Body;
            await using var sink = new MemoryStream();
            context.Response.Body = sink;
            try
            {
                await next();
                writerStatus = context.Response.StatusCode;
            }
            finally { context.Response.Body = transport; }
            throw new IOException("Controlled lost response after private creation commit");
        }));
        using var client = Bearer(app, user.Id);
        const string body = """{"receiptContract":"trip-lifecycle-receipt-1","name":"Athens","notes":"<p>Notes<img src='https://example.test/a.jpg'></p>"}""";
        var digest = TripLifecycleWire.Digest("private-create", "bearer", user.Id, "json", [], Encoding.UTF8.GetBytes(body));
        using var issued = await client.PostAsJsonAsync(PrivateCreatePath + "/operations",
            new { contract = TripLifecycleWire.Contract, scope = Array.Empty<Guid>(), requestDigest = digest });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        Assert.True(issued.Headers.CacheControl is { Private: true, NoStore: true });
        var permit = await issued.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(9, permit.EnumerateObject().Count());
        Assert.Empty(permit.GetProperty("scope").EnumerateArray());
        Assert.False(await verify.Trips.AnyAsync(trip => trip.UserId == user.Id));

        using var lost = await SendPrivateCreateAsync(client, permit, body);
        Assert.Equal(HttpStatusCode.InternalServerError, lost.StatusCode);
        Assert.Equal(200, writerStatus);
        var (stored, fallback) = await AssertPrivateShellAsync(verify, user.Id);

        using var lookup = await SendPrivateCreateAsync(client, permit);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var recovered = await lookup.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("applied", recovered.GetProperty("state").GetString());
        Assert.Equal(permit.GetProperty("operationId"), recovered.GetProperty("operationId"), JsonElement.DeepEquals);
        var result = recovered.GetProperty("result");
        Assert.Equal("created", result.GetProperty("outcome").GetString());
        Assert.Equal("none", result.GetProperty("continuation").GetString());
        Assert.Equal(stored.Id, result.GetProperty("tripId").GetGuid());
        Assert.Equal(fallback.Id, result.GetProperty("fallbackRegionId").GetGuid());
        Assert.Equal(stored.UpdatedAt, result.GetProperty("updatedAtUtc").GetDateTime());
        Assert.DoesNotContain("example.test", recovered.GetRawText());

        using var replay = await SendPrivateCreateAsync(client, permit, body);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(recovered.GetRawText(), await replay.Content.ReadAsStringAsync());
        using var changed = await SendPrivateCreateAsync(client, permit, body.Replace("Athens", "Changed", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var refusal = await changed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("trip-attempt-digest-mismatch", refusal.GetProperty("code").GetString());
        Assert.False(refusal.TryGetProperty("operationId", out _));
        Assert.Equal(1, await verify.Trips.CountAsync(trip => trip.UserId == user.Id));
        Assert.Equal(1, await verify.Regions.CountAsync(region => region.UserId == user.Id));
        Assert.Single(_warmup.Invocations);

        using var read = await client.GetAsync($"/api/trips/{stored.Id:D}/planning");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        await verify.Trips.Where(trip => trip.Id == stored.Id).ExecuteDeleteAsync();
        using var readAfterDelete = await client.GetAsync($"/api/trips/{stored.Id:D}/planning");
        Assert.Equal(HttpStatusCode.NotFound, readAfterDelete.StatusCode);
        using var historical = await SendPrivateCreateAsync(client, permit, body);
        Assert.Equal(recovered.GetRawText(), await historical.Content.ReadAsStringAsync());
        Assert.False(await verify.Trips.AnyAsync(trip => trip.UserId == user.Id));
        Assert.False(await verify.Regions.AnyAsync(region => region.UserId == user.Id));
    }

    /// <summary>Checks persisted shell values and its single canonical child independently of the receipt.</summary>
    private static async Task<(Trip, Region)> AssertPrivateShellAsync(ApplicationDbContext db, string owner)
    {
        var stored = await db.Trips.AsNoTracking().Include(trip => trip.Regions).SingleAsync(trip => trip.UserId == owner);
        Assert.False(stored.IsPublic);
        Assert.False(stored.ShareProgressEnabled);
        Assert.Equal("Athens", stored.Name);
        Assert.Equal(RichNotes.Normalize("<p>Notes<img src='https://example.test/a.jpg'></p>"), stored.Notes);
        var fallback = Assert.Single(stored.Regions);
        Assert.Equal((owner, "Unassigned Places", 0), (fallback.UserId, fallback.Name, fallback.DisplayOrder));
        return (stored, fallback);
    }

    /// <summary>Sends the exact body or a read-only observation with the same permit.</summary>
    private static async Task<HttpResponseMessage> SendPrivateCreateAsync(HttpClient client, JsonElement permit, string? body = null)
    {
        using var request = body == null
            ? new HttpRequestMessage(HttpMethod.Get, PrivateCreatePath + "/operations/" + permit.GetProperty("operationId").GetGuid())
            : new HttpRequestMessage(HttpMethod.Post, PrivateCreatePath + "/write")
            { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(TripMetadataIdentity.ProofHeader, permit.GetProperty("proof").GetString());
        return await client.SendAsync(request);
    }
}
