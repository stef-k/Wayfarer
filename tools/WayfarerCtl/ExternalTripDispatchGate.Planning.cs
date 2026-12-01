using System.Net;

namespace WayfarerCtl;

internal static partial class ExternalTripDispatchGate
{
    /// <summary>Verifies proxy-owned attestation and legacy refusal over the public listener.</summary>
    internal static async Task VerifyPlanningAsync(Deployment config, string mode, CancellationToken token)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://" + config.Hostname), Timeout = TimeSpan.FromSeconds(10) };
        try { await VerifyPlanningAsync(client, mode, token); }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new UsageException("The retained Planning ingress could not be verified over public HTTPS.");
        }
    }

    /// <summary>Tests only impossible identities and requires private refusal regardless of spoofed headers.</summary>
    internal static async Task VerifyPlanningAsync(HttpClient client, string mode, CancellationToken token)
    {
        await ProbeAsync(HttpMethod.Get, ProbePath, HttpStatusCode.OK, mode, false);
        const string refusal = """{"status":409,"code":"trip-write-upgrade-required"}""";
        await ProbeAsync(HttpMethod.Patch, PlanningPath, HttpStatusCode.Conflict, refusal, true);
        await ProbeAsync(HttpMethod.Patch, PlanningPath.Replace("/planning/", "/PlAnNiNg/", StringComparison.Ordinal) + "/",
            HttpStatusCode.Conflict, refusal, true);
        await ProbeAsync(HttpMethod.Post, "/uSeR/TrIp/DeLeTe/00000000-0000-0000-0000-000000000000/",
            HttpStatusCode.Conflict, refusal, true);
        if (mode != PlanningIngressPolicy.Capable)
        {
            await ProbeAsync(HttpMethod.Post, PlanningPath + "/receipt/operations", HttpStatusCode.Conflict, refusal, true);
            await ProbeAsync(HttpMethod.Patch, PlanningPath + "/receipt", HttpStatusCode.Conflict, refusal, true);
            await ProbeAsync(HttpMethod.Post, "/api/trip-lifecycle/web/trip-create/operations", HttpStatusCode.Conflict, refusal, true);
        }

        async Task ProbeAsync(HttpMethod method, string path, HttpStatusCode status, string expected, bool privateResponse)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Add("X-Wayfarer-Trip-Dispatch", "4");
            request.Headers.Add("X-Wayfarer-Verified-Trip-Ingress", "6");
            request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            var cache = response.Headers.CacheControl;
            if (response.StatusCode != status || cache?.NoStore != true || cache.Private != privateResponse
                || response.Content.Headers.ContentLength != expected.Length || await response.Content.ReadAsStringAsync(token) != expected)
                throw new UsageException("External ingress does not serve the verified Planning gate.");
        }
    }
}
