using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Wayfarer.Services.TripPhotos;

/// <summary>Installation authority for credentialed Immich HTTPS traffic. Disabled by default.</summary>
public sealed class TripPhotoOptions
{
    /// <summary>Allows owners to connect and use Immich.</summary>
    public bool Enabled { get; set; }
    /// <summary>Requires an exact origin grant even for otherwise public HTTPS destinations.</summary>
    public bool RestrictToListedOrigins { get; set; }
    /// <summary>Canonical HTTPS origins, with optional private address ranges for each origin.</summary>
    public PhotoOriginGrant[] Origins { get; set; } = [];
    /// <summary>Smallest allowed Nearby radius in metres.</summary>
    public int NearbyMinimumMetres { get; set; } = 50;
    /// <summary>Largest allowed Nearby radius in metres.</summary>
    public int NearbyMaximumMetres { get; set; } = 5000;
    /// <summary>Initial radius in metres when the owner has no preference.</summary>
    public int NearbyDefaultMetres { get; set; } = 500;

    /// <summary>Installation bounds for Timeline matching, independent of planning Nearby.</summary>
    public int TimelineMinimumMetres { get; set; } = 50;
    /// <summary>Largest selectable Timeline matching radius.</summary>
    public int TimelineMaximumMetres { get; set; } = 5000;
    /// <summary>Smallest selectable Timeline elapsed time in minutes.</summary>
    public int TimelineMinimumMinutes { get; set; } = 1;
    /// <summary>Largest selectable Timeline elapsed time in minutes.</summary>
    public int TimelineMaximumMinutes { get; set; } = 120;

    /// <summary>Clamps installation settings to the supported absolute match envelope.</summary>
    internal TimelinePhotos.TimelinePhotoLimits TimelineSettings => new(
        Math.Clamp(TimelineMinimumMetres, 50, 5000),
        Math.Clamp(TimelineMaximumMetres, Math.Clamp(TimelineMinimumMetres, 50, 5000), 5000),
        Math.Clamp(TimelineMinimumMinutes, 1, 120),
        Math.Clamp(TimelineMaximumMinutes, Math.Clamp(TimelineMinimumMinutes, 1, 120), 120));

    /// <summary>Normalizes configuration inside the supported absolute range.</summary>
    internal NearbyLimits NearbySettings
    {
        get
        {
            var min = Math.Clamp(NearbyMinimumMetres, 50, 5000);
            var max = Math.Clamp(NearbyMaximumMetres, min, 5000);
            return new(min, max, Math.Clamp(NearbyDefaultMetres, min, max));
        }
    }
}

/// <summary>Administrative origin and optional RFC1918/ULA peer grants.</summary>
public sealed class PhotoOriginGrant
{
    /// <summary>HTTPS origin including any non-default port, without a base path.</summary>
    public string Origin { get; set; } = "";
    /// <summary>Exact CIDR ranges. These never override forbidden address classes.</summary>
    public string[] PrivateNetworks { get; set; } = [];
}

/// <summary>Serializes policy admission and commit. A reload invalidates all older grants.</summary>
internal sealed class PhotoOutboundPolicy(IOptionsMonitor<TripPhotoOptions> options)
{
    private readonly SemaphoreSlim fence = new(1, 1);
    private TripPhotoOptions? current;
    private Snapshot snapshot = new(0, new());

    /// <summary>Captures installation authority; no lease is held while waiting for remote data.</summary>
    internal async Task<Snapshot> ReadAsync(CancellationToken ct)
    {
        using var lease = await EnterAsync(ct);
        return lease.Policy;
    }

    /// <summary>Takes a short policy fence after the database owner fence, when both are needed.</summary>
    internal async Task<Lease> EnterAsync(CancellationToken ct)
    {
        await fence.WaitAsync(ct);
        try
        {
            var next = options.CurrentValue;
            if (!ReferenceEquals(next, current))
            {
                snapshot = new(snapshot.Revision + 1, next);
                current = next;
            }
            return new(snapshot, fence);
        }
        catch
        {
            fence.Release();
            throw;
        }
    }

    /// <summary>Owns the policy fence through one local admission or database commit.</summary>
    internal sealed record Lease(Snapshot Policy, SemaphoreSlim Fence) : IDisposable
    {
        /// <summary>Releases the policy fence.</summary>
        public void Dispose() => Fence.Release();
    }

    /// <summary>One immutable configuration generation as observed by the options monitor.</summary>
    internal sealed record Snapshot(long Revision, TripPhotoOptions Options)
    {
        /// <summary>Process-local revisions can repeat after restart. Never reuse an earlier proof then.</summary>
        internal Guid Generation { get; } = Guid.NewGuid();

        /// <summary>Requires an exact origin match on restricted installations.</summary>
        internal bool AllowsOrigin(Uri endpoint) => Options.Enabled &&
            (!Options.RestrictToListedOrigins || Grants(endpoint).Any());

        /// <summary>Allows only global unicast or explicitly granted LAN peer addresses.</summary>
        internal bool AllowsPeer(Uri endpoint, IPAddress address)
        {
            if (!AllowsOrigin(endpoint)) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0) return false;
            if (IsLan(address))
                return Grants(endpoint).SelectMany(grant => grant.PrivateNetworks)
                    .Any(network => IPNetwork.TryParse(network, out var range) && range.Contains(address));
            return IsPublic(address);
        }

        /// <summary>Matches normalized host and port, never a hostname suffix or path prefix.</summary>
        private IEnumerable<PhotoOriginGrant> Grants(Uri endpoint) => Options.Origins.Where(grant =>
            PhotoEndpoint.Parse(grant.Origin) is { AbsolutePath: "/" } allowed &&
            allowed.Authority == endpoint.Authority);

        /// <summary>Only ordinary private IPv4 and IPv6 unique-local addresses may receive LAN exceptions.</summary>
        private static bool IsLan(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return ip.AddressFamily == AddressFamily.InterNetwork
                ? b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                : ip.AddressFamily == AddressFamily.InterNetworkV6 && (b[0] & 0xfe) == 0xfc;
        }

        /// <summary>Excludes local and special-use networks, including IPv6 translation and tunnel ranges.</summary>
        private static bool IsPublic(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                return (b[0] & 0xe0) == 0x20
                    && !(b[0] == 0x20 && b[1] == 1 && (b[2] <= 1 || b[2] == 0x0d && b[3] == 0xb8))
                    && !(b[0] == 0x20 && b[1] == 2)
                    && !(b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0);
            return ip.AddressFamily == AddressFamily.InterNetwork && b[0] is > 0 and < 224 and not 127
                && !(b[0] == 100 && b[1] is >= 64 and <= 127)
                && !(b[0] == 169 && b[1] == 254)
                && !(b[0] == 192 && (b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99))
                && !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100))
                && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
    }
}

/// <summary>Canonicalizes one HTTPS provider endpoint without accepting ambiguous URI input.</summary>
internal static partial class PhotoEndpoint
{
    /// <summary>Only unambiguous ASCII host or bracketed IPv6, optional port and simple proxy path.</summary>
    [GeneratedRegex(@"\Ahttps://(?<host>\[[0-9a-fA-F:]+\]|[a-zA-Z0-9.-]+)(?::(?<port>[1-9][0-9]{0,4}))?(?<path>(?:/[a-zA-Z0-9_~-][a-zA-Z0-9._~-]*)*/?)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Syntax();

    /// <summary>Normalizes an endpoint and preserves its optional reverse-proxy base path.</summary>
    internal static Uri? Parse(string? input)
    {
        if (input is not { Length: > 0 and <= 512 }) return null;
        var match = Syntax().Match(input);
        if (!match.Success || !Uri.TryCreate(input, UriKind.Absolute, out var uri)) return null;
        var host = match.Groups["host"].Value;
        if (uri.HostNameType == UriHostNameType.IPv4 && host != uri.Host ||
            uri.HostNameType == UriHostNameType.Dns && !DnsName(host)) return null;
        return new Uri(uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant() +
            match.Groups["path"].Value.TrimEnd('/') + "/");
    }

    /// <summary>Rejects empty labels, trailing dots, and labels that are not DNS host names.</summary>
    private static bool DnsName(string host) => host.Split('.').All(label =>
        label.Length is > 0 and <= 63 && char.IsAsciiLetterOrDigit(label[0]) &&
        char.IsAsciiLetterOrDigit(label[^1]));
}
