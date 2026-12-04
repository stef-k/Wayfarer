using Microsoft.EntityFrameworkCore;
using Wayfarer.Models.Dtos;
using Wayfarer.Services.TripPhotos;
using Wayfarer.Util;

namespace Wayfarer.Areas.Api.Controllers;

public partial class TripsController
{
    /// <summary>Legacy live photo links are not authored covers for visitors, even when still stored for the owner.</summary>
    private static string? PublicAuthoredCover(string? url) => ImageProxyHelper.IsLiveTripPhoto(url) ? null : url;

    /// <summary>In detail responses, admit the Trip cover first, then each independent Region cover.</summary>
    private static IEnumerable<LiveCoverSlot> TripCoverSlots(ApiTripDto trip)
    {
        yield return new(trip.Id, null, trip.CoverImageUrl, url => trip.LiveCoverPreviewUrl = url);
        foreach (var region in trip.Regions ?? [])
            yield return new(trip.Id, region.Id, region.CoverImageUrl, url => region.LiveCoverPreviewUrl = url);
    }

    /// <summary>Attaches only current live covers after the response's last provider wait.</summary>
    private async Task ProjectLiveCoversAsync(IEnumerable<LiveCoverSlot> slots, CancellationToken token)
    {
        if (CoverPhotos() is not { } photos) return;
        var pending = new List<(AdmittedCover Cover, Action<string> Publish)>();
        using var providerBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        providerBudget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            foreach (var slot in slots)
            {
                providerBudget.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(slot.AuthoredUrl) &&
                    await photos.AdmitCoverAsync(slot.Trip, slot.Region, providerBudget.Token) is { } cover)
                    pending.Add((cover, slot.Publish));
            }
        }
        catch (OperationCanceledException) when (providerBudget.IsCancellationRequested && !token.IsCancellationRequested) { }

        if (pending.Count == 0) return;
        var refreshed = await photos.RefreshCoversAsync(pending, item => item.Cover, token);
        // All provider I/O has finished. Recheck local authority before assigning each slot.
        using var localBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
        localBudget.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            foreach (var (cover, publish) in refreshed)
            {
                if (!await photos.IsCoverCurrentAsync(cover, localBudget.Token)) continue;
                publish(cover.Url);
                Response.Headers.CacheControl = "no-store";
            }
        }
        catch (OperationCanceledException) when (localBudget.IsCancellationRequested && !token.IsCancellationRequested) { }
    }

    /// <summary>The protected photo store is available only on the relational application path.</summary>
    private TripPhotoProjection? CoverPhotos() => _dbContext.Database.IsNpgsql()
        ? HttpContext.RequestServices?.GetService<TripPhotoProjection>() : null;

    /// <summary>An authored URL takes priority. A deferred writer cannot expose a candidate before finalization.</summary>
    private sealed record LiveCoverSlot(Guid Trip, Guid? Region, string? AuthoredUrl, Action<string> Publish);
}
