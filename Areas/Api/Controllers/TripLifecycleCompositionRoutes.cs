using System.Data;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Services;
using Wayfarer.Services.TripMetadataReceipts;

namespace Wayfarer.Areas.Api.Controllers;

/// <summary>Shared scope and frozen body selection for the cookie and bearer composition adapters.</summary>
internal static class TripLifecycleCompositionRoutes
{
    /// <summary>Confirms the currently eligible ordered source pair or an open owned workspace.</summary>
    internal static async Task EligibleAsync(ApplicationDbContext db, string kind, Guid?[] scope, string owner, CancellationToken token)
    {
        if (kind == "compose-finish")
        {
            if (scope is not [Guid id]) throw TripLifecycleWire.Invalid();
            var exists = await (from workspace in db.Set<TripComposition>()
                join trip in db.Trips on workspace.TripId equals trip.Id
                where workspace.Id == id && workspace.UserId == owner && trip.UserId == owner && workspace.FinishedAt == null
                select workspace.Id).AnyAsync(token);
            if (!exists) throw Unavailable();
            return;
        }
        var start = kind == "compose-start";
        if (scope.Length != (start ? 2 : 1) || scope.Any(id => !id.HasValue)) throw TripLifecycleWire.Invalid();
        var sourceB = start ? scope[1] : null;
        if (!await db.Trips.AnyAsync(t => t.Id == scope[0] && t.UserId == owner && t.User.IsActive, token)
            || sourceB.HasValue && !await db.Trips.AnyAsync(t => t.Id == sourceB && t.User.IsActive
                && (t.UserId == owner || t.IsPublic && (t.ContributionPolicy == "CC-BY-4.0" || t.ContributionPolicy == "CC0-1.0")), token))
            throw Unavailable();
    }

    /// <summary>Binds parsed input to the existing owner and its transaction isolation before any domain effects.</summary>
    internal static (Guid?[] Scope, Func<CancellationToken, Task<TripLifecycleResult>> Apply, IsolationLevel Isolation) Write(
        ApplicationDbContext db, string kind, byte[] body, string owner, bool web, Func<CancellationToken, Task> authority)
    {
        var service = new TripCompositionService(db);
        if (kind == "compose-finish")
        {
            var input = TripLifecycleWire.ReadObject(body, "receiptContract", "compositionId");
            if (TripLifecycleWire.ReadString(input, "receiptContract") != TripLifecycleWire.Contract) throw TripLifecycleWire.Invalid();
            var id = TripLifecycleWire.ScopeId(TripLifecycleWire.ReadString(input, "compositionId"));
            return ([id], ct => service.FinishProtectedAsync(owner, id, authority, ct), IsolationLevel.ReadCommitted);
        }
        var construction = TripLifecycleConstruction.Read(body, kind == "compose-start");
        Guid?[] scope = construction.SourceB.HasValue ? [construction.SourceA, construction.SourceB] : [construction.SourceA];
        return (scope, ct => service.CreateProtectedAsync(owner, construction.SourceA, construction.SourceB,
            construction.Name, construction.ChangeNote, construction.KeepPlanning, authority, web, ct), IsolationLevel.RepeatableRead);
    }

    /// <summary>Conceals missing, foreign, closed or otherwise unavailable selection scopes.</summary>
    private static TripMetadataMutationRejected Unavailable() =>
        new(404, "composition-unavailable", "The requested Trip or composition is unavailable.");
}
