using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using System.Security.Cryptography;
using Wayfarer.Parsers;
using Wayfarer.Services.TripPhotos;

namespace Wayfarer.Services;

public partial class TripImportService
{
    /// <summary>Validates the exact file before showing current-content-bound owner replacement choices.</summary>
    public async Task<NativeImportReview> ReviewNativeAsync(Stream file, string owner, CancellationToken cancellationToken = default)
        => await ReviewNativeCoreAsync(file, owner, null, cancellationToken);

    /// <summary>Bearer review revalidates its incoming credential after all replacement waits.</summary>
    public Task<NativeImportReview> ReviewNativeForBearerAsync(Stream file, string owner, Func<CancellationToken, Task<bool>> credential, CancellationToken token) =>
        ReviewNativeCoreAsync(file, owner, credential, token);

    /// <summary>Shares byte-bound current-content review, with bearer authority checked after replacement waits.</summary>
    private async Task<NativeImportReview> ReviewNativeCoreAsync(Stream file, string owner, Func<CancellationToken, Task<bool>>? credential, CancellationToken cancellationToken)
    {
        var (classification, digest) = await ReadInputAsync(file, cancellationToken);
        var source = classification.Document ?? throw new TripImportValidationException("Only native KML supports update.");
        await using var transaction = _dbContext.Database.IsRelational()
            ? await _dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            if (credential != null) await LocationDeletionFence.AcquireAsync(_dbContext, owner, cancellationToken);
            // Uploaded IDs cannot acquire foreign graph barriers; admission is rechecked after waits below.
            if (!await _dbContext.Trips.AsNoTracking().AnyAsync(t => t.Id == source.TripId && t.UserId == owner, cancellationToken))
                throw new InvalidOperationException("Trip not found or not yours for upsert.");
            var profiles = await _dbContext.Set<TransportProfile>().AsNoTracking().ToDictionaryAsync(p => p.Key, cancellationToken);
            var incoming = WayfarerKmlAggregateMapper.Map(source, owner, profiles, false);
            TripRichNotes.NormalizeDestination(incoming);
            await FenceImportPhotosAsync(owner, cancellationToken);
            var current = await LockReplacementAsync(source.TripId, owner, cancellationToken);
            await ValidateReplacementIdentitiesAsync(incoming, cancellationToken);
            PreservePortableOmissions(source, current, incoming);
            TripImportTagReconciler.ValidateTokens(source.Tags);
            if (credential != null && !await credential(cancellationToken)) throw new UnauthorizedAccessException("The incoming credential is no longer valid.");
            var photos = await PlanningPhotoLoss.ReadAsync(_dbContext, current.Id, cancellationToken, rootCover: !string.IsNullOrWhiteSpace(incoming.CoverImageUrl));
            if (credential != null && photos.Any(loss => loss.Count > 0 && !loss.IsCompetingCover))
                throw new NativeImportReviewException("photo_loss_web_review_required");
            return _review.Preview(current, incoming, NativeImportReviewProtection.Binding(current, owner, digest, photos), photos);
        }
        finally { _dbContext.ChangeTracker.Clear(); }
    }

    /// <summary>Reviewed updates cannot fall back to generic input, Auto, or a different target.</summary>
    public async Task<TripImportResult> ImportReviewedNativeAsync(Stream file, string owner, NativeImportApproval approval,
        CancellationToken cancellationToken = default)
    {
        var (classification, digest) = await ReadInputAsync(file, cancellationToken);
        var source = classification.Document ?? throw new TripImportValidationException("Only native KML supports update.");
        return await ImportNativeAsync(source, owner, TripImportMode.Upsert, digest, approval, cancellationToken);
    }

    /// <summary>Bearer native transport shares strict classification, complete mapping and atomic CreateNew/reviewed replacement.</summary>
    public async Task<TripImportResult> ImportNativeForBearerAsync(Stream file, string owner, TripImportMode mode,
        NativeImportApproval? approval, Func<CancellationToken, Task<bool>> credential, CancellationToken token)
    {
        if (!Enum.IsDefined(mode) || approval != null && mode != TripImportMode.Upsert)
            throw new TripImportValidationException("The selected native import choices are invalid.");
        var (classification, digest) = await ReadInputAsync(file, token);
        var source = classification.Document ?? throw new TripImportValidationException("This endpoint requires native Wayfarer KML.");
        return await ImportNativeAsync(source, owner, mode, digest, approval, token, credential);
    }

    /// <summary>Applies owner-reviewed media loss and retires only exact uses under replacement's shared fence.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ApplyPhotoLossReviewAsync(Trip current, Trip incoming,
        string owner, string digest, NativeImportApproval? approval, bool web, CancellationToken ct)
    {
        var photos = await PlanningPhotoLoss.ReadAsync(_dbContext, current.Id, ct, rootCover: !string.IsNullOrWhiteSpace(incoming.CoverImageUrl));
        if (photos.Any(row => row.Count > 0 && (!row.IsCompetingCover || approval == null)) && (!web || approval == null))
            throw new NativeImportReviewException("photo_loss_web_review_required");
        var binding = NativeImportReviewProtection.Binding(current, owner, digest, photos);
        var accepted = _review.Apply(current, incoming, binding, approval, photos);
        var retired = photos.Where(row => row.Count > 0 &&
            accepted.GetValueOrDefault(row.Key) == (row.IsCompetingCover ? "use" : "remove"));
        foreach (var row in retired)
        {
            if (!web) throw new NativeImportReviewException("photo_loss_web_review_required");
            await row.RetireAsync(_dbContext, ct);
        }
        return accepted;
    }

    /// <summary>Older envelopes omit portable intent; retain root and same-type Segment fields across reconstruction.</summary>
    private static void PreservePortableOmissions(WayfarerKmlDocument source, Trip current, Trip incoming)
    {
        if (source.Version >= 5) return;
        incoming.Credits = current.Credits;
        incoming.ContributionPolicy = current.ContributionPolicy;
        var titles = current.Segments.ToDictionary(s => s.Id, s => s.Title);
        foreach (var segment in incoming.Segments)
            if (titles.TryGetValue(segment.Id, out var title)) segment.Title = title;
    }

    /// <summary>Hashes every original byte, including encoding and trailing whitespace, inside the established budget.</summary>
    private static async Task<(WayfarerKmlClassification Classification, string Digest)> ReadInputAsync(Stream input, CancellationToken token)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (bytes.Length + count > WayfarerKmlParser.MaximumEncodedDocumentBytes)
                throw new TripImportValidationException("The file exceeds the supported limit.");
            bytes.Write(buffer, 0, count);
        }
        var digest = Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
        bytes.Position = 0;
        return (await WayfarerKmlParser.ClassifyAndParseAsync(bytes, token), digest);
    }

    /// <summary>Uploaded identities may retain only same-type objects already belonging to this owned Trip.</summary>
    private async Task ValidateReplacementIdentitiesAsync(Trip incoming, CancellationToken token)
    {
        var targets = NativeTripGraph.Targets(incoming).Select(t => (t.Kind, t.Id)).ToHashSet();
        var ids = targets.Select(t => t.Id).Distinct().ToArray();
        var stored = await _dbContext.Trips.Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, TripId = t.Id, Kind = "trip" }).ToListAsync(token);
        stored.AddRange(await _dbContext.Regions.Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.TripId, Kind = "region" }).ToListAsync(token));
        stored.AddRange(await _dbContext.Places.Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Region.TripId, Kind = "place" }).ToListAsync(token));
        stored.AddRange(await _dbContext.Areas.Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.Region.TripId, Kind = "area" }).ToListAsync(token));
        stored.AddRange(await _dbContext.Segments.Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, s.TripId, Kind = "segment" }).ToListAsync(token));
        if (stored.Any(item => targets.Contains((item.Kind, item.Id)) && item.TripId != incoming.Id))
            throw new TripImportValidationException("The imported identities cannot be applied to this Trip.");
    }

    /// <summary>Serializes even absent photo state before structural replacement's child and root locks.</summary>
    private async Task FenceImportPhotosAsync(string owner, CancellationToken token)
    {
        if (_dbContext.Database.IsNpgsql() && !await new TripPhotoStore(_dbContext).FenceAsync(owner, token))
            throw new UnauthorizedAccessException("Import authority is no longer valid.");
    }

    /// <summary>Fences current writers, then reads complete current owner originals after all lock waits.</summary>
    private async Task<Trip> LockReplacementAsync(Guid tripId, string owner, CancellationToken token)
    {
        if (_dbContext.Database.IsRelational())
        {
            // Match lifecycle lock classes. Parent barriers fence additions; re-read all content after waits.
            await _dbContext.Segments.FromSqlInterpolated($"SELECT *, xmin FROM public.\"Segments\" WHERE \"TripId\" = {tripId} ORDER BY \"Id\" FOR UPDATE").AsNoTracking().ToListAsync(token);
            await _dbContext.Places.FromSqlInterpolated($"SELECT p.* FROM public.\"Places\" p JOIN public.\"Regions\" r ON p.\"RegionId\" = r.\"Id\" WHERE r.\"TripId\" = {tripId} ORDER BY p.\"Id\" FOR UPDATE OF p").AsNoTracking().ToListAsync(token);
            await _dbContext.Areas.FromSqlInterpolated($"SELECT a.* FROM public.\"Areas\" a JOIN public.\"Regions\" r ON a.\"RegionId\" = r.\"Id\" WHERE r.\"TripId\" = {tripId} ORDER BY a.\"Id\" FOR UPDATE OF a").AsNoTracking().ToListAsync(token);
            await _dbContext.Regions.FromSqlInterpolated($"SELECT * FROM public.\"Regions\" WHERE \"TripId\" = {tripId} ORDER BY \"Id\" FOR UPDATE").AsNoTracking().ToListAsync(token);
            await _dbContext.Trips.FromSqlInterpolated($"SELECT * FROM public.\"Trips\" WHERE \"Id\" = {tripId} FOR UPDATE").AsNoTracking().ToListAsync(token);
        }
        var current = await NativeTripGraph.Query(_dbContext).SingleOrDefaultAsync(t => t.Id == tripId && t.UserId == owner, token);
        if (current == null) throw new InvalidOperationException("Trip not found or not yours for upsert.");
        if (current.Regions.Any(r => r.UserId != owner || r.Places.Any(p => p.UserId != owner))
            || current.Segments.Any(s => s.UserId != owner)) throw new TripImportValidationException("The current graph requires reconciliation.");
        await RequireActiveImportOwnerAsync(owner, token);
        return current;
    }

    /// <summary>Account revocation is checked under a user barrier after all content lock waits.</summary>
    private async Task RequireActiveImportOwnerAsync(string owner, CancellationToken token)
    {
        var active = _dbContext.Database.IsRelational()
            ? (await _dbContext.Users.FromSqlInterpolated($"SELECT * FROM public.\"AspNetUsers\" WHERE \"Id\" = {owner} AND \"IsActive\" FOR SHARE").AsNoTracking().ToListAsync(token)).Count > 0
            : await _dbContext.Users.AsNoTracking().AnyAsync(u => u.Id == owner && u.IsActive, token);
        if (!active) throw new InvalidOperationException("Import authority is no longer valid.");
    }


}
