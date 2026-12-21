using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Tests.Util;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    private const string Mobile = "https://wayfarer.test/api/mobile/photos/v1";
    private const string PhotoHeader = "X-Wayfarer-Photo-";

    /// <summary>Read through real routing and check the owner-only response policy, including failures.</summary>
    private static async Task<JsonElement> MobileJson(HttpClient client, HttpRequestMessage request, int status = 200,
        string? error = null, bool planning = false)
    {
        using var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        if (error == "busy") Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        if (planning)
        {
            Assert.Equal("1", response.Headers.GetValues(PhotoHeader + "Context").Single());
            Assert.Equal("owner-photos-1", response.Headers.GetValues(PhotoHeader + "Contract").Single());
        }
        var body = JsonSerializer.Deserialize<JsonElement>(bytes);
        if (error != null) Assert.Equal(error, Assert.Single(body.EnumerateObject()).Value.GetString());
        Console.WriteLine($"{request.RequestUri?.AbsolutePath} {status} {error} mobile={bytes.Length}");
        return body;
    }

    /// <summary>Resolve exact supported owner context, never a public or filtered projection.</summary>
    private static Task<JsonElement> ContextAsync(HttpClient client, Guid id, int status = 200, string? code = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"https://wayfarer.test/api/trips/{id}/planning");
        request.Headers.Add(PhotoHeader + "Context", "1");
        return MobileJson(client, request, status, code, true);
    }

    /// <summary>Discovery cannot perform provider work even with a warm derivative or disabled policy.</summary>
    private static async Task<JsonElement[]> ListMobile(TripPhotoScenario s, HttpClient client,
        string kind = "trip", Guid? id = null, Guid? instance = null, int status = 200, string? error = null)
    {
        var target = new MobilePhotoTarget(kind, id ?? s.Trip.Id, instance ?? s.Trip.TripInstanceId,
            s.Trip.Id, s.Trip.TripInstanceId);
        var request = new HttpRequestMessage(HttpMethod.Post, Mobile + "/list")
        {
            Content = JsonContent.Create(new { subjectId = s.Trip.UserId, target })
        };
        var calls = s.Provider.Credentials.Count;
        var body = await MobileJson(client, request, status, error);
        Assert.Equal(calls, s.Provider.Credentials.Count);
        if (status != 200) return [];
        Assert.Equal(JsonValueKind.Null, body.GetProperty("next").ValueKind);
        Assert.Equal(target, body.GetProperty("target").Deserialize<MobilePhotoTarget>(JsonSerializerOptions.Web));
        var items = body.GetProperty("items").EnumerateArray().ToArray();
        foreach (var item in items)
        {
            Assert.Equal(3, item.EnumerateObject().Count());
            Assert.Equal(item.GetProperty("state").GetString() == "candidate", item.GetProperty("reference").ValueKind == JsonValueKind.String);
            Console.WriteLine($"{kind} {target.Instance} {item.GetProperty("useId")} {item.GetProperty("state")}");
        }
        return items;
    }

    /// <summary>Exercise live verification with validators and a Range that cannot bypass it.</summary>
    private static async Task<byte[]> FetchMobile(TripPhotoScenario s, HttpClient client, JsonElement item, int status,
        string? error = null, bool check = false, string size = "detail")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Mobile + "/preview");
        request.Headers.Add(PhotoHeader + "Reference", item.GetProperty("reference").GetString());
        request.Headers.Add(PhotoHeader + "Size", size);
        if (check) request.Headers.Add(PhotoHeader + "Check", "1");
        request.Headers.Add("Range", "bytes=0-8");
        request.Headers.Add("If-None-Match", "*");
        var peer = s.Provider;
        var calls = peer.Credentials.Count;
        var raw = peer.PreviewBytes;
        var metadata = peer.MetadataBytes;
        using var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var count = peer.Credentials.Count - calls;
        Console.WriteLine($"{item.GetProperty("useId")} {size} check={check} {(int)response.StatusCode} {error} mobile={bytes.Length} calls={count} raw={peer.PreviewBytes - raw} metadata={peer.MetadataBytes - metadata}");
        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Null(response.Headers.ETag);
        if (error != null)
        {
            Assert.Equal(error, JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("code").GetString());
            return bytes;
        }
        Assert.Equal(3, count);
        Assert.Equal(size, response.Headers.GetValues(PhotoHeader + "Size").Single());
        if (check) Assert.Empty(bytes);
        else Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        return bytes;
    }

    /// <summary>Interleave sizes of one approved source, including detail confirmation and no enlargement.</summary>
    [PostgresFact]
    public async Task MobileRepresentationsUseVerifiedSource()
    {
        await using var s = await StartAsync();
        using var owner = await s.BearerAsync();
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        var landscape = File.ReadAllBytes(Path.Combine(ImageHelperSupervisorTests.Fixtures, "photo.jpg"));
        using var portrait = new MagickImage(landscape);
        portrait.Rotate(90);
        foreach (var source in new[] { landscape, portrait.ToByteArray(), TripPhotoImmichFixture.Image() })
        {
            s.Provider.PreviewBody = source;
            var id = Assert.Single((await s.EditAsync("add", selections: await s.SelectionsAsync())).Changed);
            var use = Assert.Single(await ListMobile(s, owner));
            using var input = new MagickImage(source);
            foreach (var (size, box) in new[] { ("thumbnail", 320), ("detail", 1280), ("preview", 800), ("thumbnail", 320) })
            {
                var bytes = await FetchMobile(s, owner, use, 200, size: size);
                using var output = new MagickImage(bytes);
                var scale = Math.Min(1d, (double)box / Math.Max(input.Width, input.Height));
                Console.WriteLine($"{size} {input.Width}x{input.Height} -> {output.Width}x{output.Height}");
                Assert.InRange(Math.Abs(output.Width - scale * input.Width), 0, 1);
                Assert.InRange(Math.Abs(output.Height - scale * input.Height), 0, 1);
                Assert.True(Math.Max(output.Width, output.Height) <= box);
            }
            await FetchMobile(s, owner, use, 204, check: true);
            await s.EditAsync("remove", id);
        }
    }

    /// <summary>Neither ordinary nor retained reads may turn provider ambiguity into a retirement signal.</summary>
    [PostgresFact]
    public async Task MobileChangeRequiresCompleteImageAndFinalAuthority()
    {
        await using var db = fixture.CreateContext();
        string? withdraw = null;
        var validations = 0;
        await using var s = await StartAsync(validation: async (bytes, limit, ct) =>
        {
            validations++;
            var validation = ImageProxyHelper.Supervisor.ValidateCompleteAsync(bytes, limit, ct);
            if (withdraw != null)
                await db.ApiTokens.Where(t => t.UserId == withdraw).ExecuteDeleteAsync(ct);
            return await validation;
        });
        using var client = await s.BearerAsync();
        s.Provider.Add();
        await s.ConnectAsync("original-key");
        await s.EditAsync("add", selections: await s.SelectionsAsync());
        var use = Assert.Single(await ListMobile(s, client));
        await FetchMobile(s, client, use, 204, check: true);
        Assert.Equal(0, validations);
        // The entire approved JPEG can precede an incomplete or complete second image.
        var approved = TripPhotoImmichFixture.Image();
        byte[] brokenPair = [.. approved, .. approved[..40], 0xff, 0xd9];
        byte[] pair = [.. approved, .. approved];
        var truncated = File.ReadAllBytes(Path.Combine(ImageHelperSupervisorTests.Fixtures, "jpeg-truncated-entropy-with-eoi.jpg"));
        foreach (var check in new[] { false, true })
        {
            foreach (var body in new[] { Array.Empty<byte>(), "<html>maintenance</html>"u8.ToArray(), truncated, brokenPair, pair })
            {
                s.Provider.PreviewBody = body;
                await FetchMobile(s, client, use, 503, "preview_unavailable", check);
            }
            s.Provider.PreviewBody = TripPhotoImmichFixture.Image(true);
            s.Provider.PreviewStatus = 206;
            await FetchMobile(s, client, use, 503, "preview_unavailable", check);
            s.Provider.PreviewStatus = 200;
            await FetchMobile(s, client, use, 409, "preview_changed", check);
        }
        // The same reference must still confirm the original attachment without reselection.
        s.Provider.PreviewBody = approved;
        await FetchMobile(s, client, use, 200);
        await FetchMobile(s, client, use, 204, check: true);
        s.Provider.PreviewBody = TripPhotoImmichFixture.Image(true);
        // Fail only the post-validation lifecycle check, then revoke while validation owns the request.
        var seen = 0;
        s.Provider.BeforeMetadata = () =>
        {
            if (++seen == 2) throw new IOException("Synthetic final metadata outage");
            return Task.CompletedTask;
        };
        await FetchMobile(s, client, use, 503, "preview_unavailable");
        Assert.Equal(2, seen);
        s.Provider.BeforeMetadata = null;
        withdraw = s.Trip.UserId;
        await FetchMobile(s, client, use, 401, "unauthorized", true);
        Assert.True(validations > 0);
    }
}
