using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NetTopologySuite.Geometries;
using Npgsql;
using Wayfarer.Middleware;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

/// <summary>Routed PostgreSQL witnesses for coherent full Trip reads and their bearer authority.</summary>
[Collection(PostgresImportTestCollection.Name)]
public sealed partial class ApiTripSnapshotPostgresTests(PostgresImportTestFixture fixture, Xunit.Abstractions.ITestOutputHelper output) : TestBase
{
    /// <summary>A committed Web move cannot mix old root metadata with new membership, position or route.</summary>
    [PostgresFact]
    public async Task WebMoveBetweenRootAndChildren_ReturnsCompleteOldThenNewSnapshot()
    {
        var trip = await SeedAsync();
        var gate = new ReadGate();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var reader = app.GetTestClient();
        using var writer = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(writer, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(writer);
        var pending = reader.GetAsync($"/api/trips/{trip.Id}");
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var moved = await WriteCheckedPlaceAsync(writer, trip, "After", true);
            var receipt = await TripMetadataReceiptHttp.StructureResultAsync(moved);
            Assert.Equal(trip.Regions.OrderBy(region => region.DisplayOrder).Last().Id, receipt.GetProperty("regionId").GetGuid());
            gate.Release.TrySetResult();
            using var before = await pending.WaitAsync(TimeSpan.FromSeconds(15));
            using var oldJson = await ReadJsonAsync(before);
            Assert.Equal(trip.UpdatedAt, oldJson.RootElement.GetProperty("updatedAt").GetDateTime());
            Assert.Equal(Place(trip).Id, oldJson.RootElement.GetProperty("regions")[0].GetProperty("places")[0].GetProperty("id").GetGuid());
            Assert.Equal(23d, oldJson.RootElement.GetProperty("regions")[0].GetProperty("places")[0].GetProperty("location")[0].GetDouble());
            Assert.True(oldJson.RootElement.GetProperty("segments")[0].GetProperty("hasCustomRoute").GetBoolean());
            using var oldRoute = JsonDocument.Parse(oldJson.RootElement.GetProperty("segments")[0].GetProperty("routeJson").GetString()!);
            Assert.Equal(23d, oldRoute.RootElement.GetProperty("coordinates")[0][0].GetDouble());
            using var after = await reader.GetAsync($"/api/trips/{trip.Id}");
            using var newJson = await ReadJsonAsync(after);
            Assert.NotEqual(trip.UpdatedAt, newJson.RootElement.GetProperty("updatedAt").GetDateTime());
            Assert.Empty(newJson.RootElement.GetProperty("regions")[0].GetProperty("places").EnumerateArray());
            var changed = newJson.RootElement.GetProperty("regions")[1].GetProperty("places")[0];
            Assert.Equal(Place(trip).Id, changed.GetProperty("id").GetGuid());
            Assert.Equal(25d, changed.GetProperty("location")[0].GetDouble());
            Assert.Equal(trip.ReplacementId, (await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id)).ReplacementId);
            Assert.True(newJson.RootElement.GetProperty("segments")[0].GetProperty("hasCustomRoute").GetBoolean());
            using var newRoute = JsonDocument.Parse(newJson.RootElement.GetProperty("segments")[0].GetProperty("routeJson").GetString()!);
            Assert.Equal(25d, newRoute.RootElement.GetProperty("coordinates")[0][0].GetDouble());
            AssertNoWrites(gate);
        }
        finally
        {
            gate.Release.TrySetResult();
            using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    /// <summary>Old public authority can reveal only old public content, including for a wrong-owner bearer.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicToPrivateBetweenQueries_NeverDisclosesNewPrivateContent(bool wrongOwner)
    {
        var trip = await SeedAsync();
        var other = await fixture.CreateUserAsync();
        await TokenAsync(other.Id);
        var gate = new ReadGate();
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var reader = app.GetTestClient();
        if (wrongOwner) reader.DefaultRequestHeaders.Authorization = new("Bearer", other.Id);
        using var writer = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(writer, app.Services, trip.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(writer);
        var pending = reader.GetAsync($"/api/trips/{trip.Id}");
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var privacy = TripControlWrite.Create(trip.Id, "editor/metadata/conditional", HttpMethod.Patch, "metadata", true, new
            {
                expected = new { isPublic = trip.IsPublic }, changes = new { isPublic = false }
            });
            using var hidden = await privacy.DispatchAsync(writer, await privacy.PermitAsync(writer, trip));
            Assert.True(hidden.StatusCode == HttpStatusCode.OK, gate.Failure?.ToString() ?? await hidden.Content.ReadAsStringAsync());
            using var edited = await WriteCheckedPlaceAsync(writer, trip, "PRIVATE-SENTINEL-852", false);
            Assert.Equal(Place(trip).Id, (await TripMetadataReceiptHttp.StructureResultAsync(edited)).GetProperty("id").GetGuid());
            gate.Release.TrySetResult();
            using var before = await pending.WaitAsync(TimeSpan.FromSeconds(15));
            using var json = await ReadJsonAsync(before);
            Assert.True(json.RootElement.GetProperty("isPublic").GetBoolean());
            Assert.DoesNotContain("PRIVATE-SENTINEL-852", json.RootElement.GetRawText());
            using var fresh = await reader.GetAsync($"/api/trips/{trip.Id}");
            Assert.Equal(HttpStatusCode.Unauthorized, fresh.StatusCode);
            Assert.DoesNotContain("PRIVATE-SENTINEL-852", await fresh.Content.ReadAsStringAsync());
            AssertNoWrites(gate);
        }
        finally
        {
            gate.Release.TrySetResult();
            using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    /// <summary>The token row and active-account lookup share the earlier private-owner snapshot.</summary>
    [PostgresFact]
    public async Task UserDeactivationBetweenTokenAndUser_IsVisibleOnlyOnNextRead()
    {
        var trip = await SeedAsync(false);
        var gate = new ReadGate(identity: true);
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
        var pending = client.GetAsync($"/api/trips/{trip.Id}");
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using (var writer = fixture.CreateContext())
                await writer.Users.Where(user => user.Id == trip.UserId).ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false));
            gate.Release.TrySetResult();
            using var before = await pending.WaitAsync(TimeSpan.FromSeconds(15));
            using var json = await ReadJsonAsync(before);
            Assert.Equal(trip.Id, json.RootElement.GetProperty("id").GetGuid());
            using var fresh = await client.GetAsync($"/api/trips/{trip.Id}");
            Assert.Equal(HttpStatusCode.Unauthorized, fresh.StatusCode);
            AssertNoWrites(gate);
        }
        finally
        {
            gate.Release.TrySetResult();
            using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    /// <summary>Caller cancellation and a terminated read backend both end the snapshot and permit a clean next read.</summary>
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task InterruptedRead_CleansTransactionAndContextWithoutWrites(bool databaseFailure, bool offline = false,
        bool comparison = false)
    {
        var trip = await SeedAsync();
        var gate = new ReadGate(before: comparison ? "trip_metadata_proof_authority" : null) { TripId = trip.Id };
        await using var db = fixture.CreateContext();
        await using var app = await StartAsync(db, gate);
        using var client = app.GetTestClient();
        using var cancellation = new CancellationTokenSource();
        var path = $"/api/trips/{trip.Id}";
        if (offline)
        {
            await SelectOfflineAsync(client, db, trip);
            path += "/offline";
        }
        if (comparison)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", trip.UserId);
            client.DefaultRequestHeaders.Add(ReplacementHeader, "1");
            path += "/planning";
        }
        var pending = client.GetAsync(path, cancellation.Token);
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(System.Data.IsolationLevel.RepeatableRead, gate.Isolation);
            Assert.Equal(offline ? "off" : "on", gate.ReadOnly);
            Assert.Equal("30s", gate.Timeout);
            if (databaseFailure)
            {
                await using var connection = fixture.CreateConnection();
                await connection.OpenAsync();
                await using var terminate = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", connection);
                terminate.Parameters.AddWithValue("pid", gate.BackendPid);
                Assert.Equal(true, await terminate.ExecuteScalarAsync());
                gate.Release.TrySetResult();
                using var result = await pending.WaitAsync(TimeSpan.FromSeconds(15));
                if (comparison)
                {
                    // Only the optional query failed. All authorized graph material was already read.
                    using var ordinary = await ReadJsonAsync(result);
                    Assert.Equal(trip.Id, ordinary.RootElement.GetProperty("trip").GetProperty("id").GetGuid());
                    Assert.False(ordinary.RootElement.TryGetProperty("replacementBase", out _));
                }
                else
                {
                    if (offline) await AssertErrorAsync(result, 503, "unavailable");
                    else Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
                    Assert.DoesNotContain(Place(trip).Id.ToString(), await result.Content.ReadAsStringAsync());
                }
            }
            else
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    using var response = await pending.WaitAsync(TimeSpan.FromSeconds(15));
                });
            }
            await gate.Completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await AssertNoTransactionAsync(gate.BackendPid);
            Assert.All(gate.Contexts, context => Assert.Throws<ObjectDisposedException>(() => context.Model));
            using var fresh = await client.GetAsync(path);
            using var json = await ReadJsonAsync(fresh);
            var graph = offline || comparison ? json.RootElement.GetProperty("trip") : json.RootElement;
            Assert.Equal(trip.UpdatedAt, graph.GetProperty("updatedAt").GetDateTime());
            AssertNoWrites(gate);
            await using var clean = fixture.CreateConnection();
            await clean.OpenAsync();
            await using var settings = new NpgsqlCommand("SELECT current_setting('transaction_read_only'), current_setting('transaction_timeout')", clean);
            await using var values = await settings.ExecuteReaderAsync();
            Assert.True(await values.ReadAsync());
            Assert.Equal("off", values.GetString(0));
            Assert.Equal("0", values.GetString(1));
        }
        finally
        {
            gate.Release.TrySetResult();
            try { using var drained = await pending.WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
    }

    /// <summary>Observes only the recorded fixture-owned backend, accepting a closed broken session.</summary>
    private async Task AssertNoTransactionAsync(int pid)
    {
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE pid = @pid AND xact_start IS NOT NULL", connection);
        command.Parameters.AddWithValue("pid", pid);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    /// <summary>Uses production registrations, independent contexts and the actual API error middleware.</summary>
    private Task<WebApplication> StartAsync(ApplicationDbContext db, ReadGate gate,
        Action<IServiceCollection>? configure = null)
    {
        var root = CreateTestDirectory();
        var markers = Path.Combine(root, "icons", "wayfarer-map-icons", "dist", "marker");
        Directory.CreateDirectory(markers);
        File.WriteAllText(Path.Combine(markers, "marker.svg"), "<svg/>");
        return IdentityRouteHost.StartAsync(db, root, services =>
        {
            services.AddHttpContextAccessor();
            services.AddScoped(provider => fixture.CreateContext(
                provider.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request.Method == "GET" ? [gate] : []));
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new ReadFactory(fixture, gate));
            services.AddSingleton(Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ITripEditorGeocodeSearchService>());
            var icons = new Mock<IIconColorProvider>();
            icons.Setup(item => item.GetAvailableColors()).Returns(new IconColorClasses(["bg-blue"], []));
            services.AddSingleton(icons.Object);
            configure?.Invoke(services);
        }, app =>
        {
            app.Environment.WebRootPath = root;
            app.UseMiddleware<ApiErrorResponseMiddleware>();
            app.Use(async (context, next) =>
            {
                try { await next(context); }
                catch (Exception exception) { gate.Failure = exception; throw; }
                finally
                {
                    if (context.Request.Path.StartsWithSegments($"/api/trips/{gate.TripId}")) gate.Completed.TrySetResult();
                }
            });
        });
    }

    /// <summary>Seeds a small route whose Web coordinate move invalidates custom geometry atomically.</summary>
    private async Task<Trip> SeedAsync(bool isPublic = true)
    {
        var user = await fixture.CreateUserAsync();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Snapshot", IsPublic = isPublic };
        fixture.RegisterTrip(trip.Id);
        var from = new Region { Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, Name = "From", DisplayOrder = 1 };
        var to = new Region { Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, Name = "To", DisplayOrder = 9 };
        var place = new Place
        {
            Id = Guid.NewGuid(), Region = from, UserId = user.Id, Name = "Before", DisplayOrder = 7,
            Location = new Point(23, 37) { SRID = 4326 }, IconName = "marker", MarkerColor = "bg-blue"
        };
        var segment = new Segment
        {
            Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, FromPlace = place, ToPlace = place,
            Mode = "walk", DisplayOrder = 3,
            RouteGeometry = new LineString([new(23, 37), new(24, 38), new(23, 37)]) { SRID = 4326 }
        };
        await using var db = fixture.CreateContext();
        db.Regions.AddRange(from, to);
        db.Places.Add(place);
        db.Segments.Add(segment);
        await db.SaveChangesAsync();
        await db.Entry(trip).ReloadAsync();
        await TokenAsync(user.Id);
        return trip;
    }

    /// <summary>Creates genuine fixture-owned hashed incoming bearer authority.</summary>
    private async Task TokenAsync(string userId)
    {
        await using var db = fixture.CreateContext();
        db.ApiTokens.Add(new ApiToken { UserId = userId, User = null!, Name = "852 fixture", TokenHash = ApiTokenService.HashToken(userId) });
        await db.SaveChangesAsync();
    }

    /// <summary>Returns the seeded mutable anchor.</summary>
    private static Place Place(Trip trip) => trip.Regions.OrderBy(region => region.DisplayOrder).First().Places.Single();

    /// <summary>Uses the prepared Place Save receipt so the concurrent snapshot crosses a real membership and route transaction.</summary>
    private async Task<HttpResponseMessage> WriteCheckedPlaceAsync(HttpClient writer, Trip trip, string name, bool move)
    {
        var place = Place(trip);
        var destination = trip.Regions.OrderBy(r => r.DisplayOrder).ElementAt(move ? 1 : 0).Id;
        var location = new { latitude = place.Location!.Y, longitude = place.Location.X };
        Dictionary<string, object?> request = new();
        if (move)
        {
            await using var db = fixture.CreateContext();
            var places = await db.Places.AsNoTracking().Where(p => p.RegionId == place.RegionId || p.RegionId == destination).ToArrayAsync();
            request["expected"] = new { place = new { id = place.Id, regionId = place.RegionId, name = place.Name,
                notes = Wayfarer.Util.RichNotes.Normalize(place.Notes), address = place.Address, location, iconName = place.IconName,
                markerColor = place.MarkerColor, displayOrder = place.DisplayOrder, resolvedFeatureName = place.ResolvedFeatureName,
                resolvedFeatureType = place.ResolvedFeatureType, planning = place.Planning },
                placesByRegion = new[] { place.RegionId, destination }.ToDictionary(id => id, id => places.Where(p => p.RegionId == id).OrderBy(p => p.Id).Select(p => new { id = p.Id, displayOrder = p.DisplayOrder }).ToArray()) };
            request["placeIdsByRegion"] = new Dictionary<Guid, Guid[]> { [place.RegionId] = [], [destination] = [place.Id] };
            request["changes"] = new { regionId = destination, name, location = new { latitude = 39d, longitude = 25d } };
        }
        else { request["expected"] = new { regionId = place.RegionId, name = place.Name }; request["changes"] = new { name }; }
        var path = $"/api/trips/{trip.Id}/editor/places/{place.Id}";
        using var prepare = await writer.PostAsJsonAsync(path + "/prepare", request);
        Assert.True(prepare.IsSuccessStatusCode, await prepare.Content.ReadAsStringAsync());
        request["conditionToken"] = (await prepare.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conditionToken").GetString();
        request["reviewed"] = true;
        return await TripMetadataReceiptHttp.DispatchWebStructureAsync(writer, trip.UserId, trip.Id,
            new("place", place.Id), "place-save", HttpMethod.Put, path + "/receipt", request);
    }

    /// <summary>Parses actual HTTP wire JSON only after checking the successful response.</summary>
    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Asserts read contexts never saved changes or issued domain DML.</summary>
    private static void AssertNoWrites(ReadGate gate)
    {
        Assert.NotEmpty(gate.Contexts);
        Assert.Equal(0, gate.Saves);
        Assert.DoesNotContain(gate.Commands, sql => sql.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
            || sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) || sql.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Uses the existing factory seam to give each read a fresh instrumented PostgreSQL context.</summary>
    private sealed class ReadFactory(PostgresImportTestFixture fixture, ReadGate gate) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext()
        {
            var db = fixture.CreateContext(gate);
            db.SavingChanges += (_, _) => gate.Saves++;
            gate.Contexts.Add(db);
            return db;
        }
    }

    /// <summary>Schedules real SQL without altering commands or results; both paths support the red-first action.</summary>
    private sealed class ReadGate(bool identity = false, bool pause = true, string? before = null) : DbCommandInterceptor
    {
        internal int Saves;
        internal Guid TripId;
        internal Exception? Failure;
        internal System.Data.IsolationLevel? Isolation;
        internal string? ReadOnly;
        internal string? Timeout;
        internal List<ApplicationDbContext> Contexts { get; } = [];
        internal int BackendPid { get; private set; }
        internal List<string> Commands { get; } = [];
        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData data,
            InterceptionResult<DbDataReader> result)
        {
            PauseAsync(command, CancellationToken.None).GetAwaiter().GetResult();
            return result;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await PauseAsync(command, cancellationToken);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        /// <summary>Blocks once before the first child or user query, after its preceding result is consumed.</summary>
        private async Task PauseAsync(DbCommand command, CancellationToken cancellationToken)
        {
            Commands.Add(command.CommandText);
            var boundary = before ?? (identity ? "FROM \"AspNetUsers\"" : "JOIN \"Regions\"");
            if (!pause || Reached.Task.IsCompleted || !command.CommandText.Contains(boundary)) return;
            BackendPid = ((NpgsqlConnection)command.Connection!).ProcessID;
            Isolation = command.Transaction?.IsolationLevel;
            await using var settings = new NpgsqlCommand(
                "SELECT current_setting('transaction_read_only'), current_setting('transaction_timeout')",
                (NpgsqlConnection)command.Connection, (NpgsqlTransaction?)command.Transaction);
            await using (var values = await settings.ExecuteReaderAsync(cancellationToken))
            {
                await values.ReadAsync(cancellationToken);
                ReadOnly = values.GetString(0);
                Timeout = values.GetString(1);
            }
            Reached.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
        }
    }
}
