using System.Net;
using System.Net.Http.Headers;
using WayfarerCtl;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Exercises the public HTTPS response contract through the operator's verification owner.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ExternalTripDispatchGateTests
{
    /// <summary>A proxy attestation and a blocked Delete cannot qualify a policy that forwards Create.</summary>
    [Theory]
    [InlineData(PlanningIngressPolicy.Capable)]
    [InlineData(PlanningIngressPolicy.SegmentOnly)]
    [InlineData(PlanningIngressPolicy.Closed)]
    public async Task PlanningVerification_RejectsPartialLifecycleFence(string mode)
    {
        using var transport = new PartialGate(mode);
        using var client = new HttpClient(transport) { BaseAddress = new Uri("https://proxy.example.test") };
        await Assert.ThrowsAsync<UsageException>(() => ExternalTripDispatchGate.VerifyPlanningAsync(client, mode, default));
        Assert.True(transport.ForwardedCreate);
    }

    /// <summary>All routes except Create appear to be gated; the simulated upstream instead returns 401.</summary>
    private sealed class PartialGate(string mode) : HttpMessageHandler
    {
        internal bool ForwardedCreate { get; private set; }

        /// <summary>Returns the proxy-owned refusal only for requests intercepted by the partial gate.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var attestation = path == ExternalTripDispatchGate.ProbePath;
            var create = path.StartsWith("/User/Trip/Create", StringComparison.OrdinalIgnoreCase);
            ForwardedCreate |= create;
            var response = new HttpResponseMessage(attestation ? HttpStatusCode.OK : create ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict)
            {
                Content = new StringContent(attestation ? mode : create ? "" : """{"status":409,"code":"trip-write-upgrade-required"}""")
            };
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = !create, Private = !attestation && !create };
            return Task.FromResult(response);
        }
    }
}
