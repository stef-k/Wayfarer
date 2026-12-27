using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;

namespace Wayfarer.Tests.Controllers;

/// <summary>Guard the classified production mutation inventory, including inherited controller filters.</summary>
public sealed class AntiforgeryDescriptorTests : TestBase
{
    // Explicit cookie contracts, not a blanket rule that treats read-only POSTs as mutations.
    private const string CookieActions = """
        Api.ActiveTrip.Web
        .Language.Set
        Admin.ActivityType.Create Admin.ActivityType.Edit Admin.ActivityType.DeleteConfirmed Admin.ActivityType.ConsolidateConfirmed
        Admin.ApiToken.Create Admin.ApiToken.Regenerate Admin.ApiToken.Delete
        Admin.Jobs.StartJob Admin.Jobs.PauseJob Admin.Jobs.ResumeJob Admin.Jobs.CancelJob
        Admin.Settings.Update Admin.Settings.DeleteAllMapTileCache Admin.Settings.DeleteLruCache
        Admin.Settings.ClearMbtilesCache Admin.Settings.UseRecommendedTileOutboundBudget
        Admin.Settings.AcknowledgeHistoricalTileOutboundBudget
        Admin.TransportProfile.Create Admin.TransportProfile.Edit Admin.TransportProfile.DeleteConfirmed
        Admin.Users.ChangePassword Admin.Users.Create Admin.Users.DeleteConfirmed Admin.Users.Edit
        Manager.ApiToken.Create Manager.ApiToken.Regenerate Manager.ApiToken.Delete
        Manager.Groups.Invite Manager.Groups.RemoveMember Manager.Groups.RevokeInvite Manager.Groups.ConfirmDelete
        Manager.Groups.InviteAjax Manager.Groups.RemoveMemberAjax Manager.Groups.RevokeInviteAjax
        Manager.Groups.Create Manager.Groups.Edit Manager.Users.Create Manager.Users.DeleteConfirmed
        Manager.Users.Edit Manager.Users.ChangePassword
        User.ApiToken.Create User.ApiToken.Replace
        User.TimelineCalendar.PeriodPost User.TimelineCalendar.StatisticsPost User.TimelineCalendar.AnalysisPost
        User.TimelineCalendar.RecordsPost User.TimelineCalendar.AvailabilityPost
        User.TimelinePhotoOwner.Settings User.TimelinePhotoOwner.Review User.TimelinePhotoOwner.Prepare User.TimelinePhotoOwner.Save
        User.VisitPhotoOwner.Settings User.VisitPhotoOwner.Review User.VisitPhotoOwner.Prepare User.VisitPhotoOwner.Save
        User.Timeline.UpdateSettings User.Groups.Create User.Groups.InviteAjax User.Groups.RemoveMemberAjax
        User.Groups.RevokeInviteAjax User.HiddenAreas.Create User.HiddenAreas.Edit User.HiddenAreas.DeleteConfirmed
        User.Location.Create User.Location.Edit User.Location.BulkEditNotes
        User.LocationImport.StartEnrichment User.LocationImport.PauseEnrichment User.LocationImport.ResumeEnrichment
        User.LocationImport.CancelEnrichment User.LocationImport.RetryDeferredEnrichment
        User.LocationImport.RepairIncompleteAddresses User.LocationImport.StartImport User.LocationImport.StopImport
        User.LocationImport.Delete User.LocationImport.Upload
        User.LocationProviderSettings.MigrateLegacyMapbox
        User.LocationProviderSettings.SaveProfile User.LocationProviderSettings.SaveCredential
        User.LocationProviderSettings.ChooseProvider User.LocationProviderSettings.ConsentMapboxPermanent
        User.LocationProviderSettings.VerifyMapboxPermanent User.LocationProviderSettings.VerifyGeoapify
        User.LocationProviderSettings.BackfillGeoapify User.LocationProviderSettings.Revoke User.LocationProviderSettings.SaveGuard
        User.Trip.Create User.Trip.Delete User.Trip.ToggleShareProgress User.Trip.Clone User.TripImport.Import User.TripImport.ReviewImport
        User.Trip.ExecuteViewerSharing User.Trip.IssueViewerSharing
        User.TripPhotoOwner.RulePreview User.TripPhotoOwner.Prepare User.TripPhotoOwner.Save
        User.TripPhotoSettings.Connect User.TripPhotoSettings.Disconnect User.TripPhotoSettings.Rules
        User.TripTags.Attach User.TripTags.Remove User.TripTags.ExecuteAttachTags User.TripTags.IssueAttachTags
        User.TripTags.ExecuteDetachTags User.TripTags.IssueDetachTags User.Visit.Edit User.Visit.Delete
        Api.Backfill.Apply Api.Backfill.Clear Api.ExternalRouteProposals.Generate Api.Groups.Create
        Api.Groups.ToggleOrgPeerVisibility Api.Groups.SetMemberOrgPeerVisibilityAccess Api.Groups.Leave Api.Groups.RemoveMember
        Api.Invitations.Create Api.Invitations.Accept Api.Invitations.Decline Api.Location.BulkDelete
        Api.TripLifecycleWeb.IssueCreate Api.TripLifecycleWeb.WriteCreate
        Api.TripLifecycleWeb.IssueDelete Api.TripLifecycleWeb.WriteDelete
        Api.TripLifecycleWeb.IssueClone Api.TripLifecycleWeb.WriteClone
        Api.TripLifecycleWeb.IssueVersion Api.TripLifecycleWeb.WriteVersion
        Api.TripLifecycleWeb.IssueStart Api.TripLifecycleWeb.WriteStart
        Api.TripLifecycleWeb.IssueApply Api.TripLifecycleWeb.WriteApply
        Api.TripLifecycleWeb.IssueCopy Api.TripLifecycleWeb.WriteCopy
        Api.TripLifecycleWeb.IssueFinish Api.TripLifecycleWeb.WriteFinish
        Api.TripLifecycleWeb.IssueImport Api.TripLifecycleWeb.WriteImport
        Api.TripComposition.Version Api.TripComposition.Start Api.TripComposition.Finish Api.TripComposition.Apply Api.TripComposition.Copy
        Api.TripEditor.PrepareCompositionCoordinates
        Api.TripEditor.CreateArea Api.TripEditor.UpdateArea Api.TripEditor.UpdateAreaGeometry Api.TripEditor.DeleteArea
        Api.TripEditor.OrderAreas Api.TripEditor.PatchMetadata Api.TripEditor.CreateRegion Api.TripEditor.UpdateRegion
        Api.TripEditor.IssueMetadataOperation Api.TripEditor.ExecuteReplaceTags Api.TripEditor.IssueReplaceTags
        Api.TripEditor.ExecuteEditorSharing Api.TripEditor.IssueEditorSharing
        Api.TripEditor.PreviewGuide Api.TripEditor.SaveGuide
        Api.TripEditor.PatchConditionalMetadata Api.TripEditor.PatchConditionalRegion Api.TripEditor.PatchConditionalArea
        Api.TripEditor.PatchConditionalSegmentNotes Api.TripEditor.PatchConditionalPlace Api.TripEditor.ProtectedPlanning
        Api.TripEditor.ProtectedSegmentFields Api.TripEditor.ProtectedSegmentCreation Api.TripEditor.ProtectedSegmentSave
        Api.TripEditor.ProtectedSegmentOrder Api.TripEditor.ProtectedSegmentDeletion Api.TripEditor.PreviewProtectedSegmentDeletion
        Api.TripEditor.PreviewProtectedSegmentRouteClear
        Api.TripEditor.ProtectedPlaceCreation Api.TripEditor.ProtectedPlaceSave Api.TripEditor.ProtectedPlaceOrder
        Api.TripEditor.ProtectedRegionDeletion Api.TripEditor.ProtectedPlaceDeletion
        Api.TripEditor.ProtectedRegionCreation Api.TripEditor.ProtectedRegionOrder
        Api.TripEditor.ProtectedAreaOrder Api.TripEditor.ProtectedAreaDeletion Api.TripEditor.PreviewProtectedAreaDeletion
        Api.TripEditor.ProtectedAreaCreation Api.TripEditor.ProtectedRegionFields Api.TripEditor.ProtectedPlaceFields Api.TripEditor.ProtectedAreaFields
        Api.TripEditor.ProtectedAreaGeometryFields Api.TripEditor.CheckPlanning Api.TripEditor.PreviewRegionDeletion Api.TripEditor.ConfirmRegionDeletion
        Api.TripEditor.PreviewPlaceDeletion Api.TripEditor.ConfirmPlaceDeletion
        Api.TripEditor.PreparePlaceUpdate Api.TripEditor.PrepareEditorPlaceOrder
        Api.TripEditor.DeleteRegion Api.TripEditor.OrderRegions Api.TripEditor.PrepareEditorRegionOrder Api.TripEditor.SearchGeocode Api.TripEditor.CreatePlace
        Api.TripEditor.UpdatePlace Api.TripEditor.DeletePlace Api.TripEditor.OrderPlaces Api.TripEditor.CreateSegment
        Api.TripEditor.UpdateSegment Api.TripEditor.DeleteSegment Api.TripEditor.OrderSegments Api.TripEditor.PutTags
        Api.TripEditor.PatchShareProgress Api.Users.DeleteAllUserLocations Api.Visit.BulkDelete
        """;

    // Cookie mutations whose actions validate the header explicitly; upload must never invoke a form-reading filter.
    // ProfilePhotoHttpTests and ProfilePhotoPostgresTests exercise refusal and valid-request controls.
    private const string ActionHeaderCookieActions = "Api.ProfilePhoto.Upload Api.ProfilePhoto.Remove";

    // These routes have their own credential authority; cookie tokens must not become a mobile requirement.
    // KeyStatus is a read-only POST under the same active bearer authority as Location ingestion.
    private const string BearerActions = """
        Api.ActiveTrip.Bearer
        Api.Trips.ProtectedSegmentFields Api.Trips.ProtectedSegmentDuration Api.Trips.ProtectedSegmentOrder
        Api.Trips.ProtectedSegmentDeletion Api.Trips.PreviewProtectedSegmentDeletion
        Api.Trips.ProtectedPlaceCoordinates Api.Trips.ProtectedPlaceMove Api.Trips.ProtectedPlaceOrder
        Api.Trips.ProtectedRegionDeletion Api.Trips.ProtectedPlaceDeletion
        Api.Trips.ProtectedRegionCreation Api.Trips.ProtectedRegionOrder Api.Trips.ProtectedPlaceCreation
        Api.Trips.ProtectedAreaOrder Api.Trips.ProtectedAreaDeletion Api.Trips.PreviewProtectedAreaDeletion
        Api.Trips.ProtectedRegionFields Api.Trips.ProtectedPlaceFields Api.Trips.ProtectedAreaFields
        Api.Location.KeyStatus
        Api.MobileLocationImports.Put Api.MobileLocationImports.Start Api.MobileLocationImports.Stop Api.MobileLocationImports.Delete
        Api.MobileLocationImports.Control
        Api.Location.CheckIn Api.Location.CheckInBatch Api.Location.LogLocation Api.Location.Delete
        Api.MobileGroups.Latest Api.MobileGroups.Query
        Api.MobileGroupManagement.Create Api.MobileGroupManagement.Invite Api.MobileGroupManagement.Revoke Api.MobileGroupManagement.Leave
        Api.MobileInvitations.Accept Api.MobileInvitations.Decline
        Api.MobileGroups.SetPeerVisibility Api.MobileRouting.Route Api.Trips.CreateConditionalPlace Api.Trips.UpdatePlace
        Api.Trips.DeletePlace Api.Trips.CreateConditionalRegion Api.Trips.UpdateTrip Api.Trips.UpdateSegmentNotes
        Api.Trips.RejectUnconditionalRegionCreation Api.Trips.RejectUnconditionalPlaceCreation
        Api.Trips.UpdateRegion Api.Trips.UpdateArea Api.Trips.DeleteRegion Api.Trips.CloneTrip
        Api.TripLifecycle.IssuePrivateCreate Api.TripLifecycle.WritePrivateCreate
        Api.TripLifecycle.IssueClone Api.TripLifecycle.WriteClone
        Api.TripLifecycle.IssueVersion Api.TripLifecycle.WriteVersion
        Api.TripLifecycle.IssueStart Api.TripLifecycle.WriteStart
        Api.TripLifecycle.IssueApply Api.TripLifecycle.WriteApply
        Api.TripLifecycle.IssueCopy Api.TripLifecycle.WriteCopy
        Api.TripLifecycle.IssueFinish Api.TripLifecycle.WriteFinish
        Api.TripLifecycle.IssueImport Api.TripLifecycle.WriteImport
        Api.Trips.CreateVersion Api.Trips.StartComposition Api.Trips.FinishComposition Api.Trips.ApplyComposition Api.Trips.CopyToExisting Api.Trips.ImportNative Api.Trips.ReviewNative
        Api.Trips.PreviewRegionDeletion Api.Trips.ConfirmRegionDeletion
        Api.Trips.PreviewPlaceDeletion Api.Trips.ConfirmPlaceDeletion
        Api.Trips.IssueMetadataOperation Api.Trips.ExecuteReplaceTags Api.Trips.IssueReplaceTags
        Api.Trips.ExecuteSavedView Api.Trips.IssueSavedView
        Api.Trips.PatchConditionalMetadata Api.Trips.PatchConditionalRegion Api.Trips.PatchConditionalArea
        Api.Trips.PatchConditionalSegmentNotes Api.Trips.PatchConditionalPlace Api.Trips.PatchPlanning Api.Trips.ProtectedPlanning
        Api.Trips.PreparePlaceCoordinates Api.Trips.ApplyPlaceCoordinates Api.Trips.PreparePlaceMove Api.Trips.ApplyPlaceMove
        Api.Trips.PreparePlaceOrder Api.Trips.ApplyPlaceOrder Api.Trips.PrepareRegionOrder Api.Trips.ApplyRegionOrder
        """;

    // Unsafe verbs used only for queries remain deliberate, enumerated exceptions.
    private const string QueryActions = """
        Api.MobilePhotos.List Api.OwnerVisits.History Api.OwnerVisits.Open Api.OwnerVisits.Progress
        Api.Groups.Latest Api.Groups.Query Api.Location.GetUserLocations Api.Visit.GetLocationCounts
        Api.TripEditor.MySchedule Api.Trips.OpenSchedule Api.Trips.QuerySchedule Api.Trips.CheckPlanning
        Public.UsersTimeline.GetPublicTimeline
        """;

    // The retired cookie PATCH returns a fixed upgrade refusal without invoking a write.
    private const string FixedPlanningRefusal = "Api.TripEditor.RefuseLegacyPlanning";

    /// <summary>Inspect production descriptors rather than reflecting only direct method attributes.</summary>
    [Fact]
    public async Task ProductionMutationContracts_HaveOnlyTheirIntendedValidation()
    {
        await using var app = await IdentityRouteHost.StartAsync(CreateDbContext(), CreateTestDirectory());
        var all = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>().ToArray();
        var unsafeActions = all.Where(action => Methods(action).Any(method => method is "POST" or "PUT" or "PATCH" or "DELETE")).ToArray();
        var classified = (CookieActions + " " + ActionHeaderCookieActions + " " + BearerActions + " " + QueryActions + " " +
            FixedPlanningRefusal + " Api.Location.Update Api.LocationMutation.Execute")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        Assert.All(unsafeActions, action => Assert.Contains(Key(action), classified));
        foreach (var key in CookieActions.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = unsafeActions.Where(action => Key(action) == key).ToArray();
            Assert.NotEmpty(matches);
            Assert.All(matches, action =>
            {
                Assert.Contains(action.FilterDescriptors, filter => filter.Filter is ValidateAntiForgeryTokenAttribute
                    or AutoValidateAntiforgeryTokenAttribute);
                Assert.DoesNotContain(action.FilterDescriptors, filter => filter.Filter is IgnoreAntiforgeryTokenAttribute);
            });
        }
        foreach (var key in ActionHeaderCookieActions.Split(' '))
        {
            var action = Assert.Single(unsafeActions, action => Key(action) == key);
            NoValidation(action); // Header validation belongs to the action, not an MVC antiforgery filter.
            Assert.DoesNotContain(action.FilterDescriptors, filter => filter.Filter is IgnoreAntiforgeryTokenAttribute);
        }
        var admins = unsafeActions.Where(action => action.RouteValues["area"] == "Admin").ToArray();
        Assert.Equal(24, admins.Length);
        Assert.All(admins, action => Assert.Contains(action.FilterDescriptors,
            filter => filter.Filter is ValidateAntiForgeryTokenAttribute));
        foreach (var key in BearerActions.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = all.Where(action => Key(action) == key).ToArray();
            Assert.NotEmpty(matches);
            Assert.All(matches, NoValidation);
        }
        var refusedPlanning = Assert.Single(unsafeActions, action => Key(action) == FixedPlanningRefusal);
        Assert.Equal(["PATCH"], Methods(refusedPlanning));
        NoValidation(refusedPlanning);
        var mixedActions = all.Where(action => action.FilterDescriptors.Any(filter => filter.Filter is CookieFirstAntiforgeryAttribute)).ToArray();
        Assert.Equal(2, mixedActions.Length);
        var protectedLocation = Assert.Single(mixedActions, action => Key(action) == "Api.LocationMutation.Execute");
        Assert.Equal(["POST"], Methods(protectedLocation));
        Assert.Equal("api/location/{id:int}/mutations/{baseId:guid}/{actionId:guid}", protectedLocation.AttributeRouteInfo!.Template);
        Assert.True(Assert.Single(protectedLocation.FilterDescriptors.Select(filter => filter.Filter).OfType<CookieFirstAntiforgeryAttribute>()).ProtectedMutation);
        var mixed = Assert.Single(mixedActions, action => Key(action) == "Api.Location.Update");
        Assert.Equal("Api.Location.Update", Key(mixed));
        Assert.Equal(["PUT"], Methods(mixed));
        Assert.Equal("api/Location/{id:int}", mixed.AttributeRouteInfo!.Template);
        Assert.DoesNotContain(mixed.FilterDescriptors, filter => filter.Filter is IgnoreAntiforgeryTokenAttribute
            or ValidateAntiForgeryTokenAttribute or AutoValidateAntiforgeryTokenAttribute);
        // Deliberate read-only queries, including provider settings navigation.
        foreach (var key in (QueryActions + " User.LocationProviderSettings.Index User.ApiToken.Index")
                     .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var matches = all.Where(action => Key(action) == key).ToArray();
            Assert.NotEmpty(matches);
            Assert.All(matches, NoValidation);
        }
    }

    /// <summary>Conventional settings routes separate User-authorized GET navigation from the protected command.</summary>
    [Fact]
    public async Task ProviderSettings_SeparatesReadAndCommandDescriptors()
    {
        await using var app = await IdentityRouteHost.StartAsync(CreateDbContext(), CreateTestDirectory());
        var all = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>().ToArray();
        var index = Assert.Single(all, action => Key(action) == "User.LocationProviderSettings.Index");
        var command = Assert.Single(all, action => Key(action) == "User.LocationProviderSettings.MigrateLegacyMapbox");
        Assert.Equal(["GET"], Methods(index));
        Assert.Equal(["POST"], Methods(command));
        foreach (var action in new[] { index, command })
        {
            Assert.Null(action.AttributeRouteInfo);
            Assert.Contains(action.EndpointMetadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>(),
                metadata => metadata.Roles == "User");
            Assert.DoesNotContain(action.EndpointMetadata, metadata => metadata is Microsoft.AspNetCore.Authorization.IAllowAnonymous);
        }
        Assert.Single(command.Parameters);
        Assert.Equal(typeof(CancellationToken), command.Parameters[0].ParameterType);
    }

    /// <summary>The intended mobile clone POST survives while the accidental unconstrained alias disappears.</summary>
    [Fact]
    public async Task Clone_HasOnlyItsIntendedPostRoute()
    {
        var db = CreateDbContext();
        var owner = TestDataFixtures.CreateUser(id: "source");
        var caller = TestDataFixtures.CreateUser(id: "mobile");
        var id = Guid.NewGuid();
        db.Users.AddRange(owner, caller);
        db.ApiTokens.Add(new ApiToken { User = caller, UserId = caller.Id, Name = "mobile", Token = "phone" });
        db.Trips.Add(new Trip { Id = id, User = owner, UserId = owner.Id, Name = "Shared trip", IsPublic = true, ContributionPolicy = "CC-BY-4.0" });
        await db.SaveChangesAsync();
        await using var app = await IdentityRouteHost.StartAsync(db, CreateTestDirectory(),
            services => services.AddSingleton(Mock.Of<ICacheWarmupScheduler>()));
        var all = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>();
        // Deliberate acquisition has its own constrained GET, separate from private Clone.
        var offline = Assert.Single(all, action => Key(action) == "Api.Trips.GetOfflineTrip");
        Assert.Equal("api/Trips/{id:guid}/offline", offline.AttributeRouteInfo!.Template);
        Assert.Equal(["GET"], Methods(offline));
        var clone = Assert.Single(all, action => Key(action) == "Api.Trips.CloneTrip");
        Assert.Equal("api/Trips/{id}/clone", clone.AttributeRouteInfo!.Template);
        Assert.Equal(["POST"], Methods(clone));
        using var client = app.GetTestClient();
        using var intended = await client.PostAsync($"/api/trips/{id}/clone", null);
        Assert.Equal(HttpStatusCode.Unauthorized, intended.StatusCode);
        Assert.Equal("Missing or invalid API token.", await intended.Content.ReadAsStringAsync());
        using var get = await client.GetAsync($"/api/trips/{id}/clone");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        using var alias = await client.GetAsync($"/api/Trips/api/trips/{id}/clone");
        Assert.Equal(HttpStatusCode.NotFound, alias.StatusCode);
        // Authenticated Clone now requires a real transaction/token barrier; routed positive and revoked
        // controls live in TripCloneWorkflowPostgresTests, alongside the complete persisted graph proof.
    }

    /// <summary>Use method identity because MVC ActionName can intentionally differ on confirmation forms.</summary>
    private static string Key(ControllerActionDescriptor action) =>
        $"{action.RouteValues["area"]}.{action.ControllerName}.{action.MethodInfo.Name}";

    /// <summary>Read effective selector constraints, including the unconstrained-selector case.</summary>
    private static string[] Methods(ControllerActionDescriptor action) => action.ActionConstraints?
        .OfType<HttpMethodActionConstraint>().SelectMany(constraint => constraint.HttpMethods).ToArray() ?? [];

    /// <summary>Bearer/read exclusions must not gain either unconditional or conditional cookie validation.</summary>
    private static void NoValidation(ControllerActionDescriptor action) => Assert.DoesNotContain(action.FilterDescriptors,
        filter => filter.Filter is ValidateAntiForgeryTokenAttribute or AutoValidateAntiforgeryTokenAttribute
            or CookieFirstAntiforgeryAttribute);
}
