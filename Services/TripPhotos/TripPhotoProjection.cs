namespace Wayfarer.Services.TripPhotos;

/// <summary>Owner and visitor projections share admission but never share serialization models.</summary>
public sealed class TripPhotoProjection
{
    private readonly PhotoReadAuthority authority;
    private readonly PhotoProfileService profiles;
    private readonly PhotoAdmission admission;

    internal TripPhotoProjection(PhotoReadAuthority authority, PhotoProfileService profiles, PhotoAdmission admission)
    {
        this.authority = authority;
        this.profiles = profiles;
        this.admission = admission;
    }

    /// <summary>Revalidates the ordered batch after provider I/O. Visitor failures yield an empty projection.</summary>
    internal async Task<VisitorPhoto[]> VisitorAsync(Guid trip, Guid? instance, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var read = await authority.ReadAsync(trip, instance, null, ct, scope);
        if (read == null || !read.Gallery.Photos.Any(photo => photo.Shared)) return [];
        var items = await CheckGalleryAsync(read, true, ct);
        if (!await authority.IsCurrentAsync(read, ct)) return [];
        var visible = items.Where(row => PhotoAdmission.VisitorState(read.Trip.IsPublic,
            row.Photo.Shared, row.Check) == "visible").Select(row => row.Photo.Id).ToArray();
        return visible.Select((id, index) => new VisitorPhoto($"{read.Route}image/{id:D}", index + 1, visible.Length)).ToArray();
    }

    /// <summary>Returns current saved owner state. If authority changed mid-read the client refreshes independently.</summary>
    internal async Task<OwnerPhotoGallery?> OwnerAsync(Guid trip, string owner, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var read = await authority.ReadAsync(trip, null, owner, ct, scope);
        if (read == null) return null;
        var items = await CheckGalleryAsync(read, false, ct);
        if (!await authority.IsCurrentAsync(read, ct)) return null;
        return new(read.Instance, read.Gallery.Revision, read.Profile.Revision, read.Policy.Options.Enabled,
            read.Profile.Endpoint != null, read.Profile.Rules, items.Select(row => new OwnerPhoto(row.Photo.Id,
                row.Photo.Shared, row.Check.State, PhotoAdmission.VisitorState(read.Trip.IsPublic, row.Photo.Shared, row.Check),
                row.HasPreview ? $"{read.Route}owner-image/{row.Photo.Id:D}" : null)).ToArray(), read.Target?.CoverUrl,
            read.Target?.Latitude != null && read.Target.Longitude != null, read.Policy.Options.NearbySettings, read.Target?.CoverVersion);
    }

    /// <summary>No cache, range or conditional result bypasses admission of the URL's exact attachment.</summary>
    internal async Task<byte[]?> ImageAsync(Guid trip, Guid attachment, string? owner, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var read = await authority.ReadAsync(trip, null, owner, ct, scope);
        var photo = read?.Gallery.Photos.SingleOrDefault(item => item.Id == attachment);
        if (read == null || photo == null || owner == null && !photo.Shared) return null;
        var result = await CheckAsync(read, profiles.Access(read.Trip.Owner, read.Profile, read.Policy), photo, owner == null, ct);
        if (result.Preview == null || owner == null && PhotoAdmission.VisitorState(read.Trip.IsPublic, photo.Shared, result) != "visible" ||
            !await authority.IsCurrentAsync(read, ct)) return null;
        return result.Preview.Bytes;
    }

    /// <summary>One independent bounded read per photo. Outages cannot delay or fail the containing Trip shell.</summary>
    private async Task<CheckedPhoto[]> CheckGalleryAsync(PhotoRead read, bool visitor, CancellationToken ct)
    {
        var photos = read.Gallery.Photos;
        var result = new CheckedPhoto[photos.Length];
        var access = profiles.Access(read.Trip.Owner, read.Profile, read.Policy);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        await Parallel.ForEachAsync(Enumerable.Range(0, photos.Length), new ParallelOptions
        {
            MaxDegreeOfParallelism = 4,
            CancellationToken = ct
        }, async (index, _) =>
        {
            var photo = photos[index];
            PhotoAssessment check;
            try
            {
                check = visitor && !photo.Shared ? new(PhotoAdmission.Unavailable) :
                    await CheckAsync(read, access, photo, visitor, deadline.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { check = new(PhotoAdmission.Unavailable); }
            // The listing only retains whether the checked derivative is available, not its bytes.
            result[index] = new(photo, check with { Preview = null }, check.Preview != null);
        });
        return result;
    }

    /// <summary>Old connection IDs never resolve against a replacement provider or account.</summary>
    private Task<PhotoAssessment> CheckAsync(PhotoRead read, ImmichAccess? access, PhotoAttachment photo, bool visitor,
        CancellationToken ct) => admission.CheckAsync(photo.ConnectionId == read.Profile.ConnectionId ? access : null,
        photo.AssetId, photo.Digest, read.Profile.Rules, visitor, ct);

    /// <summary>Dedicated live cover slot. No public response substitutes an owner preview.</summary>
    internal async Task<string?> CoverAsync(Guid trip, Guid? region, CancellationToken ct) =>
        (await VisitorAsync(trip, null, ct, new PlanningPhotoScope(region.HasValue ? "region-cover" : "trip-cover",
            region ?? trip))).SingleOrDefault()?.Url;

    /// <summary>Internal admission results in saved order.</summary>
    private sealed record CheckedPhoto(PhotoAttachment Photo, PhotoAssessment Check, bool HasPreview);
}

/// <summary>Only admitted positions and Wayfarer URLs are serialized to visitors.</summary>
internal sealed record VisitorPhoto(string Url, int Position, int Count);

/// <summary>Owner choice and visitor check are intentionally separate.</summary>
internal sealed record OwnerPhoto(Guid Id, bool Shared, string Availability, string VisitorState, string? Url);

/// <summary>The owner's gallery revision and private settings controls.</summary>
internal sealed record OwnerPhotoGallery(Guid Instance, Guid Revision, Guid ProfileRevision, bool Enabled, bool Connected,
    PhotoFolderRules FolderRules, OwnerPhoto[] Photos, string? CoverUrl, bool HasPin, NearbyLimits Nearby, Guid? CoverVersion);
