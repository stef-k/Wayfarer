using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Wayfarer.Models;
using Wayfarer.Util;

namespace Wayfarer.Services.TripPhotos;

/// <summary>One verified configuration and profile revision, never serialized to the browser.</summary>
internal sealed record ImmichAccess(string Owner, Guid ProfileRevision, Uri Endpoint, Guid AccountId, string Key,
    PhotoOutboundPolicy.Snapshot Policy);

/// <summary>Provider failure intentionally carries no credentials, request URI, address, or remote response.</summary>
internal sealed class PhotoProviderUnavailable : Exception;

/// <summary>Direct one-request TLS connections. No credential can use a pooled socket or a redirect.</summary>
internal sealed class ImmichTransport(IDbContextFactory<ApplicationDbContext> factory, PhotoOutboundPolicy policy)
{
    private readonly SemaphoreSlim capacity = new(12, 12);

    /// <summary>Network-only seams exercise real TLS policy and actual pinned destinations in focused tests.</summary>
    internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = Dns.GetHostAddressesAsync;
    internal Func<IPAddress, int, CancellationToken, Task<Stream>> Connect { get; init; } = ImageOriginTransport.ConnectAsync;

    /// <summary>Optional test CA policy, leaving normal TLS hostname validation intact.</summary>
    internal X509ChainPolicy? CertificateChainPolicy { get; init; }

    /// <summary>Admits, reads and bounds the provider exchange, including DNS, TLS and response body.</summary>
    internal async Task<byte[]> ReadAsync(ImmichAccess access, string route, string accept, int limit,
        CancellationToken abort, object? body = null, bool requireComplete = false)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(abort);
        budget.CancelAfter(TimeSpan.FromSeconds(6));
        var ct = budget.Token;
        try
        {
            await capacity.WaitAsync(ct);
            try { return await ReadCoreAsync(access, route, accept, limit, body, ct, requireComplete); }
            finally { capacity.Release(); }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or
            System.Net.Sockets.SocketException || exception is OperationCanceledException && !abort.IsCancellationRequested)
        {
            throw new PhotoProviderUnavailable();
        }
    }

    /// <summary>Uses the URI hostname for TLS and never offers a credential until post-TLS admission.</summary>
    private async Task<byte[]> ReadCoreAsync(ImmichAccess access, string route, string accept, int limit, object? body,
        CancellationToken ct, bool requireComplete)
    {
        using var client = new HttpMessageInvoker(Handler(access));
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(access.Endpoint, "api/" + route))
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = body == null ? null : JsonContent.Create(body)
        };
        request.Headers.ConnectionClose = true;
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.Add("x-api-key", access.Key);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > limit)
            throw new PhotoProviderUnavailable();
        // Mobile approval requires affirmative framing, never a partial or close-delimited response.
        if (requireComplete && (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.Contains("Content-Range") ||
            response.Content.Headers.ContentLength == null && response.Headers.TransferEncodingChunked != true))
            throw new PhotoProviderUnavailable();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await BoundedBodyAsync(stream, limit, ct);
    }

    /// <summary>Rejects any ungranted DNS answer, then pins the socket and rechecks its actual selected peer after TLS.</summary>
    private SocketsHttpHandler Handler(ImmichAccess access)
    {
        IPAddress? peer = null;
        return new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            SslOptions = new() { CertificateChainPolicy = CertificateChainPolicy },
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.Zero,
            MaxResponseHeadersLength = 32,
            ConnectCallback = async (_, ct) =>
            {
                var addresses = await Resolve(access.Endpoint.IdnHost, ct);
                if (addresses.Length == 0 || addresses.Any(address => !access.Policy.AllowsPeer(access.Endpoint, address)))
                    throw new PhotoProviderUnavailable();
                foreach (var address in addresses)
                {
                    try
                    {
                        var stream = await Connect(address, access.Endpoint.Port, ct);
                        peer = address;
                        return stream;
                    }
                    catch (System.Net.Sockets.SocketException) when (!ct.IsCancellationRequested) { }
                }
                throw new PhotoProviderUnavailable();
            },
            PlaintextStreamFilter = async (context, ct) =>
            {
                if (peer == null) throw new PhotoProviderUnavailable();
                await AuthorizeDispatchAsync(access, peer, ct);
                return context.PlaintextStream;
            }
        };
    }

    /// <summary>Linearizes HTTP dispatch admission, after peer and TLS identity are established and before headers are sent.</summary>
    private async Task AuthorizeDispatchAsync(ImmichAccess access, IPAddress peer, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var store = new TripPhotoStore(db);
        await using var transaction = await store.BeginAsync(ct);
        if (!await store.FenceAsync(access.Owner, ct) ||
            (await store.ProfileAsync(access.Owner, ct)).Revision != access.ProfileRevision)
            throw new PhotoProviderUnavailable();
        using var lease = await policy.EnterAsync(ct);
        if (lease.Policy.Revision != access.Policy.Revision || !lease.Policy.AllowsPeer(access.Endpoint, peer))
            throw new PhotoProviderUnavailable();
        await transaction.CommitAsync(ct);
    }

    /// <summary>Counts actual bytes even for chunked bodies and rejects oversized input.</summary>
    private static async Task<byte[]> BoundedBodyAsync(Stream stream, int limit, CancellationToken ct)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) != 0)
        {
            if (read > limit - bytes.Length) throw new PhotoProviderUnavailable();
            bytes.Write(buffer, 0, read);
        }
        return bytes.ToArray();
    }
}
