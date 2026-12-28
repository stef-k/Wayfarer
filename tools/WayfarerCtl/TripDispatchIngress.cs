using System.Text.Json;
using WayfarerRecovery;

namespace WayfarerCtl;

/// <summary>Retains the Segment and Planning ingress floor outside application releases and restored database state.</summary>
internal static partial class TripDispatchIngress
{
    internal const string BasisMigration = "20261129120000_SegmentProviderDurationBasis";
    internal const string MinimumOperator = "1.9.23";
    private const string FloorName = "trip-dispatch-minimum";
    private const string CapableName = "trip-dispatch-v4.Caddyfile";
    private const string ClosedName = "trip-dispatch-closed.Caddyfile";

    /// <summary>The exact release's migration inventory identifies receipt-capable application bytes.</summary>
    internal static bool Capable(ReleaseManifest manifest) =>
        manifest.Application.Migrations.Contains(BasisMigration, StringComparer.Ordinal);

    /// <summary>Rejects manifests that could admit a pre-cutover executable or lack cutover recovery.</summary>
    internal static void RequireOperator(ReleaseManifest manifest)
    {
        if (!Capable(manifest) || Version.Parse(manifest.Operator.MinimumVersion) < Version.Parse(MinimumOperator) ||
            !manifest.Operator.UpdateReceiptSchemas.Contains(3) || !manifest.Operator.RestoreReceiptSchemas.Contains(3))
            throw new UsageException("Release lacks the required Trip dispatch cutover operator and recovery protocols.");
    }

    /// <summary>Partial or invalid policy residue also forbids falling back to the release's original proxy.</summary>
    internal static bool Retained(string root) => new[] { FloorName, CapableName, ClosedName,
        Path.ChangeExtension(CapableName, ".yaml"), Path.ChangeExtension(ClosedName, ".yaml") }
        .Any(name => Exists(Path.Combine(root, name))) || HasPlanningStaging(root);

    /// <summary>Only a capable forward release may own a deployment after this origin installed its floor.</summary>
    internal static void RequireForwardTarget(string root, Deployment current, ReleaseManifest target)
    {
        if (HasPlanningFloor(root) || PlanningIngressPolicy.Supports(target))
            RequirePlanningOperator(target);
        if ((current.IngressOperator is not null || Retained(root)) && !Capable(target))
            throw new UsageException("This origin requires a Trip dispatch v4 target release.");
    }

    /// <summary>Preserves this origin's exact policy across local data purge and subsequent fresh setup.</summary>
    internal static string[] RetainedFiles(string root)
    {
        if (!Retained(root)) return [];
        var planning = HasPlanningFloor(root);
        if (!planning) Check(Path.Combine(root, FloorName), "4\n");
        var retained = new List<string> { FloorName };
        foreach (var name in new[] { ClosedName, CapableName })
        {
            var path = Path.Combine(root, name);
            if (!Exists(path)) continue;
            Check(path, Render(name == CapableName));
            retained.Add(name);
            var overlay = Path.ChangeExtension(name, ".yaml");
            if (Exists(Path.Combine(root, overlay)))
            {
                _ = IsRetainedOverlay(root, "," + Path.Combine(root, overlay));
                retained.Add(overlay);
            }
        }
        if (planning)
        {
            _ = PlanningOwner(root);
            retained.Add(PlanningOwnerName);
            foreach (var mode in PlanningIngressPolicy.Modes)
                RetainPlanningPolicy(root, mode, retained);
        }
        else if (HasPlanningStaging(root))
            throw new IOException("Incomplete Planning ingress promotion.");
        return retained.ToArray();
    }

    /// <summary>Verifies the protected floor before public exposure. Only activation may initialize a new floor.</summary>
    internal static async Task<string?> PrepareAsync(string root, Deployment config, CancellationToken token, bool initialize = true,
        bool fresh = false, string? executable = null)
    {
        var manifest = config.Release is { } release ? ReleaseStore.Select(root, release).Manifest : null;
        if (HasPlanningFloor(root))
            return await PreparePlanningAsync(root, config, manifest, token);
        var floor = Path.Combine(root, FloorName);
        if (manifest is not null && PlanningIngressPolicy.Supports(manifest))
        {
            // Only initial setup and clean-host restore may finish their own immutable staged files.
            if (!fresh || !initialize || Exists(floor) || config.IngressOperator is not null)
                throw new IOException("Planning writer requires a completed floor-five promotion.");
            var bundle = ReleaseStore.Select(root, config.Release!);
            await PromotePlanningAsync(root, config, bundle, token, executable);
            return await PreparePlanningAsync(root, config, manifest, token);
        }
        if (HasPlanningStaging(root) || config.IngressOperator is { } owner &&
            PlanningIngressPolicy.Supports(ReleaseStore.Select(root, owner).Manifest))
            throw new IOException("Incomplete Planning ingress promotion.");
        var capable = manifest is not null && Capable(manifest);
        if (!capable && config.IngressOperator is null && !Retained(root)) return null;

        if (!initialize || Exists(floor)) Check(floor, "4\n");
        string? policy = null;
        if (config.Mode == "managed")
        {
            VerifyOrCreate(root, ClosedName, Render(capable: false), initialize && !Exists(floor));
            VerifyOrCreate(root, CapableName, Render(capable: true), initialize && !Exists(floor));
            policy = Path.Combine(root, capable ? CapableName : ClosedName);
        }
        else
            await ExternalTripDispatchGate.VerifyAsync(config, capable, token);

        VerifyOrCreate(root, FloorName, "4\n", initialize);
        return policy;
    }

    /// <summary>Overrides only the managed configuration bind mount and preserves proxy/TLS service identity.</summary>
    internal static string OverlayMount(string? path) => path == null ? "" :
        "    volumes:\n      - type: bind\n        source: " + JsonSerializer.Serialize(path) +
        "\n        target: /etc/caddy/Caddyfile\n        read_only: true\n        bind:\n          create_host_path: false\n";

    /// <summary>Writes the fixed ingress-only overlay used by setup and ordinary lifecycle operations.</summary>
    internal static string Overlay(string root, string policy)
    {
        var name = Path.GetFileNameWithoutExtension(policy) + ".yaml";
        VerifyOrCreate(root, name, "services:\n  caddy:\n" + OverlayMount(policy), create: true);
        return Path.Combine(root, name);
    }

    /// <summary>Corroborates the exact ingress-only Compose input when inventorying a recreated proxy.</summary>
    internal static bool IsRetainedOverlay(string root, string suffix)
    {
        foreach (var (name, capable) in new[] { (CapableName, true), (ClosedName, false) })
        {
            var overlay = Path.ChangeExtension(name, ".yaml");
            if (suffix != "," + Path.Combine(root, overlay)) continue;
            var policy = Path.Combine(root, name);
            if (!HasPlanningFloor(root)) Check(Path.Combine(root, FloorName), "4\n");
            Check(policy, Render(capable));
            Check(Path.Combine(root, overlay), "services:\n  caddy:\n" + OverlayMount(policy));
            return true;
        }
        foreach (var mode in PlanningIngressPolicy.Modes)
        {
            var overlay = Path.Combine(root, mode + ".yaml");
            if (suffix != "," + overlay) continue;
            var policy = PlanningPolicyPath(root, mode);
            if (!IsRetainedConfig(root, policy)) return false;
            Check(overlay, "services:\n  caddy:\n" + OverlayMount(policy));
            return true;
        }
        return false;
    }

    /// <summary>Recognizes only exact and protected retained configuration bytes from the verified floor.</summary>
    internal static bool IsRetainedConfig(string root, string? source)
    {
        var capable = source == Path.Combine(root, CapableName);
        if (!capable && source != Path.Combine(root, ClosedName))
            return HasPlanningFloor(root) && IsPlanningConfig(root, source);
        if (!HasPlanningFloor(root)) Check(Path.Combine(root, FloorName), "4\n");
        Check(source!, Render(capable));
        return true;
    }

    /// <summary>Renders the same write refusal for managed and administrator-operated Caddy ingress.</summary>
    internal static string Render(bool capable, bool external = false)
    {
        var refusal = capable ? """
            @legacySegment {
                method POST PUT PATCH DELETE
                path_regexp legacy_segment (?i)^/api/trips/[^/]+/editor/segments(/[^/]+(/conditional)?)?/?$
                not path_regexp protected_create (?i)^/api/trips/[^/]+/editor/segments/receipt/?$
            }
            respond @legacySegment `{"status":409,"code":"trip-write-upgrade-required"}` 409
            @legacyPlanning {
                method PATCH
                path_regexp legacy_planning (?i)^/api/trips/[^/]+/editor/planning(/|$)
                not header X-Wayfarer-Trip-Dispatch 4
            }
            respond @legacyPlanning `{"status":409,"code":"trip-write-upgrade-required"}` 409
            """ : """
            @held {
                method POST PUT PATCH DELETE
                path_regexp trip_dispatch (?i)^/api/trips/[^/]+/editor/(segments|planning)(/|$)
            }
            respond @held `{"status":409,"code":"trip-write-upgrade-required"}` 409
            """;
        var signal = capable ? "X-Wayfarer-Verified-Trip-Ingress 4" : "-X-Wayfarer-Verified-Trip-Ingress";
        var proof = external ? $"    respond {ExternalTripDispatchGate.ProbePath} \"{ExternalTripDispatchGate.Mode(capable)}\" 200\n" : "";
        var upstream = external ? "{$WAYFARER_UPSTREAM}" : "wayfarer:8080";
        return """
            {$PUBLIC_HOST} {
                route {
            """ + "\n" + proof + refusal + "\n" + $$"""
                    reverse_proxy {{upstream}} {
                        header_up {{signal}}
                    }
                }
            }
            """ + "\n";
    }

    /// <summary>Persists exact policy bytes and fsyncs the directory before any mount can use the policy.</summary>
    private static void VerifyOrCreate(string root, string name, string value, bool create)
    {
        var path = Path.Combine(root, name);
        if (create && !Exists(path))
        {
            ProtectedFiles.Create(path, value);
            using var directory = new SafeDirectory(root);
            directory.Flush();
        }
        Check(path, value);
    }

    /// <summary>Fails closed for modified, missing, unreadable or untrusted policy artifacts.</summary>
    private static void Check(string path, string value)
    {
        ProtectedFiles.Check(path, 0);
        if (new FileInfo(path).Length != System.Text.Encoding.UTF8.GetByteCount(value) || File.ReadAllText(path) != value)
            throw new IOException("Durable Trip ingress policy differs from the verified fence.");
    }

    /// <summary>Recognizes invalid symlink residue so it cannot be mistaken for an uninitialized fence.</summary>
    private static bool Exists(string path) => Path.Exists(path) || new FileInfo(path).LinkTarget != null;
}
