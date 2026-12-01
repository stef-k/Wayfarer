using System.Text.Json;
using WayfarerRecovery;

namespace WayfarerCtl;

internal static partial class TripDispatchIngress
{
    private const string PlanningOwnerName = "trip-dispatch-planning-owner.json";

    /// <summary>Recognizes only the exact verified floor marker and refuses broken marker state.</summary>
    internal static bool HasPlanningFloor(string root)
    {
        var path = Path.Combine(root, FloorName);
        if (!Exists(path)) return false;
        ProtectedFiles.Check(path, 0);
        if (new FileInfo(path).Length != 2) throw new IOException("Invalid durable Trip ingress floor.");
        return File.ReadAllText(path) switch
        {
            "4\n" => false,
            "5\n" => true,
            _ => throw new IOException("Invalid durable Trip ingress floor.")
        };
    }

    /// <summary>Incomplete promotion artifacts cannot be mistaken for an uninitialized installation.</summary>
    private static bool HasPlanningStaging(string root) => Exists(Path.Combine(root, PlanningOwnerName))
        || Exists(Path.Combine(root, FloorName + ".planning"))
        || PlanningIngressPolicy.Modes.Any(mode => Exists(PlanningPolicyPath(root, mode)));

    /// <summary>The retained target owner is durable even if the application, database or installation is replaced.</summary>
    internal static ReleaseAuthority? PlanningOwner(string root)
    {
        if (!HasPlanningFloor(root)) return null;
        var path = Path.Combine(root, PlanningOwnerName);
        ProtectedFiles.Check(path, 0);
        if (new FileInfo(path).Length > 2048) throw new IOException("Planning ingress owner exceeds its bound.");
        var owner = JsonSerializer.Deserialize<ReleaseAuthority>(File.ReadAllText(path), ArchiveContract.Json)
            ?? throw new IOException("Planning ingress owner is missing.");
        var bundle = ReleaseStore.Select(root, owner);
        RequirePlanningOperator(bundle.Manifest);
        return owner;
    }

    /// <summary>Requires the exact floor-five pairing and receipt support advertised by the target.</summary>
    internal static void RequirePlanningOperator(ReleaseManifest manifest)
    {
        RequireOperator(manifest);
        if (!PlanningIngressPolicy.Supports(manifest) || manifest.Operator.Version != manifest.Application.CompiledVersion ||
            Version.Parse(manifest.Operator.MinimumVersion) < Version.Parse(PlanningIngressPolicy.Minimum))
            throw new UsageException("Target lacks the exact Planning ingress operator authority.");
    }

    /// <summary>Commits policy and owner under the host lock after the old writer has been fenced and drained.</summary>
    internal static async Task PromotePlanningAsync(string root, Deployment config, ReleaseBundle owner, CancellationToken token)
    {
        RequirePlanningOperator(owner.Manifest);
        ReleaseDispatch.RequireExecutable(owner);
        var authority = ReleaseAuthority.From(owner);
        if (HasPlanningFloor(root))
        {
            if (PlanningOwner(root) != authority) throw new IOException("Planning ingress owner changed.");
            return;
        }
        if (config.Mode == "managed")
        {
            foreach (var mode in PlanningIngressPolicy.Modes)
                VerifyOrCreate(root, mode + ".Caddyfile", PlanningIngressPolicy.Render(mode), create: true);
        }
        else
        {
            var manifest = ReleaseStore.Select(root, config.Release!).Manifest;
            await ExternalTripDispatchGate.VerifyPlanningAsync(config, PlanningIngressPolicy.Mode(manifest), token);
        }

        VerifyOrCreate(root, PlanningOwnerName, JsonSerializer.Serialize(authority), create: true);
        var staged = Path.Combine(root, FloorName + ".planning");
        VerifyOrCreate(root, Path.GetFileName(staged), "5\n", create: true);
        File.Move(staged, Path.Combine(root, FloorName), true);
        using var directory = new SafeDirectory(root);
        directory.Flush();
    }

    /// <summary>Checks the exact fallback before starting or exposing any restored writer.</summary>
    private static async Task<string?> PreparePlanningAsync(string root, Deployment config, ReleaseManifest? manifest,
        CancellationToken token)
    {
        var owner = PlanningOwner(root);
        if (config.OperatorAuthority != owner)
            throw new IOException("Deployment does not retain the Planning ingress owner.");
        var mode = PlanningIngressPolicy.Mode(manifest);
        if (mode == PlanningIngressPolicy.Capable) RequirePlanningOperator(manifest!);
        if (config.Mode == "managed")
        {
            var path = PlanningPolicyPath(root, mode);
            Check(path, PlanningIngressPolicy.Render(mode));
            return path;
        }
        await ExternalTripDispatchGate.VerifyPlanningAsync(config, mode, token);
        return null;
    }

    /// <summary>Corroborates the running managed proxy after the exact bind starts.</summary>
    internal static Task VerifyActivePlanningAsync(string root, Deployment config, CancellationToken token)
    {
        if (config.Mode != "managed" || !HasPlanningFloor(root)) return Task.CompletedTask;
        var manifest = config.Release is { } authority ? ReleaseStore.Select(root, authority).Manifest : null;
        return ExternalTripDispatchGate.VerifyPlanningAsync(config, PlanningIngressPolicy.Mode(manifest), token);
    }

    /// <summary>Retains exact managed policy bytes and overlays if this installation has managed ingress.</summary>
    private static void RetainPlanningPolicy(string root, string mode, List<string> files)
    {
        var policy = PlanningPolicyPath(root, mode);
        var overlay = Path.ChangeExtension(policy, ".yaml");
        if (!Exists(policy) && !Exists(overlay)) return;
        Check(policy, PlanningIngressPolicy.Render(mode));
        files.Add(Path.GetFileName(policy));
        if (!Exists(overlay)) return;
        Check(overlay, "services:\n  caddy:\n" + OverlayMount(policy));
        files.Add(Path.GetFileName(overlay));
    }

    /// <summary>Recognizes a retained floor-five bind, including a stopped fallback during recovery.</summary>
    private static bool IsPlanningConfig(string root, string? source)
    {
        foreach (var mode in PlanningIngressPolicy.Modes)
        {
            if (source != PlanningPolicyPath(root, mode)) continue;
            _ = PlanningOwner(root);
            Check(source, PlanningIngressPolicy.Render(mode));
            return true;
        }
        return false;
    }

    /// <summary>Each floor-five mode has its own immutable bind path.</summary>
    private static string PlanningPolicyPath(string root, string mode) => Path.Combine(root, mode + ".Caddyfile");
}
