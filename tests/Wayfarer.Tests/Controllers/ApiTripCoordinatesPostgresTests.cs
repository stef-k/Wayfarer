using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NetTopologySuite.Geometries;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;
using Wayfarer.Tests.Infrastructure;
using Wayfarer.Util;
using Xunit;

namespace Wayfarer.Tests.Controllers;

/// <summary>Qualifies routed coordinate binding, rejection persistence and successful Place projections.</summary>
[Collection(PostgresImportTestCollection.Name)]
public sealed class ApiTripCoordinatesPostgresTests(PostgresImportTestFixture fixture) : TestBase
{
    /// <summary>Supported NaN edits and the retired bearer Region writer leave rows, metadata, membership, orders, routes and timestamps intact.</summary>
    [PostgresTheory]
    [InlineData("create-place")]
    [InlineData("update-place")]
    [InlineData("create-region")]
    [InlineData("update-region")]
    [InlineData("retired-update-region")]
    public async Task NamedNaNRejectsWithoutPersistingAnySuppliedChanges(string action)
    {
        var original = await SeedAsync();
        await using var db = fixture.CreateContext();
        var saves = 0;
        var warmup = new Mock<ICacheWarmupScheduler>();
        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new ManagedImportTestScope.Contexts(fixture));
            services.AddScoped(_ =>
            {
                var context = fixture.CreateContext();
                context.SavingChanges += (_, _) => saves++;
                return context;
            });
            services.AddSingleton(warmup.Object);
            services.AddSingleton(Mock.Of<IWebHostEnvironment>(environment => environment.WebRootPath == Directory.GetCurrentDirectory()));
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ITripEditorGeocodeSearchService>());
        });
        using var client = app.GetTestClient();
        // Web admits combined Place edits and Region centers; bearer Place creation admits a location.
        if (action is "create-region" or "update-region" or "update-place")
        {
            UserConnectionTokenHttpTests.Cookie(client, app.Services, original.Region.UserId);
            await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);
        }
        else client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", original.Region.UserId);
        var regions = await db.Regions.AsNoTracking()
            .Where(item => item.TripId == original.Region.TripId)
            .Select(item => new { id = item.Id, displayOrder = item.DisplayOrder, isCanonical = item.Name == "Unassigned Places" })
            .ToArrayAsync();
        using var response = await SendInvalidCoordinatesAsync(client, original, action, regions);
        switch (action)
        {
            case "retired-update-region":
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("mutation-originals-required", problem.GetProperty("code").GetString());
                break;
            case "create-place":
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
                var validation = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
                Assert.NotNull(validation);
                Assert.Equal("mutation-request-invalid", validation.Extensions["code"]?.ToString());
                var error = Assert.Single(validation.Errors);
                Assert.Equal("request", error.Key);
                Assert.Equal("location requires a finite WGS84 coordinate pair.", Assert.Single(error.Value));
                break;
            default:
                var refusal = await TripMetadataReceiptHttp.ReadStructureEvidenceAsync(response, HttpStatusCode.BadRequest, "terminalUnapplied");
                Assert.Equal("mutation-request-invalid", refusal.GetProperty("code").GetString());
                Assert.False(refusal.GetProperty("futureEffects").GetBoolean());
                Assert.False(refusal.TryGetProperty("result", out _));
                break;
        }
        await AssertUnchangedAsync(original);
        Assert.Equal(0, saves);
        warmup.Verify(item => item.ScheduleWarmupAsync(It.IsAny<Guid>(), It.IsAny<bool>()), Times.Never);
    }

    /// <summary>Sends the original NaN witnesses to their respective bearer or protected Web owners.</summary>
    private static Task<HttpResponseMessage> SendInvalidCoordinatesAsync(HttpClient client, CoordinateSeed original, string action, object regions)
    {
        var region = original.Region;
        var api = $"/api/trips/{region.TripId}";
        return action switch
        {
            "create-place" => client.PostAsJsonAsync(api + "/conditional/places", new
            {
                expected = new { regionId = (Guid?)null, places = Array.Empty<object>(), regions },
                value = new { regionId = (Guid?)null, name = "Changed", notes = "Changed",
                    location = new { latitude = "NaN", longitude = 10 }, iconName = "changed", markerColor = "changed" }
            }),
            "update-place" => ApplyInvalidPlaceSaveAsync(client, original),
            "create-region" => TripMetadataReceiptHttp.DispatchWebStructureAsync(client, region.UserId, region.TripId,
                new("trip", region.TripId), "region-create", HttpMethod.Post, api + "/editor/regions/conditional/receipt", new
                {
                    expected = new { regions },
                    value = new { name = "Changed", notesHtml = "Changed", coverImage = new { rawUrl = "https://example.test/changed.jpg" },
                        center = new { latitude = "NaN", longitude = 10 } }
                }),
            "update-region" => TripMetadataReceiptHttp.DispatchWebStructureAsync(client, region.UserId, region.TripId,
                new("region", region.Id), "region-fields", HttpMethod.Patch, api + $"/editor/regions/{region.Id}/conditional/receipt", new
                {
                    expected = new { name = region.Name, notesHtml = RichNotes.Normalize(region.Notes),
                        coverImage = new { rawUrl = region.CoverImageUrl },
                        center = new { latitude = region.Center!.Y, longitude = region.Center.X } },
                    changes = new { name = "Changed", notesHtml = "Changed", coverImage = new { rawUrl = "https://example.test/changed.jpg" },
                        center = new { latitude = 10, longitude = "NaN" } }
                }),
            "retired-update-region" => client.PutAsync($"/api/trips/regions/{region.Id}",
                new StringContent("""{"name":"Changed","notes":"Changed","coverImageUrl":"changed","centerLatitude":10,"centerLongitude":"NaN"}""",
                    Encoding.UTF8, "application/json")),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }

    /// <summary>Reviews valid combined intent and changes only one coordinate before the protected apply.</summary>
    private static async Task<HttpResponseMessage> ApplyInvalidPlaceSaveAsync(HttpClient client, CoordinateSeed original)
    {
        var place = original.Place;
        var region = original.Region;
        var path = $"/api/trips/{region.TripId}/editor/places/{place.Id}";
        var expected = new { regionId = place.RegionId, name = place.Name, notesHtml = place.Notes,
            location = new { latitude = 37, longitude = 23 } };
        using var prepare = await client.PostAsJsonAsync(path + "/prepare",
            new { expected, changes = new { name = "Changed", notesHtml = "Changed", location = new { latitude = 10, longitude = 10 } } });
        Assert.True(prepare.IsSuccessStatusCode, await prepare.Content.ReadAsStringAsync());
        var preview = await prepare.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(preview.GetProperty("requiresReview").GetBoolean());
        return await TripMetadataReceiptHttp.DispatchWebStructureAsync(client, region.UserId, region.TripId,
            new("place", place.Id), "place-save", HttpMethod.Put, path + "/receipt", new
            {
                expected, changes = new { name = "Changed", notesHtml = "Changed", location = new { latitude = 10, longitude = "NaN" } },
                conditionToken = preview.GetProperty("conditionToken").GetString(), reviewed = true
            });
    }

    /// <summary>Null creates remain unlocated; scalar omission and reviewed unchanged coordinates preserve location/provenance.</summary>
    [PostgresFact]
    public async Task OptionalCoordinatesRetainCreateAndPartialUpdateBinding()
    {
        var original = await SeedAsync();
        await using var db = fixture.CreateContext();
        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddScoped(_ => fixture.CreateContext());
            services.AddSingleton<IDbContextFactory<ApplicationDbContext>>(new ManagedImportTestScope.Contexts(fixture));
            services.AddSingleton(Mock.Of<ICacheWarmupScheduler>());
            services.AddSingleton(Mock.Of<IWebHostEnvironment>(environment => environment.WebRootPath == Directory.GetCurrentDirectory()));
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ITripEditorGeocodeSearchService>());
        });
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", original.Region.UserId);

        using var web = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(web, app.Services, original.Region.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(web);
        var regions = await db.Regions.AsNoTracking().Where(item => item.TripId == original.Region.TripId)
            .Select(item => new { id = item.Id, displayOrder = item.DisplayOrder, isCanonical = item.Name == "Unassigned Places" })
            .ToArrayAsync();
        var tripId = original.Region.TripId;
        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(web, tripId, web: true);
        using var regionResponse = await TripMetadataReceiptHttp.DispatchWebStructureAsync(web, original.Region.UserId, tripId,
            new("trip", tripId), "region-create", HttpMethod.Post, $"/api/trips/{tripId}/editor/regions/conditional/receipt",
            new { expected = new { regions }, value = new { name = "Optional", notesHtml = (string?)null, coverImage = (object?)null, center = (object?)null } });
        var createdRegionId = (await TripMetadataReceiptHttp.StructureResultAsync(regionResponse)).GetProperty("id").GetGuid();
        var createdId = await CreateUnlocatedBearerPlaceAsync(client, db, original.Region);

        using var placeUpdate = await PatchWebPlaceAsync(web, original.Region, replacementBase, original.Place.Id,
            new { regionId = original.Place.RegionId, name = original.Place.Name, notesHtml = original.Place.Notes },
            new { name = "Partial", notesHtml = "<p>Partial <strong>rich</strong></p><script>alert('x')</script>" });
        Assert.Equal(original.Place.Id, (await TripMetadataReceiptHttp.StructureResultAsync(placeUpdate)).GetProperty("id").GetGuid());
        var editor = await web.GetFromJsonAsync<JsonElement>($"/api/trips/{tripId}/editor");
        Assert.Equal(JsonValueKind.Null,
            editor.GetProperty("regionsById").GetProperty(createdRegionId.ToString()).GetProperty("center").ValueKind);
        var updatedPlace = AssertEditorPlaceShape(editor, original.Place.Id);
        Assert.Equal("Partial", updatedPlace.GetProperty("name").GetString());
        Assert.Equal("<p>Partial <strong>rich</strong></p>", updatedPlace.GetProperty("notesHtml").GetString());
        Assert.Equal(1, updatedPlace.GetProperty("displayOrder").GetInt32());
        Assert.Equal("original-icon", updatedPlace.GetProperty("iconName").GetString());
        Assert.Equal("original-color", updatedPlace.GetProperty("markerColor").GetString());
        Assert.Equal("Original address", updatedPlace.GetProperty("address").GetString());
        Assert.Equal("Original feature", updatedPlace.GetProperty("resolvedFeatureName").GetString());
        Assert.Equal("museum", updatedPlace.GetProperty("resolvedFeatureType").GetString());
        var coordinates = updatedPlace.GetProperty("location");
        Assert.Equal(37d, coordinates.GetProperty("latitude").GetDouble());
        Assert.Equal(23d, coordinates.GetProperty("longitude").GetDouble());

        await AssertReviewedUnchangedCoordinatesAsync(client, original, coordinates);

        // Metadata-only updates preserve absent positions and omitted nullable Notes/Address without coercion (#853 Slice 2).
        using var absentUpdate = await PatchWebPlaceAsync(web, original.Region, replacementBase, createdId,
            new { regionId = original.Region.Id, name = "Optional" }, new { name = "Optional edited" });
        Assert.Equal(createdId, (await TripMetadataReceiptHttp.StructureResultAsync(absentUpdate)).GetProperty("id").GetGuid());
        editor = await web.GetFromJsonAsync<JsonElement>($"/api/trips/{tripId}/editor");
        var absentPlace = AssertEditorPlaceShape(editor, createdId);
        Assert.Equal("Optional edited", absentPlace.GetProperty("name").GetString());
        Assert.Equal("", absentPlace.GetProperty("notesHtml").GetString());
        Assert.Equal("", absentPlace.GetProperty("address").GetString());
        Assert.Equal(JsonValueKind.Null, absentPlace.GetProperty("originalValues").GetProperty("notesHtml").ValueKind);
        Assert.Equal(JsonValueKind.Null, absentPlace.GetProperty("originalValues").GetProperty("address").ValueKind);
        Assert.Equal(3, absentPlace.GetProperty("displayOrder").GetInt32());
        Assert.Equal("marker", absentPlace.GetProperty("iconName").GetString());
        Assert.Equal("bg-blue", absentPlace.GetProperty("markerColor").GetString());
        foreach (var field in new[] { "resolvedFeatureName", "resolvedFeatureType", "location" })
            Assert.Equal(JsonValueKind.Null, absentPlace.GetProperty(field).ValueKind);
        // A Notes-only Web edit supplies its genuine original and omits center intent to preserve the stored pair.
        using var regionUpdate = await TripMetadataReceiptHttp.DispatchWebStructureAsync(web, original.Region.UserId, tripId,
            new("region", original.Region.Id), "region-fields", HttpMethod.Patch, $"/api/trips/{tripId}/editor/regions/{original.Region.Id}/conditional/receipt",
            new { replacementBase, expected = new { notesHtml = RichNotes.Normalize(original.Region.Notes) }, changes = new { notesHtml = "Partial" } });
        Assert.Equal(original.Region.Id, (await TripMetadataReceiptHttp.StructureResultAsync(regionUpdate)).GetProperty("id").GetGuid());
        await AssertOptionalCoordinatesPersistedAsync(original, createdRegionId, createdId);
    }

    /// <summary>Checks the established bearer creation envelope and defaults for an explicitly unlocated Place.</summary>
    private static async Task<Guid> CreateUnlocatedBearerPlaceAsync(HttpClient client, ApplicationDbContext db, Region region)
    {
        var places = await db.Places.AsNoTracking().Where(item => item.RegionId == region.Id)
            .Select(item => new { id = item.Id, displayOrder = item.DisplayOrder }).ToArrayAsync();
        using var placeResponse = await client.PostAsJsonAsync($"/api/trips/{region.TripId}/conditional/places",
            new { expected = new { regionId = region.Id, places },
                value = new { regionId = region.Id, name = "Optional", notes = (string?)null, location = (object?)null, iconName = "", markerColor = "" } });
        Assert.Equal(HttpStatusCode.OK, placeResponse.StatusCode);
        Assert.Equal("application/json", placeResponse.Content.Headers.ContentType?.MediaType);
        using var placeDocument = JsonDocument.Parse(await placeResponse.Content.ReadAsStringAsync());
        var createdPlace = AssertCreatedPlaceShape(placeDocument.RootElement);
        Assert.Equal(region.TripId, placeDocument.RootElement.GetProperty("tripId").GetGuid());
        Assert.Equal(JsonValueKind.Null, placeDocument.RootElement.GetProperty("createdFallback").ValueKind);
        var createdId = createdPlace.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, createdId);
        Assert.Equal("Optional", createdPlace.GetProperty("name").GetString());
        Assert.Equal(3, createdPlace.GetProperty("displayOrder").GetInt32());
        Assert.Equal("marker", createdPlace.GetProperty("iconName").GetString());
        Assert.Equal("bg-blue", createdPlace.GetProperty("markerColor").GetString());
        foreach (var field in new[] { "notes", "address", "resolvedFeatureName", "resolvedFeatureType", "location" })
            Assert.Equal(JsonValueKind.Null, createdPlace.GetProperty(field).ValueKind);
        return createdId;
    }

    /// <summary>Applies a reviewed unchanged pair through the retained bearer coordinate writer.</summary>
    private static async Task AssertReviewedUnchangedCoordinatesAsync(HttpClient client, CoordinateSeed original, JsonElement coordinates)
    {
        var coordinatePath = $"/api/trips/{original.Region.TripId}/conditional/places/{original.Place.Id}/coordinates";
        var coordinateIntent = new Dictionary<string, object?>
        {
            ["expected"] = new { regionId = original.Place.RegionId, location = new { latitude = 37, longitude = 23 } },
            ["location"] = new { latitude = 37, longitude = 23 }
        };
        using var prepare = await client.PostAsJsonAsync(coordinatePath + "/prepare", coordinateIntent);
        Assert.True(prepare.StatusCode == HttpStatusCode.OK, await prepare.Content.ReadAsStringAsync());
        var preview = await prepare.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(preview.GetProperty("requiresReview").GetBoolean());
        coordinateIntent["conditionToken"] = preview.GetProperty("conditionToken").GetString();
        coordinateIntent["reviewed"] = true;
        using var unchanged = await client.PostAsJsonAsync(coordinatePath, coordinateIntent);
        Assert.True(unchanged.StatusCode == HttpStatusCode.OK, await unchanged.Content.ReadAsStringAsync());
        var applied = await unchanged.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(applied.GetProperty("applied").GetBoolean());
        Assert.Equal(coordinates.GetRawText(), applied.GetProperty("data").GetProperty("location").GetRawText());
    }

    /// <summary>Reads the final stored coordinates, omitted values and enrichment tuple through a fresh context.</summary>
    private async Task AssertOptionalCoordinatesPersistedAsync(CoordinateSeed original, Guid createdRegionId, Guid createdId)
    {
        await using var verify = fixture.CreateContext();
        var place = await verify.Places.SingleAsync(item => item.Id == original.Place.Id);
        var unlocated = await verify.Places.SingleAsync(item => item.Id == createdId);
        var region = await verify.Regions.SingleAsync(item => item.Id == original.Region.Id);
        Assert.Null((await verify.Regions.SingleAsync(item => item.Id == createdRegionId)).Center);
        Assert.Null(unlocated.Location);
        Assert.Null(unlocated.Notes);
        Assert.Null(unlocated.Address);
        Assert.Equal("Partial", place.Name);
        Assert.Equal("<p>Partial <strong>rich</strong></p>", place.Notes);
        Assert.Equal("Partial", region.Notes);
        Assert.Equal((23d, 37d, 4326), (place.Location!.X, place.Location.Y, place.Location.SRID));
        Assert.Equal((23d, 37d, 4326), (region.Center!.X, region.Center.Y, region.Center.SRID));
        Assert.Equal(original.Place.Address, place.Address);
        Assert.Equal(original.Place.ResolvedFeatureName, place.ResolvedFeatureName);
        Assert.Equal(original.Place.ResolvedFeatureType, place.ResolvedFeatureType);
        Assert.Equal(original.Place.AddressEnrichmentProvider, place.AddressEnrichmentProvider);
        Assert.Equal(original.Place.AddressEnrichmentStorageMode, place.AddressEnrichmentStorageMode);
        Assert.Equal(original.Place.AddressEnrichedAt, place.AddressEnrichedAt);
    }

    /// <summary>A metadata-only update suppresses a historical non-finite response position without repairing geography.</summary>
    [PostgresFact]
    public async Task HistoricalNonFinitePlaceUpdateReturnsNullLocationWithoutChangingStoredPoint()
    {
        var original = await SeedAsync();
        await using var db = fixture.CreateContext();
        // Seed outside current coordinate-input validation, without any dependent Segment.
        var historical = new Place
        {
            Id = Guid.NewGuid(), RegionId = original.Region.Id, UserId = original.Region.UserId,
            Name = "Historical", Notes = "<p>Historical</p>", DisplayOrder = 3,
            Address = "Historical address", IconName = "museum", MarkerColor = "bg-red",
            ResolvedFeatureName = "Historical museum", ResolvedFeatureType = "museum",
            AddressEnrichmentProvider = "geoapify", AddressEnrichmentStorageMode = "retained",
            AddressEnrichedAt = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
            Location = new Point(23, double.NaN) { SRID = 4326 }
        };
        db.Places.Add(historical);
        await db.SaveChangesAsync();
        await using (var before = fixture.CreateContext())
        {
            var stored = await before.Places.SingleAsync(item => item.Id == historical.Id);
            Assert.NotNull(stored.Location);
            Assert.Equal(23d, stored.Location.X);
            Assert.True(double.IsNaN(stored.Location.Y));
            Assert.Equal(4326, stored.Location.SRID);
        }

        var saves = 0;
        var warmup = new Mock<ICacheWarmupScheduler>();
        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(), services =>
        {
            services.AddScoped(_ =>
            {
                var context = fixture.CreateContext();
                context.SavingChanges += (_, _) => saves++;
                return context;
            });
            services.AddSingleton(warmup.Object);
            services.AddSingleton(Mock.Of<IWebHostEnvironment>(environment => environment.WebRootPath == Directory.GetCurrentDirectory()));
            services.AddSingleton(Mock.Of<ITripMapThumbnailGenerator>());
            services.AddSingleton(Mock.Of<ITripEditorGeocodeSearchService>());
        });
        using var client = app.GetTestClient();
        UserConnectionTokenHttpTests.Cookie(client, app.Services, original.Region.UserId);
        await UserConnectionTokenHttpTests.AddAntiforgeryAsync(client);

        var replacementBase = await TripMetadataReceiptHttp.ComparisonAsync(client, original.Region.TripId, web: true);
        using var response = await PatchWebPlaceAsync(client, original.Region, replacementBase, historical.Id,
            new { regionId = historical.RegionId, name = historical.Name, notesHtml = historical.Notes },
            new { name = "Historical edited", notesHtml = "<p>Updated <strong>history</strong></p><script>alert('x')</script>" });
        Assert.Equal(historical.Id, (await TripMetadataReceiptHttp.StructureResultAsync(response)).GetProperty("id").GetGuid());
        var editor = await client.GetFromJsonAsync<JsonElement>($"/api/trips/{original.Region.TripId}/editor");
        var place = AssertEditorPlaceShape(editor, historical.Id);
        Assert.Equal("Historical edited", place.GetProperty("name").GetString());
        Assert.Equal("<p>Updated <strong>history</strong></p>", place.GetProperty("notesHtml").GetString());
        Assert.Equal(3, place.GetProperty("displayOrder").GetInt32());
        Assert.Equal("museum", place.GetProperty("iconName").GetString());
        Assert.Equal("bg-red", place.GetProperty("markerColor").GetString());
        Assert.Equal("Historical address", place.GetProperty("address").GetString());
        Assert.Equal("Historical museum", place.GetProperty("resolvedFeatureName").GetString());
        Assert.Equal("museum", place.GetProperty("resolvedFeatureType").GetString());
        await using var verify = fixture.CreateContext();
        var persisted = await verify.Places.SingleAsync(item => item.Id == historical.Id);
        Assert.Equal("Historical edited", persisted.Name);
        Assert.Equal("<p>Updated <strong>history</strong></p>", persisted.Notes);
        Assert.Equal("Historical address", persisted.Address);
        Assert.Equal("Historical museum", persisted.ResolvedFeatureName);
        Assert.Equal("museum", persisted.ResolvedFeatureType);
        Assert.Equal(historical.AddressEnrichmentProvider, persisted.AddressEnrichmentProvider);
        Assert.Equal(historical.AddressEnrichmentStorageMode, persisted.AddressEnrichmentStorageMode);
        Assert.Equal(historical.AddressEnrichedAt, persisted.AddressEnrichedAt);
        Assert.NotNull(persisted.Location);
        Assert.Equal(23d, persisted.Location.X);
        Assert.True(double.IsNaN(persisted.Location.Y));
        Assert.Equal(4326, persisted.Location.SRID);
        // Protected scalars use explicit SQL setters; Web schedules no bearer Notes warm-up.
        Assert.Equal(0, saves);
        warmup.VerifyNoOtherCalls();
        // Keep this last so the red-first run proves all existing mutation/persistence behavior first.
        Assert.Equal(JsonValueKind.Null, place.GetProperty("location").ValueKind);
    }

    /// <summary>Writes selected Place fields through the typed owner without a coordinate selection.</summary>
    private static Task<HttpResponseMessage> PatchWebPlaceAsync(HttpClient client, Region region, string replacementBase,
        Guid placeId, object expected, object changes) =>
        TripMetadataReceiptHttp.DispatchWebStructureAsync(client, region.UserId, region.TripId, new("place", placeId), "place-fields",
            HttpMethod.Patch, $"/api/trips/{region.TripId}/editor/places/{placeId}/conditional/receipt", new { replacementBase, expected, changes });

    /// <summary>Checks the authenticated editor Place projection, including the private Planning fields.</summary>
    private static JsonElement AssertEditorPlaceShape(JsonElement editor, Guid placeId)
    {
        var place = editor.GetProperty("placesById").GetProperty(placeId.ToString());
        Assert.Equal(new[] { "id", "tripId", "regionId", "name", "notesHtml", "address", "resolvedFeatureName",
            "resolvedFeatureType", "location", "iconName", "markerColor", "displayOrder", "visitSummary", "capabilities", "originalValues",
            "photoInstanceId", "planning", "planningDiagnostics" }.Order(),
            place.EnumerateObject().Select(item => item.Name).Order());
        Assert.Equal(placeId, place.GetProperty("id").GetGuid());
        return place;
    }

    /// <summary>Freezes the checked bearer creation envelope and the complete Place keys without imposing JSON property order.</summary>
    private static JsonElement AssertCreatedPlaceShape(JsonElement root)
    {
        Assert.Equal(new[] { "applied", "contract", "createdFallback", "place", "placeOrder", "success", "tripId" },
            root.EnumerateObject().Select(item => item.Name).Order());
        Assert.Equal(JsonValueKind.True, root.GetProperty("success").ValueKind);
        Assert.Equal("bd2-1", root.GetProperty("contract").GetString());
        Assert.Equal(JsonValueKind.True, root.GetProperty("applied").ValueKind);
        var place = root.GetProperty("place");
        Assert.Equal(new[]
        {
            "id", "name", "notes", "displayOrder", "iconName", "markerColor", "address",
            "resolvedFeatureName", "resolvedFeatureType", "location",
            "addressEnrichmentProvider", "addressEnrichmentStorageMode", "addressEnrichedAt"
        }.Order(), place.EnumerateObject().Select(item => item.Name).Order());
        return place;
    }

    /// <summary>Seeds fixture-owned bearer authority and a waypoint route with sibling orders and retained provenance.</summary>
    private async Task<CoordinateSeed> SeedAsync()
    {
        var user = await fixture.CreateUserAsync();
        var trip = new Trip { Id = Guid.NewGuid(), UserId = user.Id, Name = "Coordinates" };
        fixture.RegisterTrip(trip.Id);
        var region = new Region
        {
            Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, Name = "Original", DisplayOrder = 1,
            Notes = "Original", CoverImageUrl = "original-cover", Center = new Point(23, 37) { SRID = 4326 }
        };
        var destination = new Region
        {
            Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, Name = "Destination", DisplayOrder = 2
        };
        var place = new Place
        {
            Id = Guid.NewGuid(), Region = region, UserId = user.Id, Name = "Original", DisplayOrder = 1,
            Notes = "Original", Address = "Original address", IconName = "original-icon", MarkerColor = "original-color",
            Location = new Point(23, 37) { SRID = 4326 }, ResolvedFeatureName = "Original feature", ResolvedFeatureType = "museum",
            AddressEnrichmentProvider = "geoapify", AddressEnrichmentStorageMode = "retained",
            AddressEnrichedAt = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var sibling = new Place
        {
            Id = Guid.NewGuid(), Region = region, UserId = user.Id, Name = "Sibling", DisplayOrder = 2,
            Location = new Point(24, 38) { SRID = 4326 }
        };
        var segment = new Segment
        {
            Id = Guid.NewGuid(), Trip = trip, UserId = user.Id, FromPlace = sibling, ToPlace = sibling, DisplayOrder = 1,
            RouteGeometry = new LineString([new(24, 38), new(23, 37), new(24, 38)]) { SRID = 4326 },
            EstimatedDistanceKm = 2, EstimatedDuration = TimeSpan.FromMinutes(10)
        };
        segment.Waypoints.Add(new SegmentWaypoint { Place = place, Position = 0, RouteVertexIndex = 1 });
        await using var db = fixture.CreateContext();
        db.ApiTokens.Add(new ApiToken
        {
            UserId = user.Id, User = null!, Name = "coordinates", TokenHash = ApiTokenService.HashToken(user.Id)
        });
        db.Regions.AddRange(region, destination);
        db.Places.AddRange(place, sibling);
        db.Segments.Add(segment);
        await db.SaveChangesAsync();
        // Compare PostgreSQL's committed microsecond timestamp after any rejected request.
        await db.Entry(trip).ReloadAsync();
        return new(region, destination, place, sibling, segment);
    }

    /// <summary>Reads committed state independently, including fallback absence and lifecycle-owned dependencies.</summary>
    private async Task AssertUnchangedAsync(CoordinateSeed expected)
    {
        await using var db = fixture.CreateContext();
        var region = await db.Regions.Include(item => item.Trip).SingleAsync(item => item.Id == expected.Region.Id);
        Assert.Equal((expected.Region.Name, expected.Region.Notes, expected.Region.CoverImageUrl, expected.Region.DisplayOrder),
            (region.Name, region.Notes, region.CoverImageUrl, region.DisplayOrder));
        Assert.Equal((23d, 37d, 4326), (region.Center!.X, region.Center.Y, region.Center.SRID));
        Assert.Equal(expected.Region.Trip.UpdatedAt, region.Trip.UpdatedAt);
        Assert.Equal(2, await db.Regions.CountAsync(item => item.TripId == region.TripId));
        Assert.False(await db.Regions.AnyAsync(item => item.TripId == region.TripId && item.Name == "Unassigned Places"));
        var places = await db.Places.Where(item => item.Region.TripId == region.TripId).OrderBy(item => item.DisplayOrder).ToArrayAsync();
        Assert.Equal(new[] { expected.Place.Id, expected.Sibling.Id }, places.Select(item => item.Id));
        Assert.Equal(new int?[] { 1, 2 }, places.Select(item => item.DisplayOrder));
        Assert.All(places, item => Assert.Equal(region.Id, item.RegionId));
        var place = places[0];
        Assert.Equal((expected.Place.Name, expected.Place.Notes, expected.Place.IconName, expected.Place.MarkerColor),
            (place.Name, place.Notes, place.IconName, place.MarkerColor));
        Assert.Equal((23d, 37d, 4326), (place.Location!.X, place.Location.Y, place.Location.SRID));
        Assert.Equal(expected.Place.Address, place.Address);
        Assert.Equal(expected.Place.ResolvedFeatureName, place.ResolvedFeatureName);
        Assert.Equal(expected.Place.ResolvedFeatureType, place.ResolvedFeatureType);
        Assert.Equal(expected.Place.AddressEnrichmentProvider, place.AddressEnrichmentProvider);
        Assert.Equal(expected.Place.AddressEnrichmentStorageMode, place.AddressEnrichmentStorageMode);
        Assert.Equal(expected.Place.AddressEnrichedAt, place.AddressEnrichedAt);
        var segment = await db.Segments.Include(item => item.Waypoints).SingleAsync(item => item.Id == expected.Segment.Id);
        Assert.Equal(expected.Segment.RowVersion, segment.RowVersion);
        Assert.Equal(expected.Segment.RouteGeometry!.Coordinates, segment.RouteGeometry!.Coordinates);
        Assert.Equal(expected.Segment.EstimatedDistanceKm, segment.EstimatedDistanceKm);
        Assert.Equal(expected.Segment.EstimatedDuration, segment.EstimatedDuration);
        Assert.Equal((expected.Sibling.Id, expected.Sibling.Id), (segment.FromPlaceId, segment.ToPlaceId));
        var waypoint = Assert.Single(segment.Waypoints);
        Assert.Equal((expected.Place.Id, 0, 1), (waypoint.PlaceId, waypoint.Position, waypoint.RouteVertexIndex));
    }

    /// <summary>Retains only fixture-owned original entities needed to compare independent persisted reads.</summary>
    private sealed record CoordinateSeed(Region Region, Region Destination, Place Place, Place Sibling, Segment Segment);
}
