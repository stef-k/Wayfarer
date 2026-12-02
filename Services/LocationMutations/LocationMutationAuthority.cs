using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;

namespace Wayfarer.Services.LocationMutations;

/// <summary>Fresh current-owner authority for protected writes and synchronized future-exclusion/absence evidence.</summary>
internal static class LocationMutationAuthority
{
    /// <summary>Rechecks active account and selected cookie stamp or incoming token under the caller's account fence.</summary>
    internal static async Task<bool> RevalidateAsync(HttpContext context, ApplicationDbContext db, string owner, CancellationToken token)
    {
        var account = await LockOwnerAsync(db, owner, token);
        if (account is not { IsActive: true }) return false;
        if (context.User.Identity?.IsAuthenticated != true)
            return !ActiveAccountCookie.HasCookieAuthority(context)
                && await IncomingApiTokenResolver.ForRequest(context, db).RevalidateMutationAsync(context, owner, token);
        var stamp = context.User.FindFirstValue("AspNet.Identity.SecurityStamp");
        return !string.IsNullOrEmpty(stamp) && stamp == account.SecurityStamp;
    }

    /// <summary>Revalidates the previously resolved bearer alone, even when a cookie accompanies it.</summary>
    internal static async Task<bool> RevalidateBearerAsync(HttpContext context, ApplicationDbContext db, string owner,
        CancellationToken token) =>
        await LockOwnerAsync(db, owner, token) is { IsActive: true }
        && await IncomingApiTokenResolver.ForRequest(context, db).RevalidateMutationAsync(context, owner, token);

    /// <summary>Holds the account state through the calling transaction, before taking the credential lock.</summary>
    private static Task<ApplicationUser?> LockOwnerAsync(ApplicationDbContext db, string owner, CancellationToken token) =>
        db.Users.FromSqlInterpolated($$"""
            SELECT * FROM "AspNetUsers" WHERE "Id" = {{owner}} FOR SHARE
            """).AsNoTracking().SingleOrDefaultAsync(token);
}
