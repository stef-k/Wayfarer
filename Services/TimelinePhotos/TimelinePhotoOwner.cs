using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services.TimelinePhotos;

/// <summary>Private Web reads and preferences. Current placement does not depend on the provider being online.</summary>
internal sealed class TimelinePhotoOwner(TimelinePhotoStore store, TripPhotoStore photos, TimelinePhotoAuthorityReader authority,
    TimelinePhotoTokens tokens, TimelinePhotoScans scans, ImmichMediaProvider provider, PhotoAdmission admission,
    TimelinePhotoVisitor visitor)
{
    /// <summary>Combined installation availability and effective matching settings.</summary>
    internal async Task<object> SettingsAsync(string owner, CancellationToken ct)
    {
        var initial = await authority.ReadAsync(owner, ct);
        return new { initial.Settings, Limits = initial.Policy.Options.TimelineSettings,
            Available = initial.Policy.Options.Enabled, Connected = initial.Access != null };
    }

    /// <summary>Preference changes compare the installed and persisted bounds, then cancel local in-flight discovery.</summary>
    internal async Task<bool> SaveSettingsAsync(string owner, TimelinePhotoSettings settings, CancellationToken ct)
    {
        await using var tx = await photos.BeginAsync(ct);
        if (!await photos.FenceAsync(owner, ct)) return false;
        var initial = await authority.ReadAsync(owner, ct);
        if (!initial.Policy.Options.Enabled || initial.Settings.Revision != settings.Revision ||
            settings != initial.Policy.Options.TimelineSettings.Apply(settings)) return false;
        await store.SaveSettingsAsync(owner, settings with { Revision = Guid.NewGuid() }, ct);
        await tx.CommitAsync(ct);
        scans.Cancel(owner);
        return true;
    }

    /// <summary>Private detail does not wait on Immich. Saved choice and its later visibility check are separate.</summary>
    internal async Task<object?> AtAsync(string owner, int id, CancellationToken ct)
    {
        var stop = await store.StopAsync(owner, id, false, ct);
        if (stop == null) return null;
        var initial = await authority.ReadAsync(owner, ct);
        var uses = await store.AtAsync(owner, id, false, ct);
        var added = uses.Select(use => new
        {
            use.Label, Shared = use.PublicId.HasValue,
            Handle = tokens.Write("existing", new TimelinePhotoExisting(new(owner, use.Connection, use.Asset),
                id, stop.Lifetime, stop.Version, use.Revision)),
            Preview = initial.Profile.ConnectionId == use.Connection
                ? tokens.Write("handle", initial.Handle(use.Asset) with { Digest = use.Digest }) : null
        });
        return new { Stop = stop, Connected = initial.Access != null, Added = added };
    }

    /// <summary>Allows a separate inspection without changing the saved sharing choice.</summary>
    internal async Task<object?> VisibilityAsync(string owner, string? opaque, CancellationToken ct)
    {
        var handle = tokens.Read<TimelinePhotoExisting>("existing", opaque);
        if (handle == null || handle.Key.Owner != owner) return null;
        var use = await store.PlacementAsync(owner, handle.Key.Connection, handle.Key.Asset, ct);
        if (use.Location != handle.Location || use.Revision != handle.Use) return null;
        var status = await visitor.StatusAsync(owner, handle.Location, use, ct);
        return new { State = status.Preview == null ? status.State : "visible",
            Url = status.Preview != null && use.PublicId is { } id ? TimelinePhotoVisitor.Url(handle.Location, id) : null };
    }

    /// <summary>Manual browser includes owned images without matching metadata.</summary>
    internal async Task<object?> CatalogAsync(string owner, int page, CancellationToken ct)
    {
        var initial = await authority.ReadAsync(owner, ct);
        if (initial.Access == null) return null;
        var catalog = await provider.PhotosAsync(initial.Access, null, page, ct);
        if (!await authority.IsCurrentAsync(initial, ct)) return null;
        return new { catalog.More, Items = catalog.Items.Select(asset => new
            { Label = asset.Name, Handle = tokens.Write("handle", initial.Handle(asset.Id) with { Catalog = true }) }) };
    }

    /// <summary>Checks ownership and exact bytes, and offers a selection grant only for this derivative.</summary>
    internal async Task<(byte[] Bytes, string Selection)?> PreviewAsync(string owner, string? opaque, CancellationToken ct)
    {
        var handle = tokens.Read<TimelinePhotoHandle>("handle", opaque);
        var initial = await authority.ReadAsync(owner, ct);
        if (handle == null || !initial.Admits(handle)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var result = await admission.CheckAsync(initial.Access, handle.Asset, handle.Digest, initial.Profile.Rules,
                false, budget.Token, handle.Facts);
            if (result.Preview == null || !await authority.IsCurrentAsync(initial, budget.Token)) return null;
            return (result.Preview.Bytes, tokens.Write("selection", handle with
            { Digest = result.Preview.Digest, Label = result.Label }));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Reads placement for the recovered asset, independently of the original outcome and current draft.</summary>
    internal async Task<object?> PlacementAsync(string owner, string? opaque, CancellationToken ct)
    {
        var key = tokens.Read<TimelinePhotoAssetKey>("asset", opaque);
        if (key == null || key.Owner != owner) return null;
        var profile = await photos.ProfileAsync(owner, ct);
        if (profile.ConnectionId != key.Connection) return null;
        var use = await store.PlacementAsync(owner, key.Connection, key.Asset, ct);
        if (use.Location is not int id) return new { State = "not-attached" };
        var location = await store.StopAsync(owner, id, false, ct);
        return location == null ? null : new { State = "attached", Location = location, use.Revision,
            Handle = tokens.Write("existing", new TimelinePhotoExisting(key, id, location.Lifetime, location.Version, use.Revision)) };
    }
}
