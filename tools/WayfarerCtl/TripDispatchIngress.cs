using System.Text.Json;
using WayfarerRecovery;

namespace WayfarerCtl;

/// <summary>Retains the Segment and Planning ingress floor outside application releases and restored database state.</summary>
internal static class TripDispatchIngress
{
    private const string BasisMigration = "20261129120000_SegmentProviderDurationBasis";
    private const string FloorName = "trip-dispatch-minimum";
    private const string CapableName = "trip-dispatch-v4.Caddyfile";
    private const string ClosedName = "trip-dispatch-closed.Caddyfile";

    /// <summary>Requires the verified release's receipt-capable application and migration before advertising version 4.</summary>
    internal static bool Capable(string root, Deployment deployment) => deployment.Release != null &&
        ReleaseStore.Select(root, deployment.Release).Manifest.Application.Migrations.Contains(BasisMigration, StringComparer.Ordinal);

    /// <summary>Installs or verifies the durable fence after quiescence and before public service startup.</summary>
    internal static string? Prepare(string root, Deployment config, bool restore = false)
    {
        var capable = Capable(root, config);
        var floor = Path.Combine(root, FloorName);
        var retained = Exists(floor) || Exists(Path.Combine(root, CapableName)) || Exists(Path.Combine(root, ClosedName));
        if (!capable && !restore && !retained) return null;
        if (config.Mode != "managed")
            throw new IOException("Cannot verify the durable Trip ingress fence on the external exposure path.");
        Install(root, ClosedName, Render(capable: false));
        Install(root, CapableName, Render(capable: true));
        Install(root, FloorName, "4\n");
        return Path.Combine(root, capable ? CapableName : ClosedName);
    }

    /// <summary>Overrides only the managed configuration bind mount and preserves proxy/TLS service identity.</summary>
    internal static string OverlayMount(string? path) => path == null ? "" :
        "    volumes:\n      - type: bind\n        source: " + JsonSerializer.Serialize(path) +
        "\n        target: /etc/caddy/Caddyfile\n        read_only: true\n        bind:\n          create_host_path: false\n";

    /// <summary>Recognizes a provably protected proxy configuration retained from an earlier activation.</summary>
    internal static bool IsRetainedConfig(string root, string? source)
    {
        var capable = source == Path.Combine(root, CapableName);
        if (!capable && source != Path.Combine(root, ClosedName)) return false;
        Check(Path.Combine(root, FloorName), "4\n");
        Check(source!, Render(capable));
        return true;
    }

    /// <summary>Applies the closed legacy policy before routing to an incapable restored node.</summary>
    internal static string Render(bool capable)
    {
        var refusal = capable ? "" : """
            @held {
                method POST PUT PATCH DELETE
                path_regexp trip_dispatch (?i)^/api/trips/[^/]+/editor/(segments|planning)(/|$)
            }
            respond @held `{"status":409,"code":"trip-write-upgrade-required"}` 409
            """;
        var signal = capable ? "X-Wayfarer-Verified-Trip-Ingress 4" : "-X-Wayfarer-Verified-Trip-Ingress";
        return """
            {$PUBLIC_HOST} {
                route {
            """ + "\n" + refusal + "\n" + $$"""
                    reverse_proxy wayfarer:8080 {
                        header_up {{signal}}
                    }
                }
            }
            """ + "\n";
    }

    /// <summary>Persists exact policy bytes and fsyncs the directory before any mount can use the policy.</summary>
    private static void Install(string root, string name, string value)
    {
        var path = Path.Combine(root, name);
        if (!Exists(path)) ProtectedFiles.Create(path, value);
        Check(path, value);
        using var directory = new SafeDirectory(root);
        directory.Flush();
    }

    /// <summary>Fails closed for modified, untrusted or unreadable policy artifacts.</summary>
    private static void Check(string path, string value)
    {
        ProtectedFiles.Check(path, 0);
        if (File.ReadAllText(path) != value) throw new IOException("Durable Trip ingress policy differs from the verified fence.");
    }

    /// <summary>Recognizes invalid symlink residue so it cannot be mistaken for an uninitialized fence.</summary>
    private static bool Exists(string path) => Path.Exists(path) || new FileInfo(path).LinkTarget != null;
}
