using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MvcFrontendKit.Extensions;
using Microsoft.Extensions.Options;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Models.Options;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;
using Serilog;
using Wayfarer.CommandLine;
using Wayfarer.Jobs;
using Wayfarer.Localization;
using Wayfarer.Middleware;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services;
using Wayfarer.Services.ExternalRouting;
using Wayfarer.Services.LocationProviders;
using Wayfarer.Services.LocationEnrichment;
using Wayfarer.Swagger;
using Wayfarer.Util;

// Explicit browser provisioning uses this build's Playwright API before any host/DB/storage setup.
if (PlaywrightCli.TryHandle(args, out var playwrightExitCode))
{
    Environment.ExitCode = playwrightExitCode;
    return;
}

if (AppVersionCli.TryHandle(args, new AppVersionProvider(), Console.Out, Console.Error, out var versionExitCode))
{
    Environment.ExitCode = versionExitCode;
    return;
}

// History preparation is operator-run and must not start the web host, jobs or providers.
if (args.Length > 0 && args[0] == "history-data")
{
    Environment.ExitCode = await LocationHistoryCli.RunAsync(args, Console.Out, Console.Error);
    return;
}

// Explicit preparation exits before web startup, migrations, seeding, logging or jobs.
if (args.Length > 0 && args[0] == "data-protection")
{
    Environment.ExitCode = await DataProtectionCli.RunAsync(args, Console.Out, Console.Error);
    return;
}

// Read-only recovery inspection exits before application or scheduler startup.
if (args is ["recovery-source"])
{
    Environment.ExitCode = await RecoverySourceCli.RunAsync(Console.Out, Console.Error);
    return;
}

// Lifecycle commands exit before web service registration or scheduler construction.
if (LifecycleCli.Handles(args))
{
    Environment.ExitCode = await LifecycleCli.RunAsync(args, Console.In, Console.Out, Console.Error);
    return;
}

var builder = WebApplication.CreateBuilder(args);
// Match the documented container stop grace; Quartz observes the host cancellation deadline.
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(60));

#region CLI Command Handling

if (args.Length > 0 && args[0] == "reset-password") { await HandlePasswordResetCommand(args); return; }

#endregion CLI Command Handling

#region Configuration Setup

var storagePaths = ApplicationConfiguration.Configure(builder);

#endregion Configuration Setup

#region Serilog Logging Setup

ApplicationConfiguration.ConfigureLogging(builder, storagePaths);

#endregion Serilog Logging Setup

#region Database Configuration

// Configuring database connection and Entity Framework setup
ConfigureDatabase(builder);

#endregion Database Configuration

#region Identity Configuration

// Configuring authentication, user roles, and identity management
ConfigureIdentity(builder);

#endregion Identity Configuration

#region Forwarded Headers Configuration

#endregion Forwarded Headers Configuration

#region Quartz Configuration

// Configuring Quartz for job scheduling
ConfigureQuartz(builder);

#endregion Quartz Configuration

#region Forwarded Headers Configuration

// NEW: Configure forwarded headers for nginx proxy support
TrustedProxyConfiguration.Configure(builder);

#endregion Forwarded Headers Configuration

#region Configure other services

ConfigureServices(builder);

#endregion Configure other services

var app = builder.Build();

// Production activation is read-only with respect to schema and administrator state.
if (app.Environment.IsProduction())
{
    if (!await ApplicationReadiness.IsReadyAsync(app.Services))
        throw new InvalidOperationException("Application is not prepared; run explicit database migrate, seed and admin bootstrap maintenance.");
}
else
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
    await QuartzSchemaInstaller.EnsureQuartzTablesExistAsync(app.Services);
    await SeedDatabase(app);
}
await DataProtectionAuthority.ValidateAsync(app.Services);

// Register before health branches, error handlers and static middleware to cover every response.
app.UseMiddleware<BrowserResponsePolicyMiddleware>();

// Health responses precede redirects/authentication and never expose dependency diagnostics.
app.Map("/health/live", branch => branch.Run(context => context.Response.WriteAsync("live")));
app.Map("/health/ready", branch => branch.Run(async context =>
{
    var ready = await ApplicationReadiness.IsReadyAsync(app.Services, context.RequestAborted);
    context.Response.StatusCode = ready ? 200 : 503;
    await context.Response.WriteAsync(ready ? "ready" : "not ready");
}));

#region Middleware Setup

// Setting up middleware components, including performance monitoring and error handling
ConfigureAreas(app);
ConfigureMiddleware(app);

#endregion Middleware Setup

// Warn if tile provider contact email is not configured in non-Development environments.
if (!app.Environment.IsDevelopment()
    && string.IsNullOrEmpty(app.Configuration.GetSection("Application:ContactEmail").Value))
{
    app.Logger.LogWarning("Application:ContactEmail is not configured. Tile requests to upstream providers " +
                          "will use a default contact email. Set this via the Application__ContactEmail " +
                          "environment variable in your systemd service file.");
}

// A wildcard host filter cannot safely identify this deployment to an upstream tile provider.
if (!app.Environment.IsDevelopment()
    && !TileCacheService.HasTrustworthyAllowedHosts(app.Configuration))
{
    app.Logger.LogWarning(
        "AllowedHosts does not contain a specific public Wayfarer hostname. " +
        "Upstream tile requests will omit Referer until AllowedHosts is configured, which may cause provider blocking. " +
        "Set AllowedHosts through the AllowedHosts environment variable in the systemd service.");
}

// Close tile admission, cancel foreground/background work, and boundedly drain on shutdown.
app.Lifetime.ApplicationStopping.Register(TileCacheService.StopOutboundBudget);

app.Run();

#region Methods

/// <summary>Resets through Identity with the shared policy while retaining deprecated command transport.</summary>
static async Task HandlePasswordResetCommand(string[] args)
{
    Console.Error.WriteLine("Deprecated: use admin reset <username> --stdin for protected password input.");
    if (args.Length != 3)
    {
        Console.WriteLine("Usage: reset-password <username> <new-password>");
        return;
    }

    var username = args[1];
    var newPassword = args[2];

    // Build a minimal command host so UserManager is resolved from a normal DI scope.
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddDbContext<ApplicationDbContext>(options =>
        options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"),
            x => x.UseNetTopologySuite()));
    builder.Services.AddDefaultIdentity<ApplicationUser>(IdentityPasswordPolicy.Configure)
        .AddRoles<IdentityRole>()
        .AddEntityFrameworkStores<ApplicationDbContext>()
        .AddDefaultTokenProviders();

    await using var app = builder.Build();
    using var scope = app.Services.CreateScope();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

    var user = await userManager.FindByNameAsync(username);
    if (user == null)
    {
        Console.WriteLine($"User '{username}' not found.");
        return;
    }

    var token = await userManager.GeneratePasswordResetTokenAsync(user);
    var result = await userManager.ResetPasswordAsync(user, token, newPassword);

    if (result.Succeeded)
    {
        Console.WriteLine($"Password for user '{username}' has been reset successfully.");
    }
    else
    {
        Console.WriteLine("Failed to reset password. Errors:");
        foreach (var error in result.Errors) Console.WriteLine($" - {error.Description}");
    }
}

// Method to configure the database connection and Entity Framework setup
static void ConfigureDatabase(WebApplicationBuilder builder)
{
    // Retrieve the connection string from the configuration
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ??
                           throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

    // Add DbContext to the DI container, configure it with PostgreSQL and NetTopologySuite for spatial data
    // builder.Services.AddDbContext<ApplicationDbContext>(options =>
    //     options.UseNpgsql(connectionString, x => x.UseNetTopologySuite()));

    // use a pool of db connections instead of spawning a new per request
    builder.Services.AddPooledDbContextFactory<ApplicationDbContext>(options =>
    {
        options.UseNpgsql(connectionString, x => x.UseNetTopologySuite());
        // Suppress pending model changes warning - EF Core sometimes detects false positives
        // that don't result in actual schema changes (e.g., minor snapshot differences)
        options.ConfigureWarnings(warnings =>
            warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
    });
    builder.Services.AddScoped(provider =>
        provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());
    builder.Services.AddSingleton<IDbContextFactory<ApplicationDbContext>, LocationEnrichmentDbContextFactory>();

    // Add exception handling for database-related errors during development
    builder.Services.AddDatabaseDeveloperPageExceptionFilter();
}

/// <summary>Configures web Identity and shares Production password requirements with maintenance hosts.</summary>
static void ConfigureIdentity(WebApplicationBuilder builder)
{
    // Share one bounded client budget across the selected Identity page handlers.
    builder.Services.AddSingleton(new IdentityAttemptAdmission(TimeProvider.System));
    builder.Services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
        options.Filters.AddService<IdentityAttemptAdmission>());

    // Add default identity services for user authentication
    builder.Services.AddDefaultIdentity<ApplicationUser>(options =>
        {
            // Preserve the legacy Development seed; Production mutations use maintenance requirements.
            if (builder.Environment.IsProduction()) IdentityPasswordPolicy.Configure(options);
            options.SignIn.RequireConfirmedAccount = false; // Disables confirmed email requirement
            options.User.RequireUniqueEmail = false; // Allows non-unique email addresses

            // Account lockout settings to protect against brute-force attacks
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.AllowedForNewUsers = true;
        })
        .AddErrorDescriber<WebIdentityErrorDescriber>() // Applies to Web Identity and account-management descriptions.
        .AddRoles<IdentityRole>() // Adds role-based authorization
        .AddEntityFrameworkStores<ApplicationDbContext>() // Uses EF Core for user store
        .AddDefaultTokenProviders(); // Adds support for token-based authentication

    // Check current account activity and stamp on every application-cookie presentation.
    builder.Services.ConfigureApplicationCookie(ActiveAccountCookie.Configure);
}

// Method to configure Quartz for job scheduling
static void ConfigureQuartz(WebApplicationBuilder builder)
{
    var cs = builder.Configuration.GetConnectionString("DefaultConnection")
             ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

    // 0) Register your job implementations in DI
    //    So JobFactory can resolve them by type
    builder.Services.AddTransient<LogCleanupJob>();
    builder.Services.AddTransient<AuditLogCleanupJob>();
    builder.Services.AddTransient<VisitCleanupJob>();
    builder.Services.AddTransient<RateLimitCleanupJob>();
    ReceiptMaintenance.Register(builder.Services);
    // ...and any other IJob implementations you'll use

    // 1) Register your JobFactory & Listeners
    // builder.Services.AddSingleton<IJobFactory, JobFactory>();
    builder.Services.AddSingleton<IJobFactory, ScopedJobFactory>();
    builder.Services.AddScoped<IJobListener, JobExecutionListener>();
    builder.Services.AddTransient<LocationImportJob>();
    builder.Services.AddTransient<LocationEnrichmentJob>();
    builder.Services.AddScoped<Wayfarer.Services.LocationEnrichment.LocationEnrichmentScheduler>();
    builder.Services.AddScoped<Wayfarer.Services.LocationEnrichment.LocationEnrichmentReconciler>();
    // Explicitly constructed managed collaborators and DI-owned Web/reconciliation paths use one projection owner.
    builder.Services.AddSingleton(Wayfarer.Services.LocationImports.LocationImportProjectionCoordinator.Shared);
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.LocationImportReconciler>();
    // Managed import support requires a qualified existing local store; full mobile integration remains pending.
    builder.Services.Configure<Wayfarer.Services.LocationImports.ManagedImportOptions>(builder.Configuration.GetSection("LocationImports"));
    builder.Services.AddSingleton<Wayfarer.Services.LocationImports.ManagedImportStorageGate>();
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.ManagedImportUpload>();
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.ManagedImportStatus>();
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.ManagedImportCleanup>();
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.ManagedImportLifecycle>();
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.LocationImportEnrichmentHandoff>();
    builder.Services.AddHostedService<Wayfarer.Services.LocationImports.ManagedImportMaintenance>();
    builder.Services.AddScoped<Wayfarer.Services.LocationImports.ILocationImportLifecycle,
        Wayfarer.Services.LocationImports.LocationImportLifecycle>();
    builder.Services.AddScoped<Wayfarer.Services.LocationEnrichment.ILocationEnrichmentBatch,
        Wayfarer.Services.LocationProviders.GeoapifyLocationBackfillService>();
    builder.Services.AddScoped<Wayfarer.Jobs.ILocationEnrichmentWorker,
        Wayfarer.Services.LocationEnrichment.LocationEnrichmentWorker>();
    builder.Services.AddScoped<Wayfarer.Services.LocationEnrichment.IWorkflowScheduleProjection,
        Wayfarer.Services.LocationEnrichment.WorkflowScheduleProjection>();
    builder.Services.AddScoped<Wayfarer.Services.LocationEnrichment.IImportEnrichmentHandoff,
        Wayfarer.Services.LocationEnrichment.ImportEnrichmentHandoff>();
    builder.Services.AddScoped<Wayfarer.Services.LocationEnrichment.ILocationEnrichmentPresentationProjector,
        Wayfarer.Services.LocationEnrichment.LocationEnrichmentPresentationProjector>();

    // 2) Build & start the Quartz scheduler
    builder.Services.AddSingleton<IScheduler>(sp =>
    {
        var props = new NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = "QuartzScheduler",
            ["quartz.scheduler.instanceId"] = "AUTO",
            ["quartz.jobStore.type"] = "Quartz.Impl.AdoJobStore.JobStoreTX, Quartz",
            ["quartz.jobStore.driverDelegateType"] = "Quartz.Impl.AdoJobStore.PostgreSQLDelegate, Quartz",
            ["quartz.jobStore.tablePrefix"] = "qrtz_",
            ["quartz.jobStore.useProperties"] = "true",
            ["quartz.jobStore.dataSource"] = "default",
            ["quartz.dataSource.default.provider"] = "Npgsql",
            ["quartz.dataSource.default.connectionString"] = cs,
            ["quartz.serializer.type"] = "Quartz.Simpl.JsonObjectSerializer, Quartz.Serialization.Json"
        };

        var factory = new StdSchedulerFactory(props);
        var scheduler = factory.GetScheduler().Result;

        scheduler.JobFactory = sp.GetRequiredService<IJobFactory>();
        using var scope = sp.CreateScope();
        scheduler.ListenerManager.AddJobListener(scope.ServiceProvider.GetRequiredService<IJobListener>());

        // Schedule maintenance jobs once if missing
        var logJobKey = new JobKey("LogCleanupJob", "Maintenance");
        var auditJobKey = new JobKey("AuditLogCleanupJob", "Maintenance");

        if (!scheduler.CheckExists(logJobKey).Result)
        {
            var job = JobBuilder.Create<LogCleanupJob>()
                .WithIdentity(logJobKey)
                .StoreDurably()
                .Build();

            var trigger = TriggerBuilder.Create()
                .ForJob(job)
                .WithIdentity("LogCleanupTrigger", "Maintenance")
                .StartNow()
                .WithSimpleSchedule(x => x.WithIntervalInHours(24).RepeatForever())
                .Build();

            scheduler.ScheduleJob(job, trigger).Wait();
        }

        if (!scheduler.CheckExists(auditJobKey).Result)
        {
            var job = JobBuilder.Create<AuditLogCleanupJob>()
                .WithIdentity(auditJobKey)
                .StoreDurably()
                .Build();

            var trigger = TriggerBuilder.Create()
                .ForJob(job)
                .WithIdentity("AuditLogCleanupTrigger", "Maintenance")
                .StartNow()
                .WithSimpleSchedule(x => x.WithIntervalInHours(24).RepeatForever())
                .Build();

            scheduler.ScheduleJob(job, trigger).Wait();
        }

        // Visit cleanup job - closes stale open visits and deletes stale candidates
        var visitJobKey = new JobKey("VisitCleanupJob", "Maintenance");
        if (!scheduler.CheckExists(visitJobKey).Result)
        {
            var job = JobBuilder.Create<VisitCleanupJob>()
                .WithIdentity(visitJobKey)
                .StoreDurably()
                .Build();

            var trigger = TriggerBuilder.Create()
                .ForJob(job)
                .WithIdentity("VisitCleanupTrigger", "Maintenance")
                .StartNow()
                .WithSimpleSchedule(x => x.WithIntervalInHours(24).RepeatForever())
                .Build();

            scheduler.ScheduleJob(job, trigger).Wait();
        }

        // Rate limit cache cleanup job — sweeps expired entries from all in-memory rate limit
        // caches every 5 minutes to prevent unbounded memory growth from accumulated stale entries.
        var rateLimitJobKey = new JobKey("RateLimitCleanupJob", "Maintenance");
        if (!scheduler.CheckExists(rateLimitJobKey).Result)
        {
            var job = JobBuilder.Create<RateLimitCleanupJob>()
                .WithIdentity(rateLimitJobKey)
                .StoreDurably()
                .Build();

            var trigger = TriggerBuilder.Create()
                .ForJob(job)
                .WithIdentity("RateLimitCleanupTrigger", "Maintenance")
                .StartNow()
                .WithSimpleSchedule(x => x.WithIntervalInMinutes(5).RepeatForever())
                .Build();

            scheduler.ScheduleJob(job, trigger).Wait();
        }

        ReceiptMaintenance.Configure(scheduler);
        ProfilePhotoCleanupJob.Configure(scheduler);
        return scheduler;
    });

    // 3) Host Quartz as a background service
    builder.Services.AddSingleton<IHostedService, QuartzHostedService>();
}

// Method to configure services for the application
static void ConfigureServices(WebApplicationBuilder builder)
{
    // Use one explicit durable authority for Identity and all protected provider credentials.
    builder.AddWayfarerDataProtection();
    builder.Services.AddScoped<StableIdentityReadiness>();
    // Explicitly register IHttpContextAccessor for services that need it (e.g., TileCacheService).
    // Some framework components may register it implicitly, but explicit registration is safer.
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<IAppVersionProvider, AppVersionProvider>();

    // Register memory cache for application services
    builder.Services.AddMemoryCache();
    builder.Services.AddSingleton<TileMetadataHotCache>(); builder.Services.AddTripEditorGeocodeSearch(builder.Configuration);

    // Register application services with DI container
    builder.Services.AddScoped<IApplicationSettingsService, ApplicationSettingsService>();

    // Register ApiTokenService with DI container
    builder.Services.AddScoped<ApiTokenService>();
    builder.Services.AddScoped<PersonalProviderCredentialService>();
    builder.Services.AddScoped<LegacyMapboxMigrationService>();
    builder.Services.AddScoped<PersonalProviderContactGate>();
    builder.Services.AddScoped<IPersonalProviderContactGate>(sp => sp.GetRequiredService<PersonalProviderContactGate>());
    builder.Services.AddScoped<IPersonalProviderStatusReader, PersonalProviderStatusReader>();
    builder.Services.AddScoped<GeoapifyLocationBackfillService>();
    builder.Services.AddScoped<LocationEnrichmentExecutionAuthority>();
    builder.Services.AddScoped<ILocationEnrichmentProgressQuery, LocationEnrichmentProgressQuery>();

    // IRegistrationService as a transient or singleton service
    builder.Services.AddTransient<IRegistrationService, RegistrationService>();

    // Import location data parsing service
    builder.Services.AddSingleton<LocationDataParserFactory>();

    // Import Location Data service
    builder.Services.AddScoped<ILocationImportService, LocationImportService>();

    builder.Services.AddWebLocalization(builder.Configuration);

    // Add controllers with views for MVC routing & ingore JSON property-name case
    builder.Services
        .AddControllersWithViews(options => options.Filters.Add<ApiTokenAdmissionFilter>())
        .AddViewLocalization()
        .AddDataAnnotationsLocalization()
        .AddJsonOptions(o =>
        {
            o.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
            o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
        });

    builder.Services.AddIdentityPresentation();

    // Add MvcFrontendKit for frontend bundling
    builder.Services.AddMvcFrontendKit();


    // Add Swagger generation
    builder.Services.AddSwaggerGen(WayfarerSwaggerConfiguration.Configure);

    // PostGIS POINT JSON converter for JSON serialization
    builder.Services.AddControllers()
        .AddJsonOptions(options => { options.JsonSerializerOptions.Converters.Add(new PointJsonConverter()); });

    // Reverse geocoding Mapbox service
    // Query-string authentication and coordinates must never enter default HTTP diagnostics.
    builder.Services.AddHttpClient<ReverseGeocodingService>(client => client.Timeout = TimeSpan.FromSeconds(15)).RemoveAllLoggers();
    builder.Services.AddHttpClient("LocationEnrichmentProvider",
        client => client.Timeout = LocationEnrichmentExecutionAuthority.ProviderTimeout).RemoveAllLoggers();
    builder.Services.AddHttpClient<GeoapifyVerificationService>(client => client.Timeout = TimeSpan.FromSeconds(15)).RemoveAllLoggers();

    // Tile Cache service — typed HttpClient with OSM-compliant headers.
    // Manual redirects are handled in TileCacheService.SendTileRequestAsync.
    builder.Services.AddHttpClient<TileCacheService>()
        .ConfigureHttpClient((sp, client) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            client.Timeout = TimeSpan.FromSeconds(10);
            TileHttpTransportConfiguration.Configure(client);

            // OSM requires an honest User-Agent identifying the application.
            // See: https://operations.osmfoundation.org/policies/tiles/
            var contactEmail = config.GetSection("Application:ContactEmail").Value
                               ?? "noreply@wayfarer.app";
            if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd(
                    $"Wayfarer/1.0 (contact: {contactEmail})"))
            {
                // "Wayfarer/1.0" is always a valid product token; TryParseAdd cannot fail here.
                client.DefaultRequestHeaders.UserAgent.TryParseAdd("Wayfarer/1.0");
            }

            client.DefaultRequestHeaders.Accept.Add(
                new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("image/png"));
            client.DefaultRequestHeaders.Accept.Add(
                new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("image/*", 0.8));
            client.DefaultRequestHeaders.AcceptLanguage.Add(
                new System.Net.Http.Headers.StringWithQualityHeaderValue("en-US"));
            client.DefaultRequestHeaders.AcceptLanguage.Add(
                new System.Net.Http.Headers.StringWithQualityHeaderValue("en", 0.9));
        })
        // This is a Wayfarer transport safety ceiling only. Provider-profile application
        // concurrency remains authoritative, including for HTTP/2 multiplexing.
        .ConfigurePrimaryHttpMessageHandler(TileHttpTransportConfiguration.CreateHandler);

    // Location service, handles location results per zoom and bounds levels
    builder.Services.AddScoped<LocationService>();

    // Server Send Events Service setup (SSE) used to broadcast messages to clients
    var sseOptions = builder.Configuration.GetSection("Sse").Get<SseOptions>() ?? new SseOptions();
    sseOptions.Validate();
    builder.Services.AddSingleton(sseOptions);
    builder.Services.AddSingleton<SseAdmission>();
    builder.Services.AddSingleton<SseService>();
    builder.Services.AddSingleton<GroupSseDeliveryLease>();

    // User location stats service
    builder.Services.AddScoped<ILocationStatsService, LocationStatsService>();

    // Place visit detection service (auto-visited trip places)
    builder.Services.AddScoped<IPlaceVisitDetectionService, PlaceVisitDetectionService>();

    // Visit backfill service (analyze location history to create visits)
    builder.Services.AddScoped<IVisitBackfillService, VisitBackfillService>();

    // Trip export service (PDF, KML, Google MyMaps KML)
    builder.Services.AddScoped<ITripExportService, TripExportService>();

    builder.Services.AddScoped<IRazorViewRenderer, RazorViewRenderer>();
    builder.Services.AddSingleton<MapSnapshotService>();
    builder.Services.AddExternalRouting(builder.Configuration);
    builder.Services.AddSingleton(TimeProvider.System); builder.Services.AddScoped<LifecycleDependencyConfirmation>(); builder.Services.AddScoped<SegmentAggregateTokenService>(); builder.Services.AddScoped<SegmentRouteClearConfirmation>(); builder.Services.AddScoped<PlaceRegionLifecycleService>(); builder.Services.AddScoped<TripEditorRegionMutationService>(); builder.Services.AddScoped<TripEditorPlaceMutationReader>(); builder.Services.AddScoped<TripEditorPlaceMutationService>(); builder.Services.AddScoped<TripEditorAreaMutationService>(); builder.Services.AddScoped<TripEditorSegmentMutationService>(); builder.Services.AddScoped<TripCloneCoordinator>();

    builder.Services.AddScoped<ITripThumbnailService, TripThumbnailService>();
    builder.Services.AddSingleton<ITripMapThumbnailGenerator, TripMapThumbnailGenerator>();

    builder.Services.AddScoped<ITripImportTagReconciler, TripImportTagReconciler>(); // Trip import services
    builder.Services.AddScoped<ITripImportService, TripImportService>();

    // Groups and invitations
    builder.Services.AddScoped<GroupService>();
    builder.Services.AddScoped<IGroupService>(services => services.GetRequiredService<GroupService>());
    builder.Services.AddScoped<InvitationService>();
    builder.Services.AddScoped<IInvitationService>(services => services.GetRequiredService<InvitationService>());
    builder.Services.AddScoped<IGroupTimelineService, GroupTimelineService>();
    builder.Services.AddScoped<IMobileCurrentUserAccessor, MobileCurrentUserAccessor>();
    builder.Services.AddScoped<ITripTagService, TripTagService>();
    builder.Services.AddSingleton<IUserColorService, UserColorService>();
    builder.Services.AddSingleton<ProfilePhotoStorage>();
    builder.Services.AddScoped<ProfilePhotoService>();
    builder.Services.AddTripPhotos(builder.Configuration);
    builder.Services.AddScoped<ProfilePhotoUpload>();
    builder.Services.AddScoped<ProfilePhotoCleanupJob>();
    builder.Services.AddSingleton<IIconColorProvider, IconColorProvider>();
    builder.Services.Configure<MobileSseOptions>(builder.Configuration.GetSection("MobileSse"));
    builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<MobileSseOptions>>().Value);

    // Proxied image cache service (disk + DB backed, scoped for DbContext access)
    builder.Services.AddSingleton<ImageCacheStorage>();
    builder.Services.AddScoped<IProxiedImageCacheService, ProxiedImageCacheService>();

    // Image proxy service for fetch+optimize+cache pipeline (used by warm-up job)
    // Uses the same DNS-level SSRF protection as TripViewerController's HttpClient.
    builder.Services.AddHttpClient<IImageProxyService, ImageProxyService>(client =>
    {
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            Wayfarer.Util.ImageProxyHelper.ProxyUserAgent);
    })
    // Factory logs expose private origin paths; explicit proxy diagnostics use only cache keys.
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => Wayfarer.Util.ImageOriginTransport.CreateHandler());

    // Cache warm-up job and debounced scheduler
    builder.Services.AddTransient<CacheWarmupJob>();
    builder.Services.AddSingleton<ICacheWarmupScheduler, CacheWarmupScheduler>();

    // Typed HttpClient for TripViewerController with DNS-level SSRF protection.
    // The ConnectCallback resolves DNS and checks all IPs against the private/loopback deny-list
    // before allowing a connection, preventing DNS rebinding attacks.
    builder.Services.AddHttpClient<Wayfarer.Areas.Public.Controllers.TripViewerController>(client =>
    {
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            Wayfarer.Util.ImageProxyHelper.ProxyUserAgent);
    })
    .ConfigurePrimaryHttpMessageHandler(() => Wayfarer.Util.ImageOriginTransport.CreateHandler());

    // Response compression for dynamic content (HTML, JSON, images served by controllers)
    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = true;
        options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
        options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
        options.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes
            .Concat(new[] { "image/svg+xml", "application/json" });
    });
}

// Method to configure middleware components such as error handling and performance monitoring
static void ConfigureMiddleware(WebApplication app)
{
    // Response compression must be early in the pipeline to compress all subsequent responses
    app.UseResponseCompression();

    // Capture the transport peer before forwarded headers alter the connection address.
    app.UseMiddleware<TripDispatchIngressMiddleware>();
    app.UseForwardedHeaders();
    app.UseMiddleware<AppVersionHeaderMiddleware>();

    app.UseMiddleware<RequestIdLoggingMiddleware>(); // Enriches Serilog LogContext with HttpContext.TraceIdentifier
    app.UseMiddleware<PerformanceMonitoringMiddleware>(); // Custom middleware for monitoring performance

    app.UseWebLocalization();

    // Use specific middlewares based on the environment
    if (app.Environment.IsDevelopment())
    {
        // Enable Swagger and Swagger UI in development environment
        app.UseSwagger();
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "Wayfarer API v1");
            c.RoutePrefix = "swagger"; // Access Swagger UI at /swagger
        });

        app.UseMigrationsEndPoint(); // Provides migration management in development

        // Enable custom error pages in development
        // Comment out the line below to see detailed developer exception page
        app.UseExceptionHandler("/Home/Error");

        // Enable status code pages for 404, 403, etc. (must come after UseExceptionHandler)
        app.UseStatusCodePagesWithReExecute("/Error/{0}");
    }
    else
    {
        app.UseExceptionHandler("/Home/Error"); // Global exception handler for production
        app.UseHsts(); // HTTP Strict Transport Security (HSTS) for production

        // Enable status code pages for 404, 403, etc. (must come after UseExceptionHandler)
        app.UseStatusCodePagesWithReExecute("/Error/{0}");
    }

    // Tile Cache Service initialization
    using (var scope = app.Services.CreateScope())
    {
        var tileCacheService = scope.ServiceProvider.GetRequiredService<TileCacheService>();
        tileCacheService.Initialize();
    }

    // Image proxy cache initialization
    using (var scope = app.Services.CreateScope())
    {
        var imageCacheService = scope.ServiceProvider.GetRequiredService<IProxiedImageCacheService>();
        imageCacheService.Initialize();
    }

    // Fixed application ceiling; admin upload policy is applied after endpoint authorization.
    app.UseMiddleware<DynamicRequestSizeMiddleware>();

    // Offline bearer acquisition refuses insecure transport directly, without redirecting the credential.
    app.UseWhen(context => !BrowserResponsePolicyMiddleware.IsOfflineTrip(context), branch => branch.UseHttpsRedirection());

    // Own /thumbs before routing can select a compiled legacy static-asset endpoint.
    app.Services.GetRequiredService<TripThumbnailStorage>().MapStaticFiles(app);

    // Configure routing and authorization; compiled assets retain their existing pipeline.
    app.UseRouting();
    app.UseAuthorization();
    // Accepted managed replay must precede dynamic upload policy and body consumption.
    app.UseMiddleware<ManagedImportMiddleware>();
    app.UseMiddleware<UserFileUploadMiddleware>();
    app.UseStaticFiles();

    // Map static assets (e.g., CSS, JS) to routes
    app.MapStaticAssets();

    // /api/* specific error handling responses.
    app.UseMiddleware<ApiErrorResponseMiddleware>();

    app.MapControllerRoute(
            "default",
            "{controller=Home}/{action=Index}/{id?}")
        .WithStaticAssets(); // Enable static assets on the controller route

    // Map Razor Pages
    app.MapRazorPages().WithStaticAssets();
}

#region Area Configuration

static void ConfigureAreas(WebApplication app)
{
    // Map Area Controller Route for Admin
    app.MapAreaControllerRoute(
            "admin",
            "Admin", // Area name
            "Admin/{controller=Home}/{action=Index}/{id?}")
        .WithStaticAssets(); // Enable static assets

    // Map Area Controller Route for Manager
    app.MapAreaControllerRoute(
            "manager",
            "Manager", // Area name
            "Manager/{controller=Home}/{action=Index}/{id?}")
        .WithStaticAssets(); // Enable static assets

    // Map Area Controller Route for User
    app.MapAreaControllerRoute(
            "user",
            "User", // Area name
            "User/{controller=Home}/{action=Index}/{id?}")
        .WithStaticAssets(); // Enable static assets

    // Map Area Controller Route for API
    app.MapAreaControllerRoute(
        "api",
        "Api", // Area name
        "Api/{controller=Home}/{action=Index}/{id?}");

    // Map Area Controller Route for Public resources
    app.MapAreaControllerRoute(
            "public",
            "Public", // Area name
            "Public/{controller=Home}/{action=Index}/{id?}")
        .WithStaticAssets(); // Enable static assets
}

#endregion Area Configuration

// Method to seed the database with initial roles and the admin user
static async Task SeedDatabase(WebApplication app)
{
    // Create a scope for accessing services
    using var scope = app.Services.CreateScope();
    var services = scope.ServiceProvider;
    var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
    var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

    // Seed roles and admin user
    await ApplicationDbContextSeed.SeedAsync(userManager, roleManager, services);
}

#endregion Methods
