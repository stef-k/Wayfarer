using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Location = Wayfarer.Models.Location;
using Wayfarer.Services;
using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class TripPhotoPostgresTests
{
    private const string TimelineOwner = "/timeline-photos/owner";
    private const string TimelineVisitor = "/timeline-photos/visitor";
    private static readonly DateTimeOffset PhotoTime = new(2026, 10, 29, 10, 9, 0, TimeSpan.Zero);

    /// <summary>Listing and exact conditional delivery use both independent clocks and both polygon checks.</summary>
    [PostgresFact]
    public async Task TimelinePhotoProjectionRechecksPointDelayPreviewAndSavedCorrections()
    {
        var clock = new TimelineFixtureClock(PhotoTime.AddMinutes(56));
        await using var scenario = await StartAsync(clock);
        await using var db = fixture.CreateContext();
        var owner = scenario.Trip.UserId;
        await SetTimelineAsync(db, owner);
        var stop = await StopAsync(db, owner, PhotoTime.AddMinutes(-4));
        var photo = AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var selection = await ManualSelectionAsync(scenario.OwnerClient);
        Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "choose", selection)).State);
        var before = await ReviewAttachedAsync(scenario, stop.Id, "share");
        Assert.Equal("UTC+0", before.GetProperty("facts").GetProperty("zone").GetString());
        using (var missingConsent = await scenario.OwnerClient.PostAsJsonAsync(TimelineOwner + "/prepare",
            new TimelinePhotoEdit(Guid.NewGuid(), before.GetProperty("review").GetString()!, true, false)))
            Assert.Equal(HttpStatusCode.BadRequest, missingConsent.StatusCode);
        Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "share")).State);
        var warm = await CurrentPhotoUrlAsync(db, owner, stop.Id);
        var user = await db.Users.AsNoTracking().SingleAsync(row => row.Id == owner);
        Assert.True(await new PublicTimelineLocationProjection(user, clock.GetUtcNow().UtcDateTime)
            .Query(db).AnyAsync(row => row.Id == stop.Id));
        Assert.Empty(await VisitorPhotosAsync(scenario, stop.Id));
        await scenario.AssertImageAsync(warm, HttpStatusCode.NotFound);

        clock.Now = PhotoTime.AddHours(1);
        Assert.Equal(warm, Assert.Single(await VisitorPhotosAsync(scenario, stop.Id)));
        await scenario.AssertImageAsync(warm, HttpStatusCode.OK);
        var hidden = new HiddenArea { UserId = owner, Name = "Photo only", Area = HidePhotoPoint() };
        db.Add(hidden);
        await db.SaveChangesAsync();
        Assert.True(await new PublicTimelineLocationProjection(user, clock.GetUtcNow().UtcDateTime)
            .Query(db).AnyAsync(row => row.Id == stop.Id));
        Assert.Empty(await VisitorPhotosAsync(scenario, stop.Id));
        await scenario.AssertImageAsync(warm, HttpStatusCode.NotFound);
        db.Remove(hidden);
        await db.SaveChangesAsync();

        stop.Notes = "Timeline notes survive";
        await db.SaveChangesAsync();
        Assert.Equal(warm, Assert.Single(await VisitorPhotosAsync(scenario, stop.Id)));
        scenario.Provider.Outage = true;
        Assert.Empty(await VisitorPhotosAsync(scenario, stop.Id));
        Assert.Equal("Timeline notes survive", (await new PublicTimelineLocationProjection(user, clock.GetUtcNow().UtcDateTime)
            .Query(db).AsNoTracking().SingleAsync(row => row.Id == stop.Id)).Notes);
        await scenario.AssertImageAsync(warm, HttpStatusCode.NotFound);
        scenario.Provider.Outage = false;

        // A correction during the provider wait cannot deliver a previously warmed representation.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.PausePreview = async () => { entered.TrySetResult(); await release.Task; };
        var image = scenario.AssertImageAsync(warm, HttpStatusCode.NotFound);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Coordinates = new Point(25.16002, 35.30) { SRID = 4326 };
            await db.SaveChangesAsync();
        }
        finally { release.TrySetResult(); scenario.Provider.PausePreview = null; }
        await image;
        Assert.False((await AddedPhotoAsync(scenario.OwnerClient, stop.Id)).GetProperty("shared").GetBoolean());
        Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "share")).State);
        var second = Assert.Single(await VisitorPhotosAsync(scenario, stop.Id));
        Assert.NotEqual(warm, second);
        await scenario.AssertImageAsync(warm, HttpStatusCode.NotFound);
        await scenario.AssertImageAsync(second, HttpStatusCode.OK);

        scenario.Provider.Assets[photo] = scenario.Provider.Assets[photo] with { IndexedInstant = PhotoTime.AddSeconds(1) };
        await scenario.AssertImageAsync(second, HttpStatusCode.NotFound);
        stop.LocalTimestamp = stop.LocalTimestamp.AddMinutes(-1);
        await db.SaveChangesAsync();
        Assert.False((await AddedPhotoAsync(scenario.OwnerClient, stop.Id)).GetProperty("shared").GetBoolean());
    }

    /// <summary>The public Location listing retains its other approved preview when one source changes.</summary>
    [PostgresFact]
    public async Task TimelineListingKeepsTheUnchangedPreview()
    {
        await using var scenario = await StartAsync(new TimelineFixtureClock(PhotoTime.AddHours(1)));
        await using var db = fixture.CreateContext();
        await SetTimelineAsync(db, scenario.Trip.UserId);
        var stop = await StopAsync(db, scenario.Trip.UserId, PhotoTime.AddMinutes(-4));
        var changed = AddIndexed(scenario.Provider, PhotoTime);
        var unchanged = AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        for (var index = 0; index < 2; index++)
        {
            var selection = await ManualSelectionAsync(scenario.OwnerClient, index);
            Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "choose", selection)).State);
        }
        var saved = (await ReadAsync<JsonElement>(scenario.OwnerClient, $"{TimelineOwner}/stop/{stop.Id}")).GetProperty("added");
        foreach (var use in saved.EnumerateArray())
            Assert.Equal("applied", (await TimelineEditAsync(scenario, stop.Id, "share", use.GetProperty("handle").GetString())).State);
        var warm = await VisitorPhotosAsync(scenario, stop.Id);
        Assert.Equal(2, warm.Length);
        var uses = await new TimelinePhotoStore(db).AtAsync(scenario.Trip.UserId, stop.Id, true, default);
        var survivor = TimelinePhotoVisitor.Url(stop.Id, Assert.IsType<Guid>(uses.Single(use => use.Asset == unchanged).PublicId));

        scenario.Provider.Assets[changed] = scenario.Provider.Assets[changed] with { Changed = true };
        Assert.Equal(survivor, Assert.Single(await VisitorPhotosAsync(scenario, stop.Id)));
        await scenario.AssertImageAsync(warm.Single(url => url != survivor), HttpStatusCode.NotFound);
    }

    /// <summary>One Day scan covers both stops and midnight, then resumes the provider's last successful cursor.</summary>
    [PostgresFact]
    public async Task TimelinePhotoDiscoveryIsDayWideBoundedDeduplicatedAndCancelsWhenTurnedOff()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var midnight = new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero);
        var a = await StopAsync(db, scenario.Trip.UserId, midnight.AddMinutes(-6));
        var b = await StopAsync(db, scenario.Trip.UserId, midnight.AddMinutes(-3), 25.1601);
        var photo = AddIndexed(scenario.Provider, midnight.AddMinutes(9));
        scenario.Provider.TimelinePages = 5;
        await scenario.ConnectAsync("original-key");
        const string day = TimelineOwner + "/day?dateType=day&year=2026&month=10&day=29&timeBasis=viewer&viewerZone=Etc%2FUTC";
        const string noRecords = TimelineOwner + "/day?dateType=day&year=2026&month=10&day=28&timeBasis=viewer&viewerZone=Etc%2FUTC";
        Assert.Equal("off", (await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day)).State);
        await MatchingAsync(scenario.OwnerClient, true);
        Assert.Equal("empty", (await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, noRecords)).State);
        Assert.Empty(scenario.Provider.TimelineSearches);

        var first = await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day);
        Assert.Equal(("partial", 3, 3), (first.State, first.Checked, first.Requests));
        Assert.Equal(new[] { a.Id, b.Id }, Assert.Single(first.Photos).Matches.Select(match => match.Location));
        var query = scenario.Provider.TimelineSearches.First();
        Assert.Equal(midnight.AddMinutes(-21), query.Start);
        Assert.Equal(midnight.AddMinutes(12), query.End);
        Assert.Equal(0, (await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day)).Requests);

        scenario.Provider.TimelineRequest = cursor => Task.FromResult(cursor != "fixture-5");
        var interrupted = await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day, first.NextCursor);
        Assert.Equal(("interrupted", 4, 2), (interrupted.State, interrupted.Checked, interrupted.Requests));
        scenario.Provider.TimelineRequest = null;
        var last = await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day, interrupted.NextCursor);
        Assert.Equal(("exhausted", 5, 1), (last.State, last.Checked, last.Requests));
        Assert.Single(last.Photos);
        Assert.Equal(new string?[] { null, "fixture-2", "fixture-3", "fixture-4", "fixture-5", "fixture-5" },
            scenario.Provider.TimelineSearches.Select(search => search.Cursor));
        Console.WriteLine($"Timeline TLS fixture: 6 search requests, 5 successful rows, 1 unique matching image/2 stops; step ms: {first.ElapsedMs}, {interrupted.ElapsedMs}, {last.ElapsedMs}.");

        var suggestion = Assert.Single(last.Photos);
        using var preview = await ReferenceAsync(scenario.OwnerClient, TimelineOwner + "/preview", suggestion.Handle);
        preview.EnsureSuccessStatusCode();
        var proof = preview.Headers.GetValues("X-Wayfarer-Photo-Selection").Single();
        var reviewed = await ReviewAsync(scenario.OwnerClient, b.Id, "choose", proof);
        var stale = await PrepareTimelineAsync(scenario.OwnerClient, reviewed, false);
        scenario.Provider.Assets[photo] = scenario.Provider.Assets[photo] with { Zone = "Europe/Athens" };
        Assert.Equal("refused", (await SendTimelineAsync(scenario.OwnerClient, stale)).State);

        await MatchingAsync(scenario.OwnerClient, true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Provider.TimelineRequest = async _ => { entered.TrySetResult(); await release.Task; return true; };
        var late = ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("busy", (await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day)).State);
            await MatchingAsync(scenario.OwnerClient, false);
        }
        finally { release.TrySetResult(); }
        Assert.Empty((await late).Photos);
        Assert.Equal("off", (await ReadAsync<TimelinePhotoBatch>(scenario.OwnerClient, day)).State);
    }

    /// <summary>Lost reply evidence stays at A after a move to B, independently of live placement and removal.</summary>
    [PostgresFact]
    public async Task TimelinePhotoRecoveryReadsOriginalReceiptAfterMoveAndRemovalWithoutWrites()
    {
        await using var scenario = await StartAsync();
        await using var db = fixture.CreateContext();
        var owner = scenario.Trip.UserId;
        await SetTimelineAsync(db, owner);
        var a = await StopAsync(db, owner, PhotoTime);
        var b = await StopAsync(db, owner, PhotoTime.AddMinutes(1));
        AddIndexed(scenario.Provider, PhotoTime);
        await scenario.ConnectAsync("original-key");
        await scenario.RulesAsync(true);
        var selection = await ManualSelectionAsync(scenario.OwnerClient);
        var staleReview = await ReviewAsync(scenario.OwnerClient, b.Id, "choose", selection);
        var stale = await PrepareTimelineAsync(scenario.OwnerClient, staleReview, false);
        var initial = await PrepareTimelineAsync(scenario.OwnerClient,
            await ReviewAsync(scenario.OwnerClient, a.Id, "choose", selection), false);
        // Dispatch in the original tab but discard the response body.
        using (var lost = await SendRawTimelineAsync(scenario.OwnerClient, initial)) lost.EnsureSuccessStatusCode();
        Assert.Equal("refused", (await SendTimelineAsync(scenario.OwnerClient, stale)).State);
        Assert.Equal("move", (await TimelineEditAsync(scenario, b.Id, "choose", selection)).Kind);
        var before = await ReceiptCountAsync(db, owner);
        var providerBefore = scenario.Provider.Credentials.Count;
        var receipt = await ReadAsync<TimelinePhotoOutcome>(scenario.OwnerClient, TimelineOwner + "/receipt", initial.Proof);
        Assert.Equal(a.Id, receipt.Location);
        Assert.Equal("applied", receipt.State);
        var now = await ReadAsync<JsonElement>(scenario.OwnerClient, TimelineOwner + "/placement", receipt.Asset);
        Assert.Equal(b.Id, now.GetProperty("location").GetProperty("id").GetInt32());
        Assert.Equal(before, await ReceiptCountAsync(db, owner));
        Assert.Equal(providerBefore, scenario.Provider.Credentials.Count);

        scenario.Provider.Outage = true;
        Assert.Equal("applied", (await TimelineEditAsync(scenario, b.Id, "remove")).State);
        Assert.Equal("not-attached", (await ReadAsync<JsonElement>(scenario.OwnerClient, TimelineOwner + "/placement", receipt.Asset))
            .GetProperty("state").GetString());
        scenario.Provider.Outage = false;
        Assert.Equal("applied", (await TimelineEditAsync(scenario, b.Id, "choose", selection)).State);
        Assert.Equal("applied", (await TimelineEditAsync(scenario, b.Id, "share")).State);
        var warm = await CurrentPhotoUrlAsync(db, owner, b.Id);
        await scenario.AssertImageAsync(warm, HttpStatusCode.OK);
        await db.Locations.Where(row => row.Id == b.Id).ExecuteDeleteAsync();
        await scenario.AssertImageAsync(warm, HttpStatusCode.NotFound);
        Assert.Equal("not-attached", (await ReadAsync<JsonElement>(scenario.OwnerClient, TimelineOwner + "/placement", receipt.Asset))
            .GetProperty("state").GetString());
        await scenario.DisconnectAsync();
        var afterDisconnect = await ReadAsync<JsonElement>(scenario.OwnerClient, TimelineOwner + "/placement", receipt.Asset);
        Assert.Equal("not-attached", afterDisconnect.GetProperty("state").GetString());
    }

    /// <summary>Seeds an ordinary recorded Location, independent of photo metadata.</summary>
    private static async Task<Location> StopAsync(ApplicationDbContext db, string owner, DateTimeOffset instant, double longitude = 25.16)
    {
        var row = new Location { UserId = owner, Coordinates = new Point(longitude, 35.30) { SRID = 4326 },
            Timestamp = instant.UtcDateTime, LocalTimestamp = instant.UtcDateTime, TimeZoneId = "Etc/UTC" };
        db.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private static Task SetTimelineAsync(ApplicationDbContext db, string owner) => db.Users.Where(row => row.Id == owner)
        .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsTimelinePublic, true)
            .SetProperty(row => row.PublicTimelineTimeThreshold, "1h"));

    private static Guid AddIndexed(TripPhotoImmichFixture provider, DateTimeOffset instant)
    {
        var id = provider.Add();
        provider.Assets[id] = provider.Assets[id] with { Latitude = 35.3004, IndexedInstant = instant, Zone = "UTC+0" };
        return id;
    }

    private static Polygon HidePhotoPoint() => new(new LinearRing([
        new(25.159, 35.30025), new(25.161, 35.30025), new(25.161, 35.30055), new(25.159, 35.30055), new(25.159, 35.30025)
    ])) { SRID = 4326 };

    private static Task<string[]> VisitorPhotosAsync(TripPhotoScenario scenario, int location) =>
        ReadAsync<string[]>(scenario.Visitor, $"{TimelineVisitor}/{location}");

    private static async Task<string> CurrentPhotoUrlAsync(ApplicationDbContext db, string owner, int location) =>
        TimelinePhotoVisitor.Url(location, Assert.Single(await new TimelinePhotoStore(db).AtAsync(owner, location, true, default)).PublicId!.Value);

    private static Task<int> ReceiptCountAsync(ApplicationDbContext db, string owner) => db.Database.SqlQuery<int>($"""
        SELECT count(*)::integer AS "Value" FROM public.timeline_photo_receipts WHERE owner = {owner}
        """).SingleAsync();

    private static async Task MatchingAsync(HttpClient client, bool enabled)
    {
        var settings = (await ReadAsync<JsonElement>(client, TimelineOwner + "/settings")).GetProperty("settings");
        using var save = await client.PostAsJsonAsync(TimelineOwner + "/settings",
            new { enabled, revision = settings.GetProperty("revision").GetGuid(), metres = 100, minutes = 15 });
        save.EnsureSuccessStatusCode();
    }

    /// <summary>Obtains a selection from the real manual catalogue and preview routes.</summary>
    private static async Task<string> ManualSelectionAsync(HttpClient client, int index = 0)
    {
        var catalog = await ReadAsync<JsonElement>(client, TimelineOwner + "/catalog?page=1");
        var handle = catalog.GetProperty("items")[index].GetProperty("handle").GetString();
        using var image = await ReferenceAsync(client, TimelineOwner + "/preview", handle);
        image.EnsureSuccessStatusCode();
        return image.Headers.GetValues("X-Wayfarer-Photo-Selection").Single();
    }

    private static async Task<JsonElement> AddedPhotoAsync(HttpClient client, int location) =>
        (await ReadAsync<JsonElement>(client, $"{TimelineOwner}/stop/{location}")).GetProperty("added")[0];

    private static async Task<JsonElement> ReviewAttachedAsync(TripPhotoScenario scenario, int location, string kind) =>
        await ReviewAsync(scenario.OwnerClient, location, kind,
            (await AddedPhotoAsync(scenario.OwnerClient, location)).GetProperty("handle").GetString());

    private static async Task<JsonElement> ReviewAsync(HttpClient client, int location, string kind, string? handle)
    {
        var stop = (await ReadAsync<JsonElement>(client, $"{TimelineOwner}/stop/{location}")).GetProperty("stop");
        using var review = await client.PostAsJsonAsync(TimelineOwner + "/review", new
        {
            location, version = stop.GetProperty("version").GetGuid(), kind, handle
        });
        Assert.True(review.IsSuccessStatusCode, $"{review.StatusCode}: {await review.Content.ReadAsStringAsync()}");
        return await review.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<TimelinePhotoOutcome> TimelineEditAsync(TripPhotoScenario scenario,
        int location, string kind, string? handle = null)
    {
        var owner = scenario.OwnerClient;
        var review = handle == null ? await ReviewAttachedAsync(scenario, location, kind) : await ReviewAsync(owner, location, kind, handle);
        return await SendTimelineAsync(owner, await PrepareTimelineAsync(owner, review, kind == "share"));
    }

    private static async Task<(string Body, string Proof)> PrepareTimelineAsync(HttpClient client, JsonElement review, bool share)
    {
        var raw = JsonSerializer.Serialize(new TimelinePhotoEdit(Guid.NewGuid(), review.GetProperty("review").GetString()!, share, share),
            JsonSerializerOptions.Web);
        using var result = await client.PostAsync(TimelineOwner + "/prepare", new StringContent(raw, Encoding.UTF8, "application/json"));
        result.EnsureSuccessStatusCode();
        return (raw, (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("proof").GetString()!);
    }

    private static Task<HttpResponseMessage> SendRawTimelineAsync(HttpClient client, (string Body, string Proof) attempt) =>
        ReferenceAsync(client, TimelineOwner + "/save", attempt.Proof, attempt.Body);

    private static async Task<TimelinePhotoOutcome> SendTimelineAsync(HttpClient client, (string Body, string Proof) attempt)
    {
        using var response = await SendRawTimelineAsync(client, attempt);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TimelinePhotoOutcome>())!;
    }

    private static async Task<T> ReadAsync<T>(HttpClient client, string path, string? reference = null)
    {
        using var response = await ReferenceAsync(client, path, reference);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<HttpResponseMessage> ReferenceAsync(HttpClient client, string path, string? reference, string? raw = null)
    {
        using var request = new HttpRequestMessage(raw == null ? HttpMethod.Get : HttpMethod.Post, path);
        if (reference != null) request.Headers.Add("X-Wayfarer-Photo-Reference", reference);
        if (raw != null) request.Content = new StringContent(raw, Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private sealed class TimelineFixtureClock(DateTimeOffset now) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
