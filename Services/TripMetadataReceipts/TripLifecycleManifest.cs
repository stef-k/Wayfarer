using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Bounded historical result that may include a sorted stream of typed persisted effects.</summary>
internal sealed record TripLifecycleResult(bool Applied, object Result, IReadOnlyList<object>? Effects = null);

/// <summary>Descriptor calculated over the exact stored JSON bytes, never over parsed rows.</summary>
internal sealed record TripLifecycleManifest(int Format, int PageCount, int RowCount, string Digest);

/// <summary>Preserves the bytes used to compute each correlated effect manifest.</summary>
internal sealed class TripLifecyclePages(ApplicationDbContext db)
{
    internal const int RowsPerPage = 128;
    internal const string Contract = "trip-lifecycle-effects-1";

    /// <summary>Uses the shared length-framed SHA-256 convention for persisted page arrays.</summary>
    internal static string Digest(byte[][] pages) =>
        TripMetadataIdentity.Hash([TripLifecycleWire.Text(Contract), .. pages]);

    /// <summary>Writes only under the caller's receipt transaction after its parent row has been staged.</summary>
    internal async Task SaveAsync(TripMetadataIdentity id, byte[][] pages, CancellationToken token)
    {
        for (var index = 0; index < pages.Length; index++)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.trip_lifecycle_effect_pages (subject_id, operation_id, page_number, body)
                VALUES ({id.SubjectId}, {id.OperationId}, {index}, {pages[index]})
                """, token);
        }
    }

    /// <summary>Reads exact stored bytes for an already authorized receipt under its operation fence.</summary>
    internal Task<byte[]?> ReadAsync(TripMetadataIdentity id, int index, CancellationToken token) =>
        db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM public.trip_lifecycle_effect_pages
            WHERE subject_id = {id.SubjectId} AND operation_id = {id.OperationId} AND page_number = {index}
            """).SingleOrDefaultAsync(token);
}
