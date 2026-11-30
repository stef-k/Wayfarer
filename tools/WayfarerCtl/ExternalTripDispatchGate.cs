using System.Net;

namespace WayfarerCtl;

/// <summary>Checks the administrator's standing proxy policy over the actual public HTTPS origin before publishing loopback.</summary>
internal static partial class ExternalTripDispatchGate
{
    internal const string ProbePath = "/.well-known/wayfarer-trip-dispatch";
    private const string EditorPath = "/api/trips/00000000-0000-0000-0000-000000000000/editor";
    private const string SegmentPath = EditorPath + "/segments/00000000-0000-0000-0000-000000000000";
    private const string PlanningPath = EditorPath + "/planning/segment/00000000-0000-0000-0000-000000000000";

    /// <summary>Use the declared public origin with standard TLS validation and no redirect or intermediary proxy.</summary>
    internal static async Task VerifyAsync(Deployment config, bool capable, CancellationToken token)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://" + config.Hostname), Timeout = TimeSpan.FromSeconds(10) };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try { await VerifyAsync(client, capable, deadline.Token); }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new UsageException("External Trip ingress cannot be verified over the configured HTTPS origin.");
        }
    }

    /// <summary>Requires live refusal of legacy first sends and, in closed mode, of marked writes to the old writer.</summary>
    internal static async Task VerifyAsync(HttpClient client, bool capable, CancellationToken token)
    {
        await RequireAsync(client, HttpMethod.Get, ProbePath, HttpStatusCode.OK, Mode(capable), "3", token);
        const string refusal = """{"status":409,"code":"trip-write-upgrade-required"}""";
        foreach (var (method, path) in new[] { (HttpMethod.Post, EditorPath + "/segments"), (HttpMethod.Put, SegmentPath),
            (HttpMethod.Delete, SegmentPath), (HttpMethod.Put, EditorPath + "/segments/order"),
            (HttpMethod.Patch, SegmentPath + "/conditional"), (HttpMethod.Patch, PlanningPath) })
            await RequireAsync(client, method, path, HttpStatusCode.Conflict, refusal, "3", token);
        if (!capable)
            await RequireAsync(client, HttpMethod.Patch, PlanningPath, HttpStatusCode.Conflict, refusal, "4", token);
    }

    /// <summary>Identifies the exact expected policy without depending on the application being reachable.</summary>
    internal static string Mode(bool capable) => capable ? "wayfarer-trip-dispatch-v4" : "wayfarer-trip-dispatch-closed";

    /// <summary>Use uncredentialed, impossible target identities and accept only the bounded proxy-owned response.</summary>
    private static async Task RequireAsync(HttpClient client, HttpMethod method, string path, HttpStatusCode status,
        string expected, string dispatch, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Wayfarer-Trip-Dispatch", dispatch);
        request.Headers.Add("X-Wayfarer-Verified-Trip-Ingress", "4");
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != status || response.Content.Headers.ContentLength != expected.Length ||
            await response.Content.ReadAsStringAsync(token) != expected)
            throw new UsageException("External Trip ingress is not serving the required gate response. " +
                "Install the matching gate before retrying.");
    }
}
