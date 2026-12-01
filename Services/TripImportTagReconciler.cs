using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Unidecode.NET;
using Wayfarer.Models;

namespace Wayfarer.Services;

/// <summary>Reconciles slug-only KML tags against Wayfarer's global tag identities.</summary>
public sealed class TripImportTagReconciler(ApplicationDbContext dbContext, ILogger<TripImportTagReconciler> logger)
    : ITripImportTagReconciler
{
    private const int MaxTagsPerTrip = 25;

    /// <inheritdoc />
    public Task<IReadOnlyList<Tag>> ReconcileAsync(IEnumerable<string> tokens, CancellationToken cancellationToken = default) =>
        ReconcileAsync(tokens, null, cancellationToken);

    /// <summary>Records only catalogue rows this transaction inserted, including the conflict-winner distinction.</summary>
    internal async Task<IReadOnlyList<Tag>> ReconcileAsync(IEnumerable<string> tokens, Action<Guid>? created, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        IReadOnlyList<string> slugs;
        try { slugs = ValidateTokens(tokens); }
        catch (TripImportValidationException)
        {
            logger.LogWarning("KML import tag token cannot be represented safely.");
            throw;
        }
        if (slugs.Count == 0) return [];
        await TripTagMembership.LockCatalogueAsync(dbContext, cancellationToken);
        var tags = new List<Tag>(slugs.Count);
        foreach (var slug in slugs)
            tags.Add(await ResolveAsync(slug, created, cancellationToken));
        await TripTagMembership.ProtectAsync(dbContext, tags.Select(tag => tag.Id), cancellationToken);
        return tags;
    }

    /// <summary>Read-only validation shared by review and transactional reconciliation.</summary>
    internal static IReadOnlyList<string> ValidateTokens(IEnumerable<string> tokens)
    {
        var slugs = new List<string>();
        foreach (var token in tokens)
        {
            if (string.IsNullOrWhiteSpace(token)) continue;
            if (!TryGetCanonicalSlug(token, out var slug))
            {
                throw new TripImportValidationException("The import contains an invalid tag.");
            }
            if (!slugs.Contains(slug, StringComparer.Ordinal)) slugs.Add(slug);
        }

        if (slugs.Count > MaxTagsPerTrip)
            throw new TripImportValidationException("The import contains too many tags.");

        return slugs;
    }

    /// <summary>Derives a nonempty canonical import identity without a random fallback.</summary>
    internal static bool TryGetCanonicalSlug(string token, out string slug)
    {
        slug = string.Empty;
        if (string.IsNullOrWhiteSpace(token)) return false;
        var normalized = token.Trim().Normalize(NormalizationForm.FormC);
        var ascii = normalized.Normalize(NormalizationForm.FormD).Unidecode();
        var builder = new StringBuilder();
        foreach (var character in ascii)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) continue;
            if (char.IsLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }

        var candidate = builder.ToString().Trim('-');
        if (string.IsNullOrEmpty(candidate) || candidate.Length > 64 || !TripTagService.IsValidTagName(candidate)) return false;
        slug = candidate;
        return true;
    }

    /// <summary>Finds or inserts an exact canonical identifier under the catalogue barrier.</summary>
    private async Task<Tag> ResolveAsync(string slug, Action<Guid>? created, CancellationToken cancellationToken)
    {
        var bySlug = await dbContext.Tags.FirstOrDefaultAsync(tag => tag.Slug == slug, cancellationToken);
        var byName = await dbContext.Tags.FirstOrDefaultAsync(tag => tag.Name == slug, cancellationToken);
        if (bySlug is not null && (byName is null || bySlug.Id == byName.Id)) return bySlug;

        if (bySlug is not null || byName is not null)
        {
            logger.LogWarning("KML tag identity conflicts: slug={SlugTagId}, name={NameTagId}", bySlug?.Id, byName?.Id);
            throw new TripImportValidationException("The import contains an invalid tag.");
        }

        var candidate = new Tag { Name = slug, Slug = slug };
        dbContext.Tags.Add(candidate);
        if (!dbContext.Database.IsRelational()) return candidate;

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            created?.Invoke(candidate.Id);
            return candidate;
        }
        catch (DbUpdateException ex) when (IsRecognizedTagUniqueConflict(ex))
        {
            dbContext.Entry(candidate).State = EntityState.Detached;
            logger.LogInformation("Recognized concurrent KML import tag create. Failure type: {ExceptionType}", ex.GetType().Name);
            var winnerBySlug = await dbContext.Tags.FirstOrDefaultAsync(tag => tag.Slug == slug, cancellationToken);
            var winnerByName = await dbContext.Tags.FirstOrDefaultAsync(tag => tag.Name == slug, cancellationToken);
            if (winnerBySlug is not null && winnerByName is not null && winnerBySlug.Id == winnerByName.Id) return winnerBySlug;

            logger.LogWarning("KML tag conflict has no single winner; slug={SlugTagId}, name={NameTagId}", winnerBySlug?.Id, winnerByName?.Id);
            throw new TripImportValidationException("The import contains an invalid tag.");
        }
    }

    /// <summary>Limits retry handling to the two enforced global tag identity constraints.</summary>
    internal static bool IsRecognizedTagUniqueConflict(DbUpdateException exception) =>
        exception.GetBaseException() is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_Tags_Slug" or "IX_Tags_Name"
        };
}
