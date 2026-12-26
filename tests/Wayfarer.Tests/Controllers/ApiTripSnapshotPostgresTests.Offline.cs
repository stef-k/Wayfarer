using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiTripSnapshotPostgresTests
{
    private const string Selector = "X-Wayfarer-Offline-Source";

    /// <summary>The reader selects one root lifetime. Refresh rechecks the grant without rewriting inherited terms.</summary>
    [PostgresFact]
    public async Task OfflineSelection_PreservesSparseCreditsAtCapacityAcrossGrantChange()
    {
        var seed = await SeedAsync();
        await using var db = fixture.CreateContext();
        var trip = await db.Trips.Include(t => t.User).SingleAsync(t => t.Id == seed.Id);
        trip.User.DisplayName = "Author";
        trip.ContributionPolicy = "CC-BY-4.0";
        trip.Name = new string('Κ', 200);
        trip.Credits = TripCreditCodec.Read("""
            [{"sourceTitle":"Archive","licence":"Unfamiliar terms","notices":"Retain this","modifications":""},
             {"contributor":"Contributor","notices":"","modifications":null}]
            """).Concat(Enumerable.Range(1, 30).Select(i => new TripCredit($"Writer {i}", "Book", "CC-BY-4.0",
                "https://example.org/by", "Credit", "Revised", "https://example.org/book"))).ToArray();
        await db.SaveChangesAsync();
        var gate = new ReadGate(pause: false);
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        var id = (await fixture.CreateUserAsync()).Id;
        await TokenAsync(id);
        var source = Source(trip);
        using var viewer = await client.GetAsync($"/api/trips/{trip.Id}");
        using var detail = await ReadJsonAsync(viewer);
        var expected = JsonDocument.Parse(TripCreditCodec.Write(trip.Credits)).RootElement;
        Assert.True(JsonElement.DeepEquals(expected, detail.RootElement.GetProperty("credits")));
        Assert.Equal(source, Assert.Single(viewer.Headers.GetValues(Selector)));

        client.DefaultRequestHeaders.Authorization = new("Bearer", id);
        client.DefaultRequestHeaders.Add(Selector, source);
        foreach (var policy in new[] { "CC-BY-4.0", "CC0-1.0" })
        {
            trip.ContributionPolicy = policy;
            trip.User.DisplayName = policy == "CC0-1.0" ? "New name" : "Author";
            await db.SaveChangesAsync();
            using var response = await client.GetAsync($"https://wayfarer.test/api/trips/{trip.Id}/offline");
            AssertPrivate(response);
            using var json = await ReadJsonAsync(response);
            var body = json.RootElement;
            Assert.Equal("public-trip-offline-1", body.GetProperty("contract").GetString());
            Assert.Equal(id, body.GetProperty("subjectId").GetString());
            Assert.Equal(source, body.GetProperty("source").GetString());
            Assert.Equal(trip.User.DisplayName, body.GetProperty("author").GetString());
            Assert.False(body.GetProperty("mediaOmitted").GetBoolean());
            var graph = body.GetProperty("trip");
            Assert.Equal(trip.Id, graph.GetProperty("id").GetGuid());
            Assert.Equal(trip.Name, graph.GetProperty("name").GetString());
            Assert.True(graph.GetProperty("isPublic").GetBoolean());
            Assert.Equal(policy, graph.GetProperty("contributionPolicy").GetString());
            Assert.True(JsonElement.DeepEquals(expected, graph.GetProperty("credits")));
        }
        AssertNoWrites(gate);
    }

    /// <summary>Compute the selector independently from the persisted root.</summary>
    private static string Source(Trip trip) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes($"wayfarer-offline-1\n{trip.Id:D}\n{trip.TripInstanceId:D}\n{trip.UserId}")));

    /// <summary>Applies to failures as well as authorized snapshots.</summary>
    private static void AssertPrivate(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Null(response.Headers.ETag);
        Assert.Null(response.Content.Headers.LastModified);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }
}
