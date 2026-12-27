using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wayfarer.Areas.Api.Controllers;
using Wayfarer.Models.LocationProviders;
using Wayfarer.Parsers;
using Wayfarer.Services.LocationProviders;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

public sealed partial class PlaceConditionalPostgresTests
{
    /// <summary>Queue two real connections in both orders, replacing the physical Place with identical scalars.</summary>
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementWait_RecoversExactHistoricalOutcome(bool saveFirst)
    {
        var place = await SeedAsync();
        var trip = place.Region.TripId;
        await using var db = fixture.CreateContext();
        var probe = new PlaceProbe();
        await using var app = await StartAsync(db, [probe]);
        using var web = await WebAsync(app, place.UserId);
        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(web, trip, true);
        var route = $"/api/trips/{trip}/editor/places/{place.Id}/conditional/receipt";
        var identity = PlaceFieldsIdentity(place);
        var body = JsonSerializer.Serialize(new { receiptContract = identity.Contract, replacementBase,
            expected = new { regionId = place.RegionId, notesHtml = place.Notes }, changes = new { notesHtml = "Pending" } });
        var digest = identity.StructureDigest(Encoding.UTF8.GetBytes(body), null);
        var issue = JsonSerializer.Serialize(new { contract = identity.Contract, requestDigest = digest, replacementCheck = 1 });
        using var malformed = await web.PostAsync(route + "/operations",
            new StringContent(issue[..^2] + "1.0}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        using var response = await web.PostAsync(route + "/operations", new StringContent(issue, Encoding.UTF8, "application/json"));
        var permit = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1", permit.GetProperty("replacementCheck").GetRawText());

        await using var block = fixture.CreateContext();
        await using var held = await block.Database.BeginTransactionAsync();
        await block.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "Places" WHERE "Id" = {place.Id} FOR UPDATE""");
        await using var replacement = fixture.CreateContext();
        await using var tx = await replacement.Database.BeginTransactionAsync();
        var waiter = new PlaceProbe();
        waiter.LockProcesses.Enqueue(((NpgsqlConnection)replacement.Database.GetDbConnection()).ProcessID);
        Task<HttpResponseMessage> Save() => TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Patch, route, permit, body);
        Task<int> Delete() => replacement.Places.Where(p => p.Id == place.Id).ExecuteDeleteAsync();
        var pending = saveFirst ? Save() : null;
        var deleted = saveFirst ? null : Delete();
        await WaitForLockAsync(saveFirst ? probe : waiter, 0);
        pending ??= Save();
        deleted ??= Delete();
        await WaitForLockAsync(saveFirst ? waiter : probe, 0);
        await held.CommitAsync();
        Assert.Equal(1, await deleted.WaitAsync(TimeSpan.FromSeconds(10)));
        replacement.Entry(place).State = EntityState.Added;
        await replacement.SaveChangesAsync();
        await replacement.Trips.Where(t => t.Id == trip).ExecuteUpdateAsync(set => set.SetProperty(t => t.ReplacementId, Guid.NewGuid()));
        await tx.CommitAsync();

        using var reply = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        var state = saveFirst ? "applied" : "terminalUnapplied";
        var status = saveFirst ? HttpStatusCode.OK : HttpStatusCode.Conflict;
        var result = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(reply, status, state);
        if (!saveFirst) Assert.Equal("mutation-base-stale", result.GetProperty("code").GetString());
        using var lookup = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Get,
            route + "/operations/" + permit.GetProperty("operationId").GetString(), permit, null);
        var historical = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(lookup, HttpStatusCode.OK, state);
        Assert.True(JsonElement.DeepEquals(result, historical));
        using var changed = await TripMetadataReceiptHttp.SendAsync(web, HttpMethod.Patch, route, permit, body + " ");
        Assert.False(changed.IsSuccessStatusCode);
        await using var verify = fixture.CreateContext();
        Assert.Equal(place.Notes, (await verify.Places.SingleAsync(p => p.Id == place.Id)).Notes);
        Assert.Equal(saveFirst, probe.Updates.Any(sql => sql.Contains("Places")));
        output.WriteLine($"Both waiters verified through pg_blocking_pids, save first {saveFirst}, recovered {state}.");
    }

    /// <summary>Old conditional writers need an upgrade even for equal intent. A malformed base is a transport error.</summary>
    [PostgresFact]
    public async Task UnprovedNotes_RequiresSupportBeforeNoOp()
    {
        var place = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db);
        using var bearer = Bearer(app, place.UserId);
        var route = $"/api/trips/{place.Region.TripId}/conditional/places/{place.Id}";
        var expected = new { regionId = place.RegionId, notes = place.Notes };
        var changes = new { notes = place.Notes };
        using var missing = await bearer.PatchAsJsonAsync(route, new { expected, changes });
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Contains("trip-write-upgrade-required", await missing.Content.ReadAsStringAsync());
        using var invalid = await bearer.PatchAsJsonAsync(route, new { replacementBase = "r1.invalid", expected, changes });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var original = await TripMetadataReceiptHttp.ComparisonAsync(bearer, place.Region.TripId, false);
        var stale = original[..68] + Guid.NewGuid().ToString("D");
        using var rejected = await bearer.PatchAsJsonAsync(route, new { replacementBase = stale, expected, changes });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Contains("mutation-base-stale", await rejected.Content.ReadAsStringAsync());
    }

    /// <summary>A real provider claim releases its locks before local synthetic HTTP. A replacement then wins.</summary>
    [PostgresFact]
    public async Task ReplacementDuringProvider_RefusesWholePlaceAndRetainsMetering()
    {
        var place = await SeedAsync();
        var trip = place.Region.TripId;
        await using var db = fixture.CreateContext();
        var credentials = CredentialTestFactory.Create(new EphemeralDataProtectionProvider());
        var profile = PersonalLocationProviderProfile.Create(place.UserId, PersonalLocationProvider.Geoapify);
        credentials.Replace(profile, "synthetic");
        profile.SetAuthorization(PersonalProviderCapability.Geocoding, true);
        credentials.RecordVerification(profile, PersonalProviderCapability.Geocoding, PersonalProviderVerification.Verified);
        db.Add(profile);
        db.Add(new PersonalLocationProviderSelection { UserId = place.UserId, GeocodingProviderKey = "geoapify" });
        db.Add(new GeoapifyUsageGuard { UserId = place.UserId });
        await db.SaveChangesAsync();

        using var paused = new PausedProvider();
        using var transport = new HttpClient(paused);
        await using var app = await StartAsync(db, reverse: context =>
            new ReverseGeocodingService(transport, NullLogger<BaseApiController>.Instance,
                new PersonalProviderContactGate(context, credentials, new LegacyMapboxMigrationService(context, credentials),
                    new ConfigurationBuilder().Build()), context));
        using var web = await WebAsync(app, place.UserId);
        var original = await TripMetadataReceiptHttp.ComparisonAsync(web, trip, true);
        var request = new Dictionary<string, object?>
        {
            ["expected"] = new { regionId = place.RegionId, location = Coordinate(place), address = place.Address, notesHtml = place.Notes },
            ["changes"] = new { notesHtml = "Pending", location = new { latitude = 19, longitude = 26 }, reverseGeocode = true }
        };
        await PrepareStructureAsync(web, place, true, "coordinates", request);
        request["replacementBase"] = original;
        var dispatch = await PreparePlaceStructureDispatchAsync(web, place, "coordinates", request);
        var pending = dispatch();
        try
        {
            await Task.WhenAny(paused.Started.Task, pending).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(paused.Started.Task.IsCompleted, pending.IsCompleted ? await (await pending).Content.ReadAsStringAsync() : "No contact");
            await using var other = fixture.CreateContext();
            Assert.Equal(1, await other.Trips.Where(t => t.Id == trip)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.ReplacementId, Guid.NewGuid())));
        }
        finally { paused.Release.TrySetResult(); }
        using var refused = await pending;
        var result = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(refused, HttpStatusCode.Conflict, "terminalUnapplied");
        Assert.Equal("mutation-base-stale", result.GetProperty("code").GetString());
        using var replay = await dispatch();
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        await using var verify = fixture.CreateContext();
        var stored = await verify.Places.SingleAsync(p => p.Id == place.Id);
        Assert.Equal(place.Address, stored.Address);
        Assert.Equal(place.Notes, stored.Notes);
        Assert.Equal(place.Location, stored.Location);
        Assert.Equal(1, paused.Calls);
        Assert.Equal(1, await verify.GeoapifyUsageAdmissions.CountAsync(a => a.UserId == place.UserId));
    }

    /// <summary>Pauses precisely after the committed admission. No real external contact is made.</summary>
    private sealed class PausedProvider : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }

        /// <summary>Return a valid synthetic provider result only after the replacement commits.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"type":"FeatureCollection","features":[{"properties":{"formatted":"Changed","name":"New feature","result_type":"amenity"}}]}""") };
        }
    }
}
