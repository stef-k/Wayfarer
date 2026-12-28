using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class ApiTripSnapshotPostgresTests
{
    private const string ReplacementHeader = "X-Wayfarer-Trip-Replacement";

    /// <summary>Independent length-framed UTF-8 vector fixes scope order, spelling and the restore boundary.</summary>
    [Fact]
    public void ReplacementComparisonBindsAuthorityRootLifetimeAndMarker()
    {
        var authority = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var id = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var lifetime = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var marker = Guid.Parse("abcdefab-cdef-abcd-efab-cdefabcdefab");
        var value = TripReplacement.Format(authority, id, lifetime, marker);
        Assert.Equal($"r1.f5a689f4d82bdfe1e241ddbb7f7d9c21604bcd6ba55efd17c744bd788539294d.{marker:D}", value);
        Assert.NotEqual(value, TripReplacement.Format(Guid.NewGuid(), id, lifetime, marker));
        Assert.NotEqual(value, TripReplacement.Format(authority, Guid.NewGuid(), lifetime, marker));
        Assert.NotEqual(value, TripReplacement.Format(authority, id, Guid.NewGuid(), marker));
        Assert.Null(TripReplacement.Format(Guid.Empty, id, lifetime, marker));
        Assert.Null(TripReplacement.Format(authority, id, lifetime, Guid.Empty));
    }

    /// <summary>All edit starts agree on the owned public Trip. No header can extend public detail.</summary>
    [PostgresFact]
    public async Task ReplacementRequiresExactOptInAndOwnedGraph()
    {
        var trip = await SeedAsync();
        await using var db = fixture.CreateContext();
        var gate = new ReadGate(pause: false);
        await using var app = await StartAsync(db, gate);
        using var web = app.GetTestClient();
        using var bearer = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(web, app.Services, trip.UserId);
        bearer.BaseAddress = new("https://wayfarer.test");
        var root = $"/api/trips/{trip.Id}";
        bearer.DefaultRequestHeaders.Add(ReplacementHeader, "1");
        using var unauthorized = await bearer.GetAsync(root + "/planning");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        bearer.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        var detail = await bearer.GetStringAsync(root);
        Assert.DoesNotContain("replacement", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(trip.ReplacementId.ToString(), detail);
        var metadata = root + "/editor/metadata/conditional";
        foreach (string[] values in new string[][] { [], ["1", "1"], ["2"], ["01"], ["1,1"] })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, metadata);
            if (values.Length > 0) request.Headers.TryAddWithoutValidation(ReplacementHeader, values);
            using var response = await web.SendAsync(request);
            response.EnsureSuccessStatusCode();
            Assert.DoesNotContain("replacementBase", await response.Content.ReadAsStringAsync());
        }
        Assert.DoesNotContain(gate.Commands, sql => sql.Contains("trip_metadata_proof_authority"));
        web.DefaultRequestHeaders.Add(ReplacementHeader, "1");
        var authority = (await new TripMetadataReceiptStore(db).AdmissionAsync(default)).Authority;
        var expected = TripReplacement.Format(authority, trip.Id, trip.TripInstanceId, trip.ReplacementId);
        foreach (var (client, path) in new[]
        {
            (web, root + "/editor"), (web, metadata), (web, metadata + "?contract=trip-metadata-receipt-2"),
            (bearer, root + "/conditional/segments/originals"),
            (bearer, root + "/planning?contract=trip-region-place-area-receipt-1"), (bearer, root + "/planning")
        })
        {
            using var read = await client.GetAsync(path);
            Assert.True(read.IsSuccessStatusCode, path + " " + await read.Content.ReadAsStringAsync());
            Assert.True(read.Headers.CacheControl is { Private: true, NoStore: true });
            var body = await read.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(expected, body.GetProperty("replacementBase").GetString());
            Assert.DoesNotContain("replacementId", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(authority.ToString(), body.GetRawText());
        }
        bearer.DefaultRequestHeaders.Add("X-Wayfarer-Photo-Context", "1");
        var photos = await bearer.GetFromJsonAsync<JsonElement>(root + "/planning");
        Assert.Equal(expected, photos.GetProperty("replacementBase").GetString());
        AssertNoWrites(gate);
    }

    /// <summary>Pause after reading the root. A genuine Upsert commits before child and authority reads.</summary>
    [PostgresFact]
    public async Task ReplacementBetweenRootAndChildrenCannotSplitPlanningComparison()
    {
        var trip = await SeedAsync(false);
        await using var writer = fixture.CreateContext();
        // Keep one standalone pin so changing its coordinates needs no route replacement decision.
        await writer.Segments.Where(s => s.TripId == trip.Id).ExecuteDeleteAsync();
        var incoming = await NativeTripGraph.Query(writer).SingleAsync(t => t.Id == trip.Id);
        Place(incoming).Location = new Point(25, 38) { SRID = 4326 };
        var xml = Encoding.UTF8.GetBytes(TripWayfarerKmlExporter.BuildKml(incoming, true));
        var service = new TripImportService(writer, NullLogger<TripImportService>.Instance);
        var review = await service.ReviewNativeAsync(new MemoryStream(xml), trip.UserId);
        var gate = new ReadGate();
        await using var app = await StartAsync(writer, gate);
        using var reader = app.GetTestClient();
        reader.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        reader.DefaultRequestHeaders.Add(ReplacementHeader, "1");
        var path = $"/api/trips/{trip.Id}/planning";
        var pending = reader.GetFromJsonAsync<JsonElement>(path);
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(IsolationLevel.RepeatableRead, gate.Isolation);
            Assert.Equal("on", gate.ReadOnly);
            Assert.Equal("30s", gate.Timeout);
            await service.ImportReviewedNativeAsync(new MemoryStream(xml), trip.UserId, new(review.Token, []));
        }
        finally { gate.Release.TrySetResult(); }
        await using var verify = fixture.CreateContext();
        var saved = await verify.Trips.SingleAsync(t => t.Id == trip.Id);
        Assert.NotEqual(trip.ReplacementId, saved.ReplacementId);
        Assert.Equal(trip.TripInstanceId, saved.TripInstanceId);
        var authority = (await new TripMetadataReceiptStore(verify).AdmissionAsync(default)).Authority;
        void Check(JsonElement body, Trip root, double longitude)
        {
            var pin = body.GetProperty("trip").GetProperty("regions")[0].GetProperty("places")[0];
            Assert.Equal(Place(trip).Id, pin.GetProperty("id").GetGuid());
            Assert.Equal(longitude, pin.GetProperty("location")[0].GetDouble());
            Assert.Equal(TripReplacement.Format(authority, root.Id, root.TripInstanceId, root.ReplacementId),
                body.GetProperty("replacementBase").GetString());
            output.WriteLine($"Trip {root.Id}, Place {Place(trip).Id}, longitude {longitude}, marker {root.ReplacementId}");
        }
        Check(await pending, trip, 23);
        Check(await reader.GetFromJsonAsync<JsonElement>(path), saved, 25);
        AssertNoWrites(gate);
    }
}
