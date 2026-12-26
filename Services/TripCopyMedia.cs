using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.WebUtilities;
using Wayfarer.Models;
using Wayfarer.Util;

namespace Wayfarer.Services;

/// <summary>Foreign references without transferable media permission are omitted, with explicit caller feedback.</summary>
internal static class TripCopyMedia
{
    /// <summary>Does not equate a sanitized/proxied URL with permission to copy or rehost it.</summary>
    internal static bool OmitUnqualified(Trip trip)
    {
        var omitted = trip.CoverImageUrl != null;
        trip.CoverImageUrl = null;
        foreach (var region in trip.Regions)
        {
            omitted |= region.CoverImageUrl != null;
            region.CoverImageUrl = null;
        }
        foreach (var target in NativeTripGraph.Targets(trip))
        {
            var notes = target.Target switch
            {
                Trip t => t.Notes, Region t => t.Notes, Place t => t.Notes,
                Area t => t.Notes, Segment t => t.Notes, _ => null
            };
            if (notes == null) continue;
            var document = new HtmlParser().ParseDocument(notes);
            var images = document.QuerySelectorAll("img").ToArray();
            if (images.Length == 0) continue;
            omitted = true;
            foreach (var image in images) image.Remove();
            var safe = document.Body!.InnerHtml;
            switch (target.Target)
            {
                case Trip t: t.Notes = safe; break;
                case Region t: t.Notes = safe; break;
                case Place t: t.Notes = safe; break;
                case Area t: t.Notes = safe; break;
                case Segment t: t.Notes = safe; break;
            }
        }
        return omitted;
    }

    private static readonly Uri RelativeBase = new("https://wayfarer.invalid/");

    /// <summary>Report authored omissions independently of the presence or visibility of live photos.</summary>
    internal static bool AuthoredCover(string? value) => !string.IsNullOrWhiteSpace(value)
        && Uri.TryCreate(RelativeBase, RichNotes.CanonicalImageSource(value), out var uri) && !PhotoRoute(uri);

    /// <summary>Consume already normalized public notes. Keep safe text even when its link cannot transfer.</summary>
    internal static string? OfflineNotes(string? notes, ref bool omitted)
    {
        if (string.IsNullOrEmpty(notes) || !notes.Contains('<')) return notes;
        var body = new HtmlParser().ParseDocument(notes).Body!;
        foreach (var image in body.QuerySelectorAll("img"))
        {
            omitted |= AuthoredCover(image.GetAttribute("src"));
            image.Remove();
        }
        foreach (var link in body.QuerySelectorAll("a"))
        {
            if (string.IsNullOrWhiteSpace(link.TextContent) || RestrictedLink(link.GetAttribute("href")))
                link.Replace(link.ChildNodes.ToArray());
        }
        return body.InnerHtml;
    }

    /// <summary>Never retain credential-bearing service links or links to personal photo endpoints.</summary>
    internal static bool RestrictedLink(string? value)
    {
        if (value == null) return false;
        if (!Uri.TryCreate(RelativeBase, value, out var uri)) return true;
        if (uri.Scheme is "mailto" or "tel") return false;
        if (uri.UserInfo.Length != 0 || PhotoRoute(uri)
            || uri.AbsolutePath.EndsWith("/Public/ProxyImage", StringComparison.OrdinalIgnoreCase)) return true;
        return QueryHelpers.ParseQuery(uri.Query).Keys.Any(key => key.ToLowerInvariant() is
            "token" or "access_token" or "key" or "apikey" or "api_key" or "password" or "authorization" or "signature");
    }

    /// <summary>Also recognize prefixed deployments and non-image owner endpoints in authored links.</summary>
    private static bool PhotoRoute(Uri uri)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath).ToLowerInvariant() + "/";
        return ImageProxyHelper.IsLiveTripPhoto(uri) || path.Contains("/trip-photos/")
            || path.Contains("/visit-photos/") || path.Contains("/timeline-photos/")
            || path.Contains("/api/mobile/photos/") || path.Contains("/api/profile-photo/")
            || path.Contains("/owner-photo/") || path.Contains("/members/") && path.Contains("/photo/");
    }
}
