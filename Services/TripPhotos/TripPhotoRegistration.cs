using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Registers photo services independently of existing Trip composition and interchange.</summary>
internal static class TripPhotoRegistration
{
    /// <summary>Installation settings are reloadable and never bound to browser-supplied values.</summary>
    internal static void AddTripPhotos(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<TripPhotoOptions>(configuration.GetSection("TripPhotos"));
        services.AddSingleton<PhotoOutboundPolicy>();
        services.AddSingleton<ImmichTransport>();
        services.AddSingleton<ImmichMediaProvider>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<TimelinePhotoScans>();
        services.AddSingleton<TimelinePhotoTokens>();
        services.AddScoped<TimelinePhotoStore>();
        services.AddScoped<TimelinePhotoAuthorityReader>();
        services.AddScoped<TimelinePhotoDiscovery>();
        services.AddScoped<TimelinePhotoOwner>();
        services.AddScoped<TimelinePhotoReviewer>();
        services.AddScoped<TimelinePhotoMutations>();
        services.AddScoped<TimelinePhotoVisitor>();
        services.AddScoped<TripPhotoStore>();
        services.AddScoped<PhotoReadAuthority>();
        services.AddScoped<PhotoAdmission>();
        services.AddScoped(sp => new PhotoProfileService(sp.GetRequiredService<TripPhotoStore>(),
            sp.GetRequiredService<PhotoOutboundPolicy>(), sp.GetRequiredService<ImmichMediaProvider>(),
            sp.GetRequiredService<IDataProtectionProvider>()));
        services.AddScoped(sp => new TripPhotoProjection(sp.GetRequiredService<PhotoReadAuthority>(),
            sp.GetRequiredService<PhotoProfileService>(), sp.GetRequiredService<PhotoAdmission>()));
        services.AddScoped(sp => new TripPhotoPicker(sp.GetRequiredService<PhotoReadAuthority>(),
            sp.GetRequiredService<PhotoProfileService>(), sp.GetRequiredService<ImmichMediaProvider>(),
            sp.GetRequiredService<PhotoAdmission>(), sp.GetRequiredService<IDataProtectionProvider>(),
            sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>()));
        services.AddScoped(sp => new TripPhotoMutations(sp.GetRequiredService<TripPhotoStore>(),
            sp.GetRequiredService<PhotoReadAuthority>(), sp.GetRequiredService<PhotoOutboundPolicy>(),
            sp.GetRequiredService<PhotoProfileService>(), sp.GetRequiredService<TripPhotoPicker>(),
            sp.GetRequiredService<PhotoAdmission>(), sp.GetRequiredService<IDataProtectionProvider>()));
    }
}
