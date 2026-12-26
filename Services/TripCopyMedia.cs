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

    /// <summary>Keep live-image decoding and also recognize an escaped slash inside a single MVC parameter.</summary>
    private static bool PhotoRoute(Uri uri)
    {
        var path = uri.AbsolutePath;
        return MatchesPhotoPath(Uri.UnescapeDataString(path))
            || path.Contains("%2F", StringComparison.OrdinalIgnoreCase)
                && MatchesPhotoPath(uri.GetComponents(UriComponents.Path, UriFormat.SafeUnescaped));
    }

    /// <summary>Any deployment prefix is possible, but the remaining path must be a complete photo endpoint.</summary>
    private static bool MatchesPhotoPath(string value)
    {
        var path = value.ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var start = 0; start < path.Length; start++)
        {
            var route = path.AsSpan(start);
            if (ImageProxyHelper.IsLiveTripPhotoPath(route) || PhotoOperation(route)) return true;
        }
        return false;
    }

    /// <summary>Match gallery and owner routes plus the N-format versions accepted by ProfilePhotoReadsController.</summary>
    private static bool PhotoOperation(ReadOnlySpan<string> route) => route switch
    {
        ["trip-photos", "settings", "connect" or "disconnect" or "rules"] => true,
        ["trip-photos", var trip, .. var operation] => Guid.TryParse(trip, out _) && TripPhotoOperation(operation),
        ["visit-photos", "visitor", var trip] => Guid.TryParse(trip, out _),
        ["visit-photos", "owner", "visit" or "trip" or "suggested", var id] => Guid.TryParse(id, out _),
        ["visit-photos", "owner", "preview" or "status"] => true,
        ["timeline-photos", "visitor", var location] => int.TryParse(location, out _),
        ["timeline-photos", "owner", "stop", var location] => int.TryParse(location, out _),
        ["timeline-photos", "owner", "day" or "visibility"] => true,
        ["visit-photos" or "timeline-photos", "owner",
            "settings" or "catalog" or "placement" or "review" or "prepare" or "save" or "receipt"] => true,
        ["api", "mobile", "photos", "v1"] or ["api", "mobile", "photos", "v1", "list"] => true,
        ["api", "profile-photo", "me"] => true,
        ["api", "profile-photo", "me", var version] => Guid.TryParseExact(version, "N", out _),
        ["public", "trips", var trip, "owner-photo", var version] =>
            Guid.TryParse(trip, out _) && Guid.TryParseExact(version, "N", out _),
        ["api", "groups", var group, "members", _, "photo", var version] =>
            Guid.TryParse(group, out _) && Guid.TryParseExact(version, "N", out _),
        ["api", "mobile", "groups", var group, "members", _, "photo", var version] =>
            Guid.TryParse(group, out _) && Guid.TryParseExact(version, "N", out _),
        _ => false
    };

    /// <summary>Trip galleries and scoped planning targets have distinct discovery and editing routes.</summary>
    private static bool TripPhotoOperation(ReadOnlySpan<string> operation) => operation switch
    {
        ["owner" or "cover" or "picker" or "picker-image" or "rule-preview" or "prepare" or "save" or "receipt"] => true,
        ["visitor", var instance] => Guid.TryParse(instance, out _),
        ["planning", "place", var place, "nearby"] => Guid.TryParse(place, out _),
        ["planning", _, var target, "owner" or "visitor" or "picker" or "picker-image" or "prepare" or "save" or "receipt"]
            => Guid.TryParse(target, out _),
        _ => false
    };
}
