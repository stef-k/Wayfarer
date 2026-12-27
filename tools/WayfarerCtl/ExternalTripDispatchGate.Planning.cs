using System.Net;

namespace WayfarerCtl;

internal static partial class ExternalTripDispatchGate
{
    private const string NoTrip = "00000000-0000-0000-0000-000000000000";
    private const string UpgradeRefusal = """{"status":409,"code":"trip-write-upgrade-required"}""";
    // MVC's conventional Trip form routes accept an optional id segment; Import is attribute-routed.
    private static readonly string[] LegacyLifecyclePosts =
    [
        "/User/Trip/Delete", "/User/Trip/Delete/" + NoTrip,
        "/User/Trip/Create", "/User/Trip/Create/" + NoTrip,
        "/User/Trip/Clone", "/User/Trip/Clone/" + NoTrip,
        "/User/Trip/Import",
        "/User/Trip/ToggleShareProgress", "/User/Trip/ToggleShareProgress/" + NoTrip,
        "/api/trip-compositions", "/api/trip-compositions/versions", "/api/trip-compositions/copy",
        "/api/trip-compositions/" + NoTrip + "/actions", "/api/trip-compositions/" + NoTrip + "/finish"
    ];
    private static readonly string[] ProtectedWebKinds =
        ["trip-create", "trip-delete", "clone", "version", "compose-start", "compose-apply", "compose-finish", "copy", "kml-import"];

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
        await ProbeAsync(HttpMethod.Patch, PlanningPath, HttpStatusCode.Conflict, UpgradeRefusal, true);
        await ProbeAsync(HttpMethod.Patch, PlanningPath.Replace("/planning/", "/PlAnNiNg/", StringComparison.Ordinal) + "/",
            HttpStatusCode.Conflict, UpgradeRefusal, true);
        // The conventional Delete action accepts mixed case, an optional id and a trailing slash together.
        await ProbeAsync(HttpMethod.Post, "/uSeR/TrIp/DeLeTe/" + NoTrip + "/", HttpStatusCode.Conflict, UpgradeRefusal, true);
        foreach (var path in LegacyLifecyclePosts) await RequirePostAliasesAsync(path);
        if (mode != PlanningIngressPolicy.Capable)
        {
            await ProbeAsync(HttpMethod.Post, PlanningPath + "/receipt/operations", HttpStatusCode.Conflict, UpgradeRefusal, true);
            await ProbeAsync(HttpMethod.Patch, PlanningPath + "/receipt", HttpStatusCode.Conflict, UpgradeRefusal, true);
            // Exercise additional Guid spellings and escaped aliases through the actual listener.
            await ProbeAsync(HttpMethod.Put, "/api/trips/places/%7B" + NoTrip + "%7D", HttpStatusCode.Conflict, UpgradeRefusal, true);
            await ProbeAsync(HttpMethod.Post, "/api/trips/compositions/" + Guid.Empty.ToString("N") + "/actions",
                HttpStatusCode.Conflict, UpgradeRefusal, true);
            foreach (var (method, path) in RecoveryWrites())
                await RequireAliasesAsync(method, path);
            foreach (var kind in ProtectedWebKinds)
            {
                await RequirePostAliasesAsync("/api/trip-lifecycle/web/" + kind + "/operations");
                await RequirePostAliasesAsync("/api/trip-lifecycle/web/" + kind + "/write");
            }
        }

        // A proxy can fence one spelling while forwarding another to the same MVC action.
        Task RequirePostAliasesAsync(string path) => RequireAliasesAsync(HttpMethod.Post, path);

        Task RequireAliasesAsync(HttpMethod method, string path) => Task.WhenAll(new[]
        {
            path, path.ToUpperInvariant(), path + "/",
            "/" + path[1..].Replace("/", "//", StringComparison.Ordinal) + "/"
        }.Select(alias => ProbeAsync(method, alias, HttpStatusCode.Conflict, UpgradeRefusal, true)));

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
                throw new UsageException($"External ingress does not serve the verified Planning gate for {method} {path}.");
        }
    }

    /// <summary>Exercise each independent fallback shape with impossible IDs and no credentials or body.</summary>
    private static IEnumerable<(HttpMethod Method, string Path)> RecoveryWrites()
    {
        const string trips = "/api/trips";
        const string trip = trips + "/" + NoTrip;
        yield return (HttpMethod.Put, trip);
        yield return (HttpMethod.Patch, EditorPath + "/metadata");
        foreach (var path in new[] { EditorPath + "/metadata/conditional", trip + "/conditional" })
        {
            yield return (HttpMethod.Patch, path);
            yield return (HttpMethod.Post, path + "/operations");
        }
        foreach (var collection in new[] { "regions", "places", "areas", "segments" })
        {
            var item = "/" + collection + "/" + NoTrip;
            yield return (HttpMethod.Put, trips + item);
            yield return (HttpMethod.Put, EditorPath + item);
            if (collection is "places" or "segments")
            {
                yield return (HttpMethod.Put, EditorPath + item + "/receipt");
                yield return (HttpMethod.Post, EditorPath + item + "/receipt/operations");
            }
            foreach (var path in new[] { EditorPath + item + "/conditional", trip + "/conditional" + item })
            {
                yield return (HttpMethod.Patch, path);
                yield return (HttpMethod.Patch, path + "/receipt");
                yield return (HttpMethod.Post, path + "/receipt/operations");
            }
        }
        var planning = trip + "/planning/place/" + NoTrip;
        yield return (HttpMethod.Patch, planning);
        yield return (HttpMethod.Patch, planning + "/receipt");
        yield return (HttpMethod.Post, planning + "/receipt/operations");
        yield return (HttpMethod.Post, trips + "/native/import");
        yield return (HttpMethod.Post, trips + "/compositions/" + NoTrip + "/actions");
        yield return (HttpMethod.Post, trips + "/copy");
        foreach (var kind in new[] { "compose-apply", "copy", "kml-import" })
        {
            yield return (HttpMethod.Post, "/api/trip-lifecycle/bearer/" + kind + "/operations");
            yield return (HttpMethod.Post, "/api/trip-lifecycle/bearer/" + kind + "/write");
        }
    }
}
