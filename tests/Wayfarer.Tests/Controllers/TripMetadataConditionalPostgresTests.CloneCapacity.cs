using System.Xml.Linq;
using Wayfarer.Parsers;
using Wayfarer.Tests.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripMetadataConditionalPostgresTests
{
    /// <summary>Exercises authored metadata through both clone adapters and recovers the exact historical outcome.</summary>
    [PostgresTheory]
    [InlineData(194, 0, false, false)]
    [InlineData(200, 31, false, true)]
    [InlineData(0, 0, false, false)]
    [InlineData(12, 32, true, false)]
    [InlineData(12, 32, false, true)]
    [InlineData(12, 32, false, false)]
    [InlineData(12, 26, false, false, 262100)]
    [InlineData(12, 26, false, false, 261970)]
    [InlineData(12, 26, false, true, 261700)]
    [InlineData(12, 31, false, false)]
    [InlineData(13, 26, false, false, 262100)]
    [InlineData(193, 0, false, false)]
    [InlineData(1, 0, false, false)]
    public async Task LifecycleClone_Capacity(int length, int count, bool duplicate, bool web, int target = 0)
    {
        var source = await SeedAsync();
        var destination = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var owner = await WebAsync(app, source.UserId);
        using var client = web ? await WebAsync(app, destination.UserId) : Bearer(app, destination.UserId);
        if (web)
        {
            client.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
            client.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
        }
        var name = length == 1 ? string.Concat(Enumerable.Repeat("🌍", 100)) : length == 0 ? new string('α', 192) + "🌍voyage" : new string('a', length);
        var author = await db.Users.Where(u => u.Id == source.UserId).Select(u => u.DisplayName).SingleAsync();
        var grant = new TripCredit(author, name, "CC-BY-4.0");
        var credits = CapacityCredits(grant, count, duplicate, target, !web && length != 13);
        using var edit = await PatchAsync(owner, source.Id, true,
            new { name = source.Name, contributionPolicy = (string?)null, credits = Array.Empty<object>() },
            new { name, contributionPolicy = grant.Licence, credits = JsonSerializer.SerializeToElement(credits, JsonSerializerOptions.Web) });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var raw = await db.Database.SqlQuery<int>($"SELECT length(\"Credits\"::text) AS \"Value\" FROM \"Trips\" WHERE \"Id\" = {source.Id}").SingleAsync();
        output.WriteLine($"edit={edit.StatusCode} canonical={TripCreditCodec.Write(credits).Length} jsonb={raw}");
        var saved = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == source.Id);
        Assert.Equal(name, saved.Name);
        Assert.Equal(credits, saved.Credits);
        if (length == 13)
        {
            Assert.Equal(262463, raw);
            return;
        }
        var expected = credits.Append(grant).Distinct().ToArray();
        var candidate = JsonSerializer.Serialize(expected, JsonSerializerOptions.Web);
        var normalized = await db.Database.SqlQuery<string>($"SELECT ({candidate}::jsonb)::text AS \"Value\"").SingleAsync();
        output.WriteLine($"candidate={candidate.Length} jsonb={normalized.Length}");
        if (target == 262100)
        {
            Assert.Equal((262255, 259632), (candidate.Length, normalized.Length));
            Assert.Throws<FormatException>(() => TripCreditCodec.ReadStored(normalized));
        }
        if (target == 261700) Assert.Equal((261855, 262232), (candidate.Length, normalized.Length));
        var body = JsonSerializer.Serialize(new { receiptContract = TripLifecycleWire.Contract, sourceTripId = source.Id });
        var form = new Dictionary<string, string> { ["receiptContract"] = TripLifecycleWire.Contract, ["id"] = source.Id.ToString("D") };
        var (path, permit) = web
            ? ("/api/trip-lifecycle/web/clone", await IssueFormLifecycleAsync(client, "clone", destination.UserId, [source.Id], form, ["receiptContract", "id"]))
            : await IssueLifecycleAsync(client, "clone", destination.UserId, [source.Id], body);
        Task<HttpResponseMessage> Write() => web ? SendFormLifecycleAsync(client, "clone", permit, form) : SendLifecycleAsync(client, path, permit, body);
        using var before = await SendLifecycleAsync(client, path, permit);
        Assert.Equal("unobserved", (await before.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        using var response = await Write();
        await db.Trips.Where(t => t.Id == source.Id).ExecuteUpdateAsync(set => set.SetProperty(t => t.IsPublic, false));
        using var lookup = await SendLifecycleAsync(client, path, permit);
        using var replay = await Write();
        var refused = count == 32 && !duplicate || target == 262100;
        Assert.Equal(refused ? HttpStatusCode.BadRequest : HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Equal(response.StatusCode, replay.StatusCode);
        var json = await lookup.Content.ReadAsStringAsync();
        Assert.Equal(json, await response.Content.ReadAsStringAsync());
        Assert.Equal(json, await replay.Content.ReadAsStringAsync());
        var evidence = JsonSerializer.Deserialize<JsonElement>(json);
        var operation = permit.GetProperty("operationId").GetGuid();
        var rows = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM trip_metadata_receipts WHERE operation_id = {operation}").SingleAsync();
        var copies = await db.Trips.AsNoTracking().Where(t => t.UserId == destination.UserId && t.Id != destination.Id).ToListAsync();
        output.WriteLine($"rows={rows} issue=200 write={(int)response.StatusCode} copies={copies.Count} lookup=200 replay={(int)replay.StatusCode} {json}");
        Assert.Equal(1, rows);
        Assert.Equal(operation, evidence.GetProperty("operationId").GetGuid());
        Assert.False(evidence.GetProperty("futureEffects").GetBoolean());
        Assert.True(evidence.GetProperty("receiptRetainUntilUtc").GetDateTime() > evidence.GetProperty("completedAtUtc").GetDateTime());
        if (refused)
        {
            Assert.Empty(copies);
            Assert.False(await db.Regions.AnyAsync(r => r.UserId == destination.UserId));
            Assert.False(await db.Set<TripOrigin>().AnyAsync(r => r.SourceTripId == source.Id));
            Assert.Equal("terminalUnapplied", evidence.GetProperty("state").GetString());
            Assert.Equal("unapplied", evidence.GetProperty("historicalOutcome").GetString());
            Assert.Equal("clone-attribution-invalid", evidence.GetProperty("code").GetString());
            Assert.False(evidence.TryGetProperty("result", out _));
            Assert.False(evidence.TryGetProperty("manifest", out _));
            return;
        }
        var copy = Assert.Single(copies);
        fixture.RegisterTrip(copy.Id);
        Assert.Equal("applied", evidence.GetProperty("state").GetString());
        Assert.Equal(copy.Id, evidence.GetProperty("result").GetProperty("tripId").GetGuid());
        Assert.False(copy.IsPublic);
        Assert.False(copy.ShareProgressEnabled);
        Assert.Null(copy.ContributionPolicy);
        Assert.Equal(expected, copy.Credits);
        Assert.Equal(name[..(length <= 1 ? 192 : Math.Min(193, length))] + " (Copy)", copy.Name);
        output.WriteLine($"private copy units={copy.Name.Length} credits={copy.Credits.Count}");
        if (target == 261970)
        {
            var exporter = PortableFieldsPolicyPostgresTests.Exporter(db, destination.UserId);
            var xml = XDocument.Parse(exporter.GenerateGoogleMyMapsKml(copy.Id));
            Assert.Equal(expected, WayfarerKmlParser.ReadGoogleAttribution(xml)?.Credits);
            xml.Descendants(xml.Root!.Name.Namespace + "description").First().Value = "different";
            Assert.Throws<FormatException>(() => WayfarerKmlParser.ReadGoogleAttribution(xml));
        }
        if (target == 261700 || length == 1)
        {
            using var editor = await WebAsync(app, destination.UserId);
            var originals = JsonSerializer.SerializeToElement(copy.Credits, JsonSerializerOptions.Web);
            using var rename = await PatchAsync(editor, copy.Id, true, new { name = copy.Name, credits = originals },
                new { name = "Edited", credits = originals });
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
            Assert.True(await db.Trips.AnyAsync(t => t.Id == copy.Id && t.Name == "Edited"));
        }
    }

    /// <summary>Measure the actual serializer, optionally trading ASCII for equal-size escaped Unicode.</summary>
    private static TripCredit[] CapacityCredits(TripCredit grant, int count, bool duplicate, int target, bool unicode)
    {
        var credits = Enumerable.Range(0, count).Select(i => grant with { Notices = $"Notice {i}" }).ToArray();
        if (duplicate) credits[0] = grant;
        if (target > 0)
        {
            for (var i = 0; i < count; i++)
                credits[i] = credits[i] with { Licence = new string('x', 4000), Notices = i + new string('y', 3998), Modifications = new string('z', 1600) };
            var room = target - TripCreditCodec.Write(credits).Length;
            for (var i = 0; room > 0; i++, room -= 400)
                credits[i] = credits[i] with { Modifications = new string('z', 1600 + Math.Min(room, 400)) };
            if (unicode) credits[0] = credits[0] with { Licence = new string('α', 600) + new string('x', 400) };
        }
        return credits;
    }
}
