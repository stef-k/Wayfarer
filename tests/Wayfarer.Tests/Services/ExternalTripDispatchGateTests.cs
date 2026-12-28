using System.Net;
using System.Net.Http.Headers;
using WayfarerCtl;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Exercises the public HTTPS response contract through the operator's verification owner.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ExternalTripDispatchGateTests
{
    private const string Id = "00000000-0000-0000-0000-000000000000";

    /// <summary>A partial gate cannot qualify when any required refusal reaches upstream.</summary>
    [Theory]
    [InlineData(PlanningIngressPolicy.Capable, "/User/Trip/Create")]
    [InlineData(PlanningIngressPolicy.SegmentOnly, "/User/Trip/Create")]
    [InlineData(PlanningIngressPolicy.Closed, "/User/Trip/Create")]
    [InlineData(PlanningIngressPolicy.Capable, "/uSeR/TrIp/DeLeTe/00000000-0000-0000-0000-000000000000/")]
    [InlineData(PlanningIngressPolicy.SegmentOnly, "/uSeR/TrIp/DeLeTe/00000000-0000-0000-0000-000000000000/")]
    [InlineData(PlanningIngressPolicy.Closed, "/uSeR/TrIp/DeLeTe/00000000-0000-0000-0000-000000000000/")]
    [InlineData(PlanningIngressPolicy.SegmentOnly, "/api/trips/native/import")]
    [InlineData(PlanningIngressPolicy.Closed, "/api/trip-lifecycle/bearer/copy/operations")]
    [InlineData(PlanningIngressPolicy.Closed, "/api/trips/" + Id + "/editor/places/" + Id + "/receipt", "PUT")]
    [InlineData(PlanningIngressPolicy.SegmentOnly, "/api/trips/" + Id + "/conditional/regions/" + Id, "PATCH")]
    public async Task PlanningVerification_RejectsPartialFence(string mode, string forwardedPath, string method = "POST")
    {
        using var transport = new PartialGate(mode, forwardedPath, method);
        using var client = new HttpClient(transport) { BaseAddress = new Uri("https://proxy.example.test") };
        await Assert.ThrowsAsync<UsageException>(() => ExternalTripDispatchGate.VerifyPlanningAsync(client, mode, default));
        Assert.True(transport.ForwardedWrite);
    }

    /// <summary>Simulates a gate that forwards one exact spelling to an upstream returning 401.</summary>
    private sealed class PartialGate(string mode, string forwardedPath, string method) : HttpMessageHandler
    {
        internal bool ForwardedWrite { get; private set; }

        /// <summary>Returns the proxy-owned refusal only for requests intercepted by the partial gate.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var attestation = path == ExternalTripDispatchGate.ProbePath;
            var forwarded = path == forwardedPath && request.Method.Method == method;
            ForwardedWrite |= forwarded;
            var response = new HttpResponseMessage(attestation ? HttpStatusCode.OK : forwarded ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict)
            {
                Content = new StringContent(attestation ? mode : forwarded ? "" : """{"status":409,"code":"trip-write-upgrade-required"}""")
            };
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = !forwarded, Private = !attestation && !forwarded };
            return Task.FromResult(response);
        }
    }
}
