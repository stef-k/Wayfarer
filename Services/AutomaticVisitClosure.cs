using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services;

/// <summary>Closes open Visits within the caller's ownership, inactivity or selection scope.</summary>
internal static class AutomaticVisitClosure
{
    // A corrected arrival may be later than the last observation. Never invent additional dwell.
    private static readonly Expression<Func<PlaceVisitEvent, DateTime?>> Departure =
        visit => visit.LastSeenAtUtc < visit.ArrivedAtUtc ? visit.ArrivedAtUtc : visit.LastSeenAtUtc;

    /// <summary>Keep eligibility and departure in one UPDATE so PostgreSQL rechecks both after a row wait.</summary>
    internal static async Task<int> CloseAsync(ApplicationDbContext db, IQueryable<PlaceVisitEvent> scope,
        CancellationToken token)
    {
        var open = scope.Where(visit => visit.EndedAtUtc == null);
        if (db.Database.IsRelational())
            return await open.ExecuteUpdateAsync(set => set.SetProperty(visit => visit.EndedAtUtc, Departure), token);

        // The in-memory provider has no set-based update. Apply the same expression to its tracked rows.
        var visits = await open.ToListAsync(token);
        if (visits.Count == 0) return 0;
        var departure = Departure.Compile(preferInterpretation: true);
        foreach (var visit in visits)
        {
            token.ThrowIfCancellationRequested();
            visit.EndedAtUtc = departure(visit);
        }
        await db.SaveChangesAsync(token);
        return visits.Count;
    }
}
