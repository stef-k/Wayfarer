using System.Xml;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Parsers;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Services;

public partial class TripImportService
{
    /// <summary>Runs exact file classification and the existing import owner under the operation transaction.</summary>
    internal async Task<TripLifecycleResult> ImportProtectedAsync(TripLifecycleMultipart input, string owner, bool web,
        Func<CancellationToken, Task> authority, CancellationToken token)
    {
        if (_dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Protected import requires the operation transaction.");
        await LocationDeletionFence.AcquireAsync(_dbContext, owner, token);
        var capture = new TripLifecycleImport(_dbContext, web);
        async Task<bool> Credential(CancellationToken ct)
        {
            await authority(ct);
            return true;
        }

        try
        {
            using var stream = new MemoryStream(input.Bytes, writable: false);
            var (classification, digest) = await ReadInputAsync(stream, token);
            if (input.Target.HasValue && classification.Document?.TripId != input.Target)
                throw new TripMetadataMutationRejected(409, "mutation-scope-stale", "The reviewed native file has a different Trip.");
            var saved = classification.Document != null
                ? await ImportNativeAsync(classification.Document, owner, input.Mode, digest, input.Approval, token, Credential, capture)
                : web && input.Mode != TripImportMode.Upsert
                    ? await ImportGenericAsync(classification.Source, owner, input.Mode, token, capture)
                    : throw new TripImportValidationException("This operation requires native Wayfarer KML.");
            return await capture.ProjectAsync(saved, token);
        }
        catch (TripDuplicateException duplicate)
        {
            return new(false, new { format = 1, outcome = "duplicate", tripId = duplicate.TripId, continuation = "none" });
        }
        catch (NativeImportReviewException refusal) { throw new TripMetadataMutationRejected(409, refusal.Code, refusal.Message); }
        catch (RouteGeometryBudgetException refusal) { throw new TripMetadataMutationRejected(422, refusal.Code, "The imported routes exceed the supported budget."); }
        catch (TripImportValidationException) { throw new TripMetadataMutationRejected(422, "validation_failed", "The import contains invalid data."); }
        catch (Exception error) when (error is XmlException or FormatException)
        {
            throw new TripMetadataMutationRejected(400, "invalid_kml", "The selected file is not a valid KML import.");
        }
    }

    /// <summary>Uses the reconciler's actual insert boundary for protected tag catalogue evidence.</summary>
    private Task<IReadOnlyList<Tag>> ReconcileTagsAsync(IEnumerable<string> tags, TripLifecycleImport? capture, CancellationToken token)
    {
        if (capture == null) return _tagReconciler.ReconcileAsync(tags, token);
        if (_tagReconciler is not TripImportTagReconciler reconciler) throw TripMetadataOperations.Unavailable();
        return reconciler.ReconcileAsync(tags, capture.CatalogueAdded, token);
    }
}
