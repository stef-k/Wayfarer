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
        if (await AdmitVisitorPhotosAsync(trip, instance, ct, scope) is not { } admitted) return [];
        return admitted.Photos.Select((photo, index) => new VisitorPhoto(VisitorUrl(admitted.Read, photo),
            index + 1, admitted.Photos.Length)).ToArray();
    }

    /// <summary>Retains the exact local authority behind the admitted URLs for callers that assemble multiple reads.</summary>
    private async Task<(PhotoRead Read, ImmichAccess Access, PhotoAttachment[] Photos)?> AdmitVisitorPhotosAsync(Guid trip, Guid? instance,
        CancellationToken ct, PlanningPhotoScope? scope)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var token = budget.Token;
            var read = await authority.ReadAsync(trip, instance, null, token, scope);
            if (read == null) return null;
            var access = profiles.Access(read.Trip.Owner, read.Profile, read.Policy);
            if (access == null) return null;
            async Task<bool> Visible(PhotoAttachment photo, CancellationToken abort) =>
                (await CheckAsync(read, access, photo, true, abort)).Preview != null;
            var shared = read.Gallery.Photos.Where(photo => photo.Shared).ToArray();
            var visible = await PhotoListingChecks.ConfirmAsync(shared, 4, Visible, admission, access, read.Profile.Rules,
                photo => new(photo.AssetId, photo.Digest), token);
            if (visible.Length == 0) return null;
            // A cover keeps its strict slot comparison for later aggregate checks.
            if (scope?.IsCover == true)
                return await authority.IsCurrentAsync(read, token) ? (read, access, visible) : null;
            var current = await authority.CurrentGalleryAsync(read, token, visible.ToHashSet());
            return current == null ? null : (read, access, current.Photos);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Returns current saved owner state. If authority changed mid-read the client refreshes independently.</summary>
    internal async Task<OwnerPhotoGallery?> OwnerAsync(Guid trip, string owner, CancellationToken ct, PlanningPhotoScope? scope = null)
    {
        var read = await authority.ReadAsync(trip, null, owner, ct, scope);
        if (read == null) return null;
        var items = await CheckOwnerGalleryAsync(read, ct);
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
        if (result.Preview == null || owner == null && PhotoAdmission.VisitorState(read.Trip.IsPublic, photo.Shared, result) != "visible")
            return null;
        var current = owner == null
            ? await authority.IsVisitorAttachmentCurrentAsync(read, photo, ct)
            : await authority.IsCurrentAsync(read, ct);
        return current ? result.Preview.Bytes : null;
    }

    /// <summary>Mobile saved owner uses are independent of visitor sharing, folders and location metadata.</summary>
    internal Task<PhotoAssessment> MobileImageAsync(PhotoRead read, PhotoAttachment use, string size, bool check, CancellationToken ct) =>
        use.ConnectionId == read.Profile.ConnectionId && profiles.Access(read.Trip.Owner, read.Profile, read.Policy) is { } access
            ? admission.MobileAsync(access, use, size, check, ct)
            : Task.FromResult(new PhotoAssessment(PhotoAdmission.Unavailable));

    /// <summary>One independent bounded read per photo. Outages cannot delay or fail the containing Trip shell.</summary>
    private async Task<CheckedPhoto[]> CheckOwnerGalleryAsync(PhotoRead read, CancellationToken ct)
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
                check = await CheckAsync(read, access, photo, false, deadline.Token);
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
        (await AdmitCoverAsync(trip, region, ct))?.Url;

    /// <summary>Holds the exact admitted representation and its local authority until an aggregate is ready to publish.</summary>
    internal async Task<AdmittedCover?> AdmitCoverAsync(Guid trip, Guid? region, CancellationToken ct)
    {
        var scope = new PlanningPhotoScope(region.HasValue ? "region-cover" : "trip-cover", region ?? trip);
        var result = await AdmitVisitorPhotosAsync(trip, null, ct, scope);
        return result is { } admitted && admitted.Photos.SingleOrDefault() is { } cover
            ? new(VisitorUrl(admitted.Read, cover), admitted.Read, admitted.Access, new(cover.AssetId, cover.Digest)) : null;
    }

    /// <summary>Reserves a separate bounded refresh after all original cover lookups, even when only one cover qualified.</summary>
    internal async Task<T[]> RefreshCoversAsync<T>(IReadOnlyList<T> pending, Func<T, AdmittedCover> select, CancellationToken ct)
    {
        using var provider = CancellationTokenSource.CreateLinkedTokenSource(ct);
        provider.CancelAfter(TimeSpan.FromSeconds(8));
        using var representation = CancellationTokenSource.CreateLinkedTokenSource(provider.Token);
        representation.CancelAfter(TimeSpan.FromSeconds(6));
        return await PhotoListingChecks.RefreshAsync(pending, (item, token) =>
        {
            var cover = select(item);
            return admission.SamePreviewAsync(cover.Access, cover.Evidence, token);
        }, (item, token) =>
        {
            var cover = select(item);
            return admission.PublicMetadataAsync(cover.Access, cover.Read.Profile.Rules, cover.Evidence, token);
        }, representation.Token, provider.Token, ct);
    }

    /// <summary>Rechecks saved local authority without another provider request.</summary>
    internal Task<bool> IsCoverCurrentAsync(AdmittedCover cover, CancellationToken ct) => authority.IsCurrentAsync(cover.Read, ct);

    /// <summary>Only the exact Wayfarer use identifier appears in the visitor URL.</summary>
    private static string VisitorUrl(PhotoRead read, PhotoAttachment photo) => $"{read.Route}image/{photo.Id:D}";

    /// <summary>Internal admission results in saved order.</summary>
    private sealed record CheckedPhoto(PhotoAttachment Photo, PhotoAssessment Check, bool HasPreview);
}

/// <summary>Internal provider and local admission proof for one exact cover use, never a response model.</summary>
internal sealed record AdmittedCover(string Url, PhotoRead Read, ImmichAccess Access, ListingEvidence Evidence);

/// <summary>Only admitted positions and Wayfarer URLs are serialized to visitors.</summary>
internal sealed record VisitorPhoto(string Url, int Position, int Count);

/// <summary>Owner choice and visitor check are intentionally separate.</summary>
internal sealed record OwnerPhoto(Guid Id, bool Shared, string Availability, string VisitorState, string? Url);

/// <summary>The owner's gallery revision and private settings controls.</summary>
internal sealed record OwnerPhotoGallery(Guid Instance, Guid Revision, Guid ProfileRevision, bool Enabled, bool Connected,
    PhotoFolderRules FolderRules, OwnerPhoto[] Photos, string? CoverUrl, bool HasPin, NearbyLimits Nearby, Guid? CoverVersion);
