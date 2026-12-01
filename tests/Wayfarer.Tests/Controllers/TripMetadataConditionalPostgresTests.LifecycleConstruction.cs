using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wayfarer.Models;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>A pre-winner Repeatable Read snapshot must still find the committed receipt.</summary>
    [PostgresFact]
    public async Task LifecycleVersion_AcquiredFenceDoesNotReadStaleSnapshot()
    {
        var source = await SeedAsync();
        await using var verify = fixture.CreateContext();
        var pause = new EarlierReceiptSnapshot();
        await using var app = await StartAsync(verify, [pause]);
        using var client = Bearer(app, source.UserId);
        var body = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, sourceA = source.Id });
        var (path, permit) = await IssueLifecycleAsync(client, "version", source.UserId, [source.Id], body);
        using var misdirected = await client.PostAsync("/api/trips/versions", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, misdirected.StatusCode);

        var early = SendLifecycleAsync(client, path, permit, body);
        try
        {
            await pause.Pinned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var winner = await SendLifecycleAsync(client, path, permit, body);
            Assert.Equal(HttpStatusCode.OK, winner.StatusCode);
            var winnerJson = await winner.Content.ReadAsStringAsync();
            pause.Resume.TrySetResult();
            using var replay = await early;
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(winnerJson, await replay.Content.ReadAsStringAsync());
            Assert.Equal(2, await verify.Trips.CountAsync(trip => trip.UserId == source.UserId));
            Assert.Equal(1, await verify.Set<TripOrigin>().CountAsync(o => o.SourceTripId == source.Id));
        }
        finally { pause.Resume.TrySetResult(); }
    }

    /// <summary>Finish purges its workspace while historical Start identities and exact stored pages remain readable.</summary>
    [PostgresFact]
    public async Task LifecycleFinish_PurgesWorkspaceAndRetainsConstructionManifest()
    {
        var source = await SeedAsync();
        await using var verify = fixture.CreateContext();
        verify.Regions.AddRange(Enumerable.Range(1, 129).Select(order => new Region
        {
            Id = Guid.NewGuid(), TripId = source.Id, UserId = source.UserId, Name = $"Region {order}", DisplayOrder = order
        }));
        await verify.SaveChangesAsync();
        await using var app = await StartAsync(verify);
        using var client = Bearer(app, source.UserId);
        var startBody = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, sourceA = source.Id, sourceB = source.Id });
        var (startPath, startPermit) = await IssueLifecycleAsync(client, "compose-start", source.UserId, [source.Id, source.Id], startBody);
        using var start = await SendLifecycleAsync(client, startPath, startPermit, startBody);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var opened = await start.Content.ReadFromJsonAsync<JsonElement>();
        var openedResult = opened.GetProperty("result");
        var trip = openedResult.GetProperty("tripId").GetGuid();
        var workspace = openedResult.GetProperty("compositionId").GetGuid();
        var origin = openedResult.GetProperty("originId").GetGuid();
        var before = await verify.Trips.AsNoTracking().SingleAsync(t => t.Id == trip);

        var finishBody = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, compositionId = workspace });
        var (finishPath, finishPermit) = await IssueLifecycleAsync(client, "compose-finish", source.UserId, [workspace], finishBody);
        using var finish = await SendLifecycleAsync(client, finishPath, finishPermit, finishBody);
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);
        using var finishReplay = await SendLifecycleAsync(client, finishPath, finishPermit, finishBody);
        Assert.Equal(await finish.Content.ReadAsStringAsync(), await finishReplay.Content.ReadAsStringAsync());
        var closed = (await finish.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
        var saved = await verify.Set<TripComposition>().AsNoTracking().SingleAsync(w => w.Id == workspace);
        Assert.Equal(saved.FinishedAt, closed.GetProperty("finishedAtUtc").GetDateTime());
        Assert.All(new object?[] { saved.SourceAId, saved.SourceBId, saved.SnapshotA, saved.SnapshotB, saved.Mappings,
            saved.ProviderDurationA, saved.ProviderDurationB }, value => Assert.Null(value));
        Assert.True(await verify.Set<TripOrigin>().AnyAsync(o => o.Id == origin && o.TripId == trip));
        Assert.Equal(before.UpdatedAt, await verify.Trips.Where(t => t.Id == trip).Select(t => t.UpdatedAt).SingleAsync());

        using var historical = await SendLifecycleAsync(client, startPath, startPermit);
        Assert.Equal(opened.GetRawText(), await historical.Content.ReadAsStringAsync());
        await AssertManifestAsync(client, startPath, startPermit, opened.GetProperty("manifest"));
    }

    /// <summary>Hashes the received bytes directly and rejects a semantically equivalent alternate serialization.</summary>
    private static async Task AssertManifestAsync(HttpClient client, string path, JsonElement permit, JsonElement manifest)
    {
        Assert.Equal(2, manifest.GetProperty("pageCount").GetInt32());
        Assert.Equal(130, manifest.GetProperty("rowCount").GetInt32());
        var pages = new List<byte[]>();
        foreach (var page in Enumerable.Range(0, 2))
        {
            using var response = await SendLifecycleAsync(client, path, permit, page: page);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            pages.Add(await response.Content.ReadAsByteArrayAsync());
            using var rows = JsonDocument.Parse(pages[^1]);
            Assert.Equal(page == 0 ? 128 : 2, rows.RootElement.GetArrayLength());
        }
        var digest = manifest.GetProperty("digest").GetString();
        Assert.Equal(digest, TripLifecyclePages.Digest(pages.ToArray()));
        using var parsed = JsonDocument.Parse(pages[0]);
        pages[0] = JsonSerializer.SerializeToUtf8Bytes(parsed.RootElement, new JsonSerializerOptions { WriteIndented = true });
        Assert.NotEqual(digest, TripLifecyclePages.Digest(pages.ToArray()));
    }

    /// <summary>Issues the exact protected lifecycle operation used by the routed acceptance tests.</summary>
    private static async Task<(string Path, JsonElement Permit)> IssueLifecycleAsync(HttpClient client, string kind, string subject,
        Guid?[] scope, string body)
    {
        var path = "/api/trip-lifecycle/bearer/" + kind;
        var digest = TripLifecycleWire.Digest(kind, "bearer", subject, "json", scope, Encoding.UTF8.GetBytes(body));
        using var issued = await client.PostAsJsonAsync(path + "/operations", new { contract = TripLifecycleWire.Contract, scope, requestDigest = digest });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        return (path, await issued.Content.ReadFromJsonAsync<JsonElement>());
    }

    /// <summary>Dispatches a write or an observation with the same original proof.</summary>
    private static async Task<HttpResponseMessage> SendLifecycleAsync(HttpClient client, string path, JsonElement permit,
        string? body = null, int? page = null)
    {
        var operation = permit.GetProperty("operationId").GetGuid();
        using var request = body == null
            ? new HttpRequestMessage(HttpMethod.Get, $"{path}/operations/{operation:D}" + (page.HasValue ? $"?page={page}" : ""))
            : new HttpRequestMessage(HttpMethod.Post, path + "/write") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(TripMetadataIdentity.ProofHeader, permit.GetProperty("proof").GetString());
        return await client.SendAsync(request);
    }

    /// <summary>Pins the losing transaction's snapshot before it acquires a fence subsequently released by the winner.</summary>
    private sealed class EarlierReceiptSnapshot : DbCommandInterceptor
    {
        private int paused;
        internal TaskCompletionSource Pinned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (command.Transaction?.IsolationLevel != IsolationLevel.RepeatableRead
                || !command.CommandText.Contains("pg_try_advisory_xact_lock", StringComparison.Ordinal)
                || Interlocked.Exchange(ref paused, 1) != 0) return result;
            await using var read = command.Connection!.CreateCommand();
            read.Transaction = command.Transaction;
            read.CommandText = "SELECT count(*) FROM public.trip_metadata_receipts";
            await read.ExecuteScalarAsync(token);
            Pinned.TrySetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            return result;
        }
    }
}
