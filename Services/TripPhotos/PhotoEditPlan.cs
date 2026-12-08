namespace Wayfarer.Services.TripPhotos;

/// <summary>A pure planned edit, published only after receipt, Trip and revision checks.</summary>
internal sealed record PhotoEditPlan(PhotoAttachment[]? Photos, Guid[] Changed, string? Reason = null,
    bool ProviderDependent = false, bool ChangesCover = false, string? CoverUrl = null, PhotoSelectionFailure[]? SelectionFailures = null)
{
    /// <summary>Refused plans have no persistent gallery effect.</summary>
    internal static PhotoEditPlan Refused(string reason, PhotoSelectionFailure[]? selectionFailures = null) =>
        new(null, [], reason, ProviderDependent: selectionFailures != null, SelectionFailures: selectionFailures);

    /// <summary>Order edits must be a complete permutation of the exact reviewed gallery.</summary>
    internal static PhotoEditPlan Order(PhotoAttachment[] current, Guid[] order)
    {
        var byId = current.ToDictionary(photo => photo.Id);
        if (order.Length != current.Length || order.Distinct().Count() != current.Length ||
            !order.All(byId.ContainsKey)) return Refused("gallery-changed");
        return new(order.Select(id => byId[id]).ToArray(),
            current.Select(photo => photo.Id).SequenceEqual(order) ? [] : order);
    }

    /// <summary>Same digest deduplicates. Different digest creates a new, owner-only attachment at the selected position.</summary>
    internal static PhotoEditPlan Add(PhotoAttachment[] current, PickerBinding[] selected, Guid connection)
    {
        var next = current.ToList();
        var changed = new List<Guid>();
        foreach (var binding in selected)
        {
            var prior = next.SingleOrDefault(photo => photo.ConnectionId == connection && photo.AssetId == binding.Id);
            if (prior != null && prior.Digest == binding.Digest) continue;
            if (prior != null) next.Remove(prior);
            var id = Guid.NewGuid();
            next.Add(new(id, connection, binding.Id, binding.Digest ?? throw new InvalidOperationException(), false));
            changed.Add(id);
        }
        if (next.Count > TripPhotoMutations.MaximumPhotos) return Refused("gallery-limit");
        return new(next.ToArray(), changed.ToArray(), ProviderDependent: true);
    }
}
