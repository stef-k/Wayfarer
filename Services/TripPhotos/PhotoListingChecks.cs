using Wayfarer.Services.TimelinePhotos;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Bounds visitor listing checks and preserves the order of candidates whose checks complete.</summary>
internal static class PhotoListingChecks
{
    /// <summary>
    /// Re-establishes the approved representation and current metadata after waiting for other candidates.
    /// A single candidate has no intervening wait. The caller pins local authority after the last remote read.
    /// </summary>
    internal static async Task<T[]> ConfirmAsync<T>(IReadOnlyList<T> candidates, int concurrency,
        Func<T, CancellationToken, Task<bool>> first, PhotoAdmission admission, ImmichAccess? access,
        PhotoFolderRules rules, Func<T, ListingEvidence> evidence, CancellationToken ct)
    {
        if (candidates.Count == 0 || access == null) return [];
        using var provider = CancellationTokenSource.CreateLinkedTokenSource(ct);
        provider.CancelAfter(TimeSpan.FromSeconds(18));
        if (candidates.Count == 1) return await CompletedAsync(candidates, 1, first, provider.Token, ct);

        // A slow tail cannot spend the time reserved for refreshing earlier approvals and local privacy.
        using var initial = CancellationTokenSource.CreateLinkedTokenSource(provider.Token);
        initial.CancelAfter(TimeSpan.FromSeconds(10));
        using var representation = CancellationTokenSource.CreateLinkedTokenSource(provider.Token);
        representation.CancelAfter(TimeSpan.FromSeconds(17));
        var admitted = await CompletedAsync(candidates, concurrency, first, initial.Token, ct);
        return await RefreshAsync(admitted, (item, token) => admission.SamePreviewAsync(access, evidence(item), token),
            (item, token) => admission.PublicMetadataAsync(access, rules, evidence(item), token), representation.Token, provider.Token, ct);
    }

    /// <summary>After the shared preview wait, re-read each survivor's digest and metadata within the remaining budget.</summary>
    internal static async Task<T[]> RefreshAsync<T>(IReadOnlyList<T> admitted, Func<T, CancellationToken, Task<bool>> samePreview,
        Func<T, CancellationToken, Task<bool>> currentMetadata, CancellationToken representation, CancellationToken provider, CancellationToken ct)
    {
        var unchanged = await CompletedAsync(admitted, 4, samePreview, representation, ct);
        // These are independent per-image observations, not an atomic provider snapshot.
        return await CompletedAsync(unchanged, 4, async (item, token) =>
            await samePreview(item, token) && await currentMetadata(item, token), provider, ct);
    }

    /// <summary>Only a local pass deadline can discard unfinished work. A caller abort propagates.</summary>
    private static async Task<T[]> CompletedAsync<T>(IReadOnlyList<T> candidates, int concurrency,
        Func<T, CancellationToken, Task<bool>> check, CancellationToken deadline, CancellationToken ct)
    {
        var passed = new bool[candidates.Count];
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Count), new ParallelOptions
            {
                MaxDegreeOfParallelism = concurrency, CancellationToken = deadline
            }, async (index, token) =>
            {
                if (await check(candidates[index], token) && !token.IsCancellationRequested) passed[index] = true;
            });
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        { /* Later candidates may have expired while earlier checks finished. */ }
        ct.ThrowIfCancellationRequested();
        return candidates.Where((_, index) => passed[index]).ToArray();
    }
}

/// <summary>Identity and approved representation and facts from the first visitor admission.</summary>
internal sealed record ListingEvidence(Guid Asset, string? Digest, TimelinePhotoFacts? Facts = null);
