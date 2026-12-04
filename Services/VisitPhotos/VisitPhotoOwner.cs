using Wayfarer.Services.TimelinePhotos;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.VisitPhotos;

/// <summary>Owner grants for exact placement and preview, with optional binding to a suggested Visit.</summary>
internal sealed record JournalAsset(string Owner, Guid Connection, Guid Asset);
internal sealed record JournalExisting(JournalAsset Key, Guid Visit, Guid Lifetime, Guid Version, Guid Use);
internal sealed record JournalMedia(TimelinePhotoHandle Media, Guid? Visit = null, Guid? Lifetime = null, Guid? Version = null, Guid? Origin = null, Guid? OriginVersion = null);
internal sealed record JournalAlbum(string Owner, Guid Profile, long Policy, Guid Album, DateTimeOffset Expires);

/// <summary>Private Visit reads, manual browsing and owner matching controls.</summary>
internal sealed class VisitPhotoOwner(VisitPhotoStore store, TripPhotoStore photos, VisitPhotoAuthority authority,
    VisitPhotoTokens tokens, ImmichMediaProvider provider, PhotoAdmission admission, VisitPhotoVisitor visitor)
{
    internal async Task<object?> AtAsync(string owner, Guid id, CancellationToken ct)
    {
        if (await store.VisitAsync(owner, id, false, ct) is not { } visit) return null;
        var initial = await authority.ReadAsync(owner, ct);
        var uses = await store.AtAsync(owner, id, ct);
        return new { Visit = visit, initial.Settings, Limits = initial.Policy.Options.TimelineSettings,
            Available = initial.Policy.Options.Enabled, Connected = initial.Access != null,
            Added = uses.Select(use => Added(initial, visit, use)) };
    }

    /// <summary>Returns the current settings separately from any recovered switch receipt.</summary>
    internal async Task<object?> SwitchesAsync(string owner, Guid id, bool bulk, CancellationToken ct)
    {
        if (await store.TripAsync(id, false, ct) is not { } trip || trip.Owner != owner) return null;
        if (!bulk || trip.Activated || !trip.Public) return new { Trip = trip };
        var initial = await authority.ReadAsync(owner, ct);
        var uses = await store.ForTripAsync(owner, id, trip.Instance, false, null, ct);
        var entries = new List<object>();
        foreach (var group in uses.GroupBy(use => use.Visit))
        {
            if (group.Key is not { } visitId || await store.VisitAsync(owner, visitId, false, ct) is not { } visit ||
                !await store.IsLinkedAsync(trip, visit, false, ct)) continue;
            entries.AddRange(group.Select(use => new { Visit = visit, Photo = Added(initial, visit, use) }));
        }
        return new { Trip = trip, Bulk = entries };
    }

    /// <summary>Preference changes do not modify any placement or visibility choice.</summary>
    internal async Task<bool> SaveSettingsAsync(string owner, TimelinePhotoSettings settings, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(owner, ct)) return false;
        var initial = await authority.ReadAsync(owner, ct);
        if (!initial.Policy.Options.Enabled || initial.Settings.Revision != settings.Revision ||
            settings != initial.Policy.Options.TimelineSettings.Apply(settings)) return false;
        await store.SaveSettingsAsync(owner, settings with { Revision = Guid.NewGuid() }, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Both manual catalog modes can supply images without indexed GPS or time.</summary>
    internal async Task<object?> CatalogAsync(string owner, string mode, int page, string? reference, CancellationToken ct)
    {
        var initial = await authority.ReadAsync(owner, ct);
        if (initial.Access == null) return null;
        if (mode == "albums")
        {
            var albums = await provider.AlbumsAsync(initial.Access, page, ct);
            if (!await authority.IsCurrentAsync(initial, ct)) return null;
            return new { albums.More, Items = albums.Items.Select(album => new
            {
                Label = album.Name, Handle = tokens.Write("album", new JournalAlbum(owner, initial.Profile.Revision,
                    initial.Policy.Revision, album.Id, DateTimeOffset.UtcNow.AddMinutes(15)))
            }) };
        }
        Guid? id = null;
        if (mode == "album")
        {
            var album = tokens.Read<JournalAlbum>("album", reference);
            if (album == null || album.Owner != owner || album.Profile != initial.Profile.Revision ||
                album.Policy != initial.Policy.Revision || album.Expires <= DateTimeOffset.UtcNow) return null;
            id = album.Album;
        }
        var result = await provider.PhotosAsync(initial.Access, id, page, ct);
        if (!await authority.IsCurrentAsync(initial, ct)) return null;
        return new { result.More, Items = result.Items.Select(asset => new
            { Label = asset.Name, Handle = tokens.Write("media", new JournalMedia(initial.Handle(asset.Id))) }) };
    }

    /// <summary>Returns the sanitized derivative and a selection grant for its exact digest.</summary>
    internal async Task<(byte[] Bytes, string Selection)?> PreviewAsync(string owner, string? opaque, CancellationToken ct)
    {
        var choice = tokens.Read<JournalMedia>("media", opaque);
        var initial = await authority.ReadAsync(owner, ct);
        if (choice == null || !initial.Admits(choice.Media)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var media = choice.Media;
            var result = await admission.CheckAsync(initial.Access, media.Asset, media.Digest, initial.Profile.Rules,
                false, budget.Token, media.Facts);
            if (result.Preview == null || !await authority.IsCurrentAsync(initial, budget.Token)) return null;
            return (result.Preview.Bytes, tokens.Write("selected", choice with
            { Media = media with { Digest = result.Preview.Digest, Label = result.Label } }));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Current placement after receipt recovery, without replay or provider access.</summary>
    internal async Task<object?> PlacementAsync(string owner, string? opaque, CancellationToken ct)
    {
        var key = tokens.Read<JournalAsset>("asset", opaque);
        if (key == null || key.Owner != owner || (await photos.ProfileAsync(owner, ct)).ConnectionId != key.Connection)
            return null;
        var use = await store.UseAsync(owner, key.Connection, key.Asset, ct);
        if (use.Visit is not { } id) return new { State = "not-attached" };
        var visit = await store.VisitAsync(owner, id, false, ct);
        return visit == null ? null : new { State = "attached", Visit = visit, Included = use.PublicId.HasValue, use.KeepPrivate };
    }

    /// <summary>Never treats the saved checkbox as proof of effective visibility.</summary>
    internal async Task<object?> StatusAsync(string owner, string? opaque, CancellationToken ct)
    {
        var existing = tokens.Read<JournalExisting>("existing", opaque);
        if (existing == null || existing.Key.Owner != owner ||
            await store.VisitAsync(owner, existing.Visit, false, ct) is not { } visit ||
            visit.Lifetime != existing.Lifetime || visit.Version != existing.Version) return null;
        var use = await store.UseAsync(owner, existing.Key.Connection, existing.Key.Asset, ct);
        return use.Visit == visit.Id && use.Revision == existing.Use
            ? await visitor.StatusAsync(owner, visit, use, ct) : null;
    }

    private object Added(TimelinePhotoAuthority initial, JournalVisit visit, JournalUse use) => new
    {
        use.Label, Included = use.PublicId.HasValue, use.KeepPrivate,
        Handle = tokens.Write("existing", new JournalExisting(new(initial.Owner, use.Connection, use.Asset),
            visit.Id, visit.Lifetime, visit.Version, use.Revision)),
        Preview = initial.Profile.ConnectionId == use.Connection ? tokens.Write("media",
            new JournalMedia(initial.Handle(use.Asset) with { Digest = use.Digest })) : null,
        DelayChoice = use.DelayApproval.HasValue, AreaChoice = use.AreaApproval.HasValue
    };
}
