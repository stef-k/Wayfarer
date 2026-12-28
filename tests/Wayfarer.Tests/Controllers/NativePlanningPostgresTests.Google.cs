using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class NativePlanningPostgresTests
{
    /// <summary>Checks safe feedback, an explicit repair and exact portable terms on the actual download.</summary>
    [PostgresFact]
    public async Task GoogleDownloadPreservesTermsThroughAutoImport()
    {
        var owner = await fixture.CreateUserAsync();
        const string title = "Bay\r\n🌊 & Port";
        var trip = TestDataFixtures.CreateTrip(owner.Id, title, isPublic: true);
        fixture.RegisterTrip(trip.Id);
        trip.ContributionPolicy = "CC-BY-4.0";
        var credit = new TripCredit("Pat", "Chart", "Keep terms\rhere", "https://example.test/terms",
            "Notice\nline\r\nend", "Adapted\t🌊", "https://example.test/chart");
        trip.Credits = [credit with { Notices = "private-sentinel\uFFFF" }];
        var pin = TestDataFixtures.CreatePlace(TestDataFixtures.CreateRegion(trip), "Pin", 37, 23);
        pin.Notes = "<p>Chart</p>";
        await using var db = fixture.CreateContext();
        db.Places.Add(pin);
        await db.SaveChangesAsync();
        await using var app = await StartLifecycleImportHostAsync(db);
        using var web = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(web, app.Services, owner.Id);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(web);
        web.DefaultRequestHeaders.Add("X-Test-Peer", "192.0.2.10");
        web.DefaultRequestHeaders.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
        var route = $"/Trip/ExportGoogleMyMapsKml/{trip.Id}";
        using var refused = await web.GetAsync(route);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("text/html", refused.Content.Headers.ContentType?.MediaType);
        Assert.Null(refused.Content.Headers.ContentDisposition);
        Assert.True(refused.Headers.CacheControl is { Private: true, NoStore: true });
        var message = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Contains("Credit 1", message);
        Assert.Contains("Notices", message);
        Assert.Contains("Sources & credits", message);
        Assert.DoesNotContain("private-sentinel", message);
        using var viewer = app.GetTestClient();
        viewer.DefaultRequestHeaders.AcceptLanguage.ParseAdd("el-GR");
        using var publicReply = await viewer.GetAsync(route);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, publicReply.StatusCode);
        Assert.Contains("Επικοινωνήστε", WebUtility.HtmlDecode(await publicReply.Content.ReadAsStringAsync()));
        var source = db.Trips.AsNoTracking().Where(t => t.Id == trip.Id);
        Assert.Equal(trip.Credits, (await source.SingleAsync()).Credits);
        trip.Credits = [credit];
        await db.SaveChangesAsync();
        using var download = await web.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/vnd.google-earth.kml+xml", download.Content.Headers.ContentType?.MediaType);
        var name = download.Content.Headers.ContentDisposition?.FileNameStar;
        Assert.NotNull(name);
        Assert.EndsWith("-Google.kml", name);
        Assert.DoesNotContain('\r', name);
        Assert.DoesNotContain('\n', name);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        await CheckGoogleImport(web, trip, credit, bytes);
        var original = await source.SingleAsync();
        Assert.Equal(title, original.Name);
        Assert.Equal(credit, Assert.Single(original.Credits));
        Assert.True(original.IsPublic);
        Assert.Equal(trip.ContributionPolicy, original.ContributionPolicy);
    }

    /// <summary>Only the original bytes may create a private copy. Altering readable terms leaves just the receipt.</summary>
    private async Task CheckGoogleImport(HttpClient web, Trip trip, TripCredit credit, byte[] bytes)
    {
        XNamespace k = "http://www.opengis.net/kml/2.2";
        var document = XDocument.Load(new MemoryStream(bytes)).Descendants(k + "Document").Single();
        Assert.Equal(trip.Name, document.Element(k + "name")?.Value);
        var typed = TripCreditCodec.ReadAttribution(document.Descendants(k + "value").First().Value);
        Assert.Equal(trip.Name, typed.SourceTitle);
        Assert.Equal(credit, Assert.Single(typed.Credits));
        Assert.Equal(TripCreditCodec.Readable(typed), document.Element(k + "description")?.Value);
        Assert.Contains(document.DescendantNodes().OfType<XCData>(), data => data.Value == "<p>Chart</p>");
        await using var fresh = fixture.CreateContext();
        var trips = fresh.Trips.AsNoTracking().Where(t => t.UserId == trip.UserId);
        using var applied = await AutoImport(web, trip.UserId, bytes);
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        var result = (await applied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
        var id = result.GetProperty("tripId").GetGuid();
        fixture.RegisterTrip(id);
        var copy = await trips.SingleAsync(t => t.Id != trip.Id);
        Assert.Equal(id, copy.Id);
        Assert.False(copy.IsPublic);
        Assert.Null(copy.ContributionPolicy);
        Assert.Equal(new[] { credit, new TripCredit("", trip.Name, "CC-BY-4.0") }, copy.Credits);
        var xml = Encoding.UTF8.GetString(bytes);
        var changed = xml.Replace(" · Keep terms", " · Waive terms");
        Assert.NotEqual(xml, changed);
        using var rejected = await AutoImport(web, trip.UserId, Encoding.UTF8.GetBytes(changed));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var receipt = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_kml", receipt.GetProperty("code").GetString());
        Assert.Equal("terminalUnapplied", receipt.GetProperty("state").GetString());
        Assert.Equal(2, await trips.CountAsync());
        Assert.Equal(2, await fresh.Places.CountAsync(p => p.UserId == trip.UserId));
    }

    /// <summary>Issue and redeem a fresh Web operation with the same explicit Auto frame as the file selector.</summary>
    private static async Task<HttpResponseMessage> AutoImport(HttpClient web, string owner, byte[] bytes)
    {
        const string path = "/api/trip-lifecycle/web/kml-import";
        MultipartFormDataContent Input()
        {
            var form = Multipart(bytes, null, null, protectedInput: true);
            form.Add(new StringContent("Auto"), "mode");
            return form;
        }
        using var sample = Input();
        var permit = await IssueCreateImportAsync(web, path, sample, "web", owner);
        return await SendImportAsync(web, permit, Input(), path);
    }
}
