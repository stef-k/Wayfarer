using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiLocationProviderCreatePostgresTests
{
    private const string BatchRoute = "/api/location/check-in/batch";
    private const string BatchCapture = """{"latitude":10,"longitude":20,"accuracy":5,"timestamp":"2026-12-01T12:00:00Z"}""";

    /// <summary>Routes refusals before any insert, including a bad last wrapper and streamed multibyte boundaries.</summary>
    [PostgresFact]
    public async Task BatchEnvelope_RefusesAllBeforeAdmission_AndAcceptsExactBounds()
    {
        var protection = new EphemeralDataProtectionProvider();
        var (owner, token) = await SeedAsync("geoapify", protection);
        using var provider = new ControlledProvider();
        var keys = Enumerable.Range(0, 9).Select(_ => Guid.NewGuid()).ToArray();
        var good = Item(keys[0]);
        var badLast = Item(keys[1])[..^1] + ",\"dryRun\":true}";
        var duplicateMember = Item(keys[1], """{"latitude":10,"\u004catitude":11,"longitude":20}""");
        var nestedDuplicate = Item(keys[1], """{"metadata":[{"tag":1,"Tag":2}]}""");
        var duplicateKey = Item(keys[0]).Replace(keys[0].ToString(), keys[0].ToString().ToUpperInvariant());
        var invalidBodies = new[]
        {
            Envelope(good, badLast), Envelope(good, duplicateMember), Envelope(good, nestedDuplicate),
            Envelope(good, duplicateKey), Envelope(Item(Guid.Empty)), Envelope(keys.Select(key => Item(key)).ToArray()),
            Envelope(), Envelope(good).Replace("\"items\"", "\"Items\""), Envelope(good)[..^1],
            """{"items":[],"\u0069tems":[]}"""
        };
        var exact = Envelope(keys.Take(8).Select(key => Item(key)).ToArray());
        var filler = new string('é', (65_536 - Encoding.UTF8.GetByteCount(exact)) / 2 - 20);
        exact = exact.Insert(exact.IndexOf("\"accuracy\"", StringComparison.Ordinal), $"\"unused\":\"{filler}\",");
        exact = exact.PadRight(exact.Length + 65_536 - Encoding.UTF8.GetByteCount(exact));
        Assert.Equal(65_536, Encoding.UTF8.GetByteCount(exact));

        await WithHostAsync(protection, provider, [], async client =>
        {
            foreach (var invalid in invalidBodies)
                await AssertBatchRefusal(client, BatchRequest(token, invalid), HttpStatusCode.BadRequest);
            await AssertBatchRefusal(client, BatchRequest("absent", Envelope(good)), HttpStatusCode.Unauthorized);
            using (var cookieOnly = BatchRequest(token, Envelope(good)))
            {
                await WebCookieAsync(client, owner);
                cookieOnly.Headers.Authorization = null;
                await AssertBatchRefusal(client, cookieOnly, HttpStatusCode.Unauthorized);
            }

            var wrongType = BatchRequest(token, Envelope(good));
            wrongType.Content!.Headers.ContentType = new("application/problem+json");
            await AssertBatchRefusal(client, wrongType, HttpStatusCode.UnsupportedMediaType);
            var compression = BatchRequest(token, Envelope(good));
            compression.Content!.Headers.ContentEncoding.Add("gzip");
            await AssertBatchRefusal(client, compression, HttpStatusCode.UnsupportedMediaType);
            var hasGlobalKey = BatchRequest(token, Envelope(good));
            hasGlobalKey.Headers.Add("Idempotency-Key", keys[0].ToString());
            await AssertBatchRefusal(client, hasGlobalKey, HttpStatusCode.BadRequest);

            var badUtf8 = BatchRequest(token, "");
            badUtf8.Content?.Dispose();
            var bytes = Encoding.UTF8.GetBytes(Envelope(good, Item(keys[1], """{"ignored":"~"}""")));
            bytes[Array.IndexOf(bytes, (byte)'~')] = 0xff;
            badUtf8.Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("application/json") } };
            await AssertBatchRefusal(client, badUtf8, HttpStatusCode.BadRequest);

            await AssertBatchRefusal(client, await StreamedBatchAsync(token, exact + " "), HttpStatusCode.RequestEntityTooLarge);
            await using var db = fixture.CreateContext();
            Assert.False(await db.Locations.AnyAsync(row => row.UserId == owner));
            Assert.Equal(0, provider.Calls);

            using var request = await StreamedBatchAsync(token, exact);
            request.Content!.Headers.ContentEncoding.Add("identity");
            using var response = await client.SendAsync(request);
            var reply = await BatchReplyAsync(response);
            var results = reply.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(new[] { "results" }, reply.EnumerateObject().Select(field => field.Name));
            Assert.Equal(keys.Take(8), results.Select(result => result.GetProperty("key").GetGuid()));
            Assert.All(results, result => AssertBatchResult(result, "stored"));
            Assert.Equal(8, await db.Locations.CountAsync(row => row.UserId == owner));
            Assert.Equal(8, provider.Calls);
        });
    }

    /// <summary>Uses the frozen individual capture JSON as an item without reserializing it.</summary>
    private static string Item(Guid key, string capture = BatchCapture) =>
        $$"""{"key":"{{key:D}}","capture":{{capture}}}""";

    /// <summary>Assembles the ordered transport-only wrapper.</summary>
    private static string Envelope(params string[] items) => "{\"items\":[" + string.Join(',', items) + "]}";

    /// <summary>Builds a strict bearer request for the batch route.</summary>
    private static HttpRequestMessage BatchRequest(string token, string body) => new(HttpMethod.Post, BatchRoute)
    {
        Headers = { Authorization = new("Bearer", token) },
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    /// <summary>Sends the exact encoded size from a stream that cannot advertise Content-Length.</summary>
    private static async Task<HttpRequestMessage> StreamedBatchAsync(string token, string body)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(body));
        await pipe.Writer.CompleteAsync();
        var request = BatchRequest(token, "");
        request.Content?.Dispose();
        request.Content = new StreamContent(pipe.Reader.AsStream())
        {
            Headers = { ContentType = new("application/json") }
        };
        Assert.Null(request.Content.Headers.ContentLength);
        return request;
    }

    /// <summary>A whole-request refusal carries no per-item evidence and is not cacheable.</summary>
    private static async Task AssertBatchRefusal(HttpClient client, HttpRequestMessage request, HttpStatusCode status)
    {
        using (request)
        using (var reply = await client.SendAsync(request))
        {
            Assert.Equal(status, reply.StatusCode);
            Assert.True(reply.Headers.CacheControl?.NoStore);
            Assert.DoesNotContain("\"results\"", await reply.Content.ReadAsStringAsync());
        }
    }

    /// <summary>Reads a complete ordered exchange with the required media and cache headers.</summary>
    private static async Task<JsonElement> BatchReplyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Asserts exact field sets, including the absence of inapplicable ID or code fields.</summary>
    private static void AssertBatchResult(JsonElement result, string state, string? code = null)
    {
        Assert.Equal(state, result.GetProperty("state").GetString());
        if (state == "stored") Assert.True(result.GetProperty("locationId").GetInt32() > 0);
        if (code != null) Assert.Equal(code, result.GetProperty("code").GetString());
        var fields = state == "stored" ? new[] { "key", "locationId", "state" }
            : code != null ? new[] { "code", "key", "state" } : ["key", "state"];
        Assert.Equal(fields, result.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
    }
}
