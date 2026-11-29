using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using System.Net;

namespace Wayfarer.Middleware;

/// <summary>Recognizes a verified deployment gate only from the actual, explicitly trusted proxy peer.</summary>
internal sealed class TripDispatchIngressMiddleware(RequestDelegate next, IOptions<ForwardedHeadersOptions> options)
{
    internal const string Header = "X-Wayfarer-Verified-Trip-Ingress";
    private static readonly object VerifiedKey = new();

    /// <summary>Runs before forwarded headers replace the transport peer address.</summary>
    public Task InvokeAsync(HttpContext context)
    {
        var peer = context.Connection.RemoteIpAddress;
        var values = context.Request.Headers[Header];
        if (peer != null && values.Count == 1 && values[0] == "4"
            && options.Value.KnownProxies.Any(proxy => SameAddress(proxy, peer)))
            context.Items[VerifiedKey] = true;
        context.Request.Headers.Remove(Header);
        return next(context);
    }

    /// <summary>Returns the verification captured for this request only.</summary>
    internal static bool IsVerified(HttpContext context) => context.Items.ContainsKey(VerifiedKey);

    /// <summary>Preserves address identity when a dual-stack listener reports an IPv4-mapped peer.</summary>
    private static bool SameAddress(IPAddress left, IPAddress right) =>
        left.Equals(right) || left.MapToIPv6().Equals(right.MapToIPv6());
}
