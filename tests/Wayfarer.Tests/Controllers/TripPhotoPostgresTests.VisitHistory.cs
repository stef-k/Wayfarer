using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    private const string VisitApi = "https://wayfarer.test/api/mobile/visits/v1/";

    /// <summary>Check privacy on every success and refusal, including missing targets.</summary>
    private static async Task<JsonElement> VisitRead(HttpClient client, object body, string action = "history",
        int status = 200, string? code = null)
    {
        using HttpContent content = body is string raw ? new StringContent(raw, Encoding.UTF8, "application/json") : JsonContent.Create(body);
        using var response = await client.PostAsync(VisitApi + action, content);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.InRange(bytes.Length, 1, 4194304);
        var json = JsonSerializer.Deserialize<JsonElement>(bytes);
        Assert.Equal("owner-visits-1", json.GetProperty("contract").GetString());
        if (code != null) Assert.Equal(2, json.EnumerateObject().Count());
        if (code != null) Assert.Equal(code, json.GetProperty("code").GetString());
        return json;
    }

    /// <summary>Unlinked rows can share an instant. Each page must match the independent UUID slice.</summary>
    [PostgresFact]
    public async Task VisitHistoryTiedPages()
    {
        await using var s = await StartAsync();
        await s.GrantUserAsync();
        using var owner = await s.BearerAsync();
        await using var db = fixture.CreateContext();
        var rows = Enumerable.Range(0, 50).Select(_ => new PlaceVisitEvent
        {
            Id = Guid.NewGuid(), UserId = s.Trip.UserId, TripIdSnapshot = s.Trip.Id,
            ArrivedAtUtc = DateTime.UnixEpoch, LastSeenAtUtc = DateTime.UnixEpoch
        }).ToArray();
        db.AddRange(rows);
        await db.SaveChangesAsync();
        var ids = rows.Select(v => v.Id).OrderDescending().ToArray();
        for (var page = 1; page <= 4; page++)
        {
            var expected = ids.Skip(20 * (page - 1)).Take(20).ToArray();
            var web = await s.OwnerClient.GetFromJsonAsync<JsonElement>($"/api/Visit/search?page={page}");
            Assert.Equal(50, web.GetProperty("totalItems").GetInt32());
            Assert.Equal(expected, web.GetProperty("data").EnumerateArray().Select(v => v.GetProperty("id").GetGuid()));
            var mobile = await VisitRead(owner, page == 1 ? new { } : new { page });
            Assert.Equal(s.Trip.UserId, mobile.GetProperty("subjectId").GetString());
            Assert.Equal(page, mobile.GetProperty("page").GetInt32());
            Assert.Equal(20, mobile.GetProperty("pageSize").GetInt32());
            Assert.Equal(page < 3, mobile.GetProperty("hasMore").GetBoolean());
            Assert.Equal(expected, VisitIds(mobile));
        }
    }

    /// <summary>Keep order and duplicates visible in membership assertions.</summary>
    private static Guid[] VisitIds(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(v => v.GetProperty("visitId").GetGuid()).ToArray();
}
