using System.Diagnostics;
using System.Security.Cryptography;

namespace WayfarerCtl;

/// <summary>Explicit stable bootstrap dispatch: select validated bytes, then invoke only the fixed retained operator filename.</summary>
public static class ReleaseDispatch
{
    /// <summary>Receipt recovery selects the exact original owner even when ordinary installation selection changes.</summary>
    public static ReleaseBundle Select(string root, bool resume)
    {
        ReleaseAuthority owner;
        if (resume)
            owner = RestoreReceipt.Load(root)?.Plan.OperatorOwner ?? throw new UsageException("Receipt has no retained operator owner; invoke its original operator explicitly.");
        else if (UninstallReceipt.Load(root) is { } uninstall)
        {
            _ = UninstallReceipt.State(root);
            owner = uninstall.Plan.OperatorOwner;
        }
        else if (UninstallPurgeTombstone.Load(root) is { } tombstone)
        {
            tombstone.RequireMatch(root, null);
            owner = tombstone.OperatorOwner;
        }
        else owner = TripDispatchIngress.PlanningOwner(root) ?? Deployment.Load(root).OperatorAuthority ?? throw new UsageException("Installation has not adopted a local release.");
        var bundle = ReleaseStore.Select(root, owner);
        ReleaseContract.RequireUse(bundle.Manifest, bundle.Manifest.Operator.Version);
        return bundle;
    }

    /// <summary>The stable executable is never replaced; retained children receive literal argv and inherited terminal streams.</summary>
    public static Task<int> RunAsync(string root, string[] args, CancellationToken token) =>
        RunAsync(root, args, token, null);

    /// <summary>Carry parent progress only until the child takes responsibility.</summary>
    internal static async Task<int> RunAsync(string root, string[] args, CancellationToken token, UpdateAdmission? admission)
    {
        if (args.Length == 0 || args[0] == "dispatch") throw new UsageException("dispatch requires one ordinary command.");
        var resume = args is ["restore", "--resume" or "--abort", ..];
        if (args is ["update", "--replace-release" or "--promote-planning", ..])
            throw new UsageException("Invoke replacement planning directly with the trusted target operator; do not dispatch through the installed operator.");
        if (resume && Guid.TryParse(args.ElementAtOrDefault(2), out var restoreOperation))
        {
            var restore = RestoreReceipt.Find(root, restoreOperation) ?? throw new UsageException("Missing restore owner.");
            var owner = restore.Plan.OperatorOwner ?? throw new UsageException("Receipt has no retained operator owner; invoke its original operator explicitly.");
            return await InvokeAsync(root, args, ReleaseStore.Select(root, owner), token);
        }
        var selected = UninstallReceipt.State(root) != UninstallState.None ? Select(root, false) :
            args is ["update", "--resume" or "--abort" or "--restore" or "--accept-plan", _]
            ? ReleaseStore.Select(root, args[1] == "--accept-plan"
                ? UpdatePreparation.Load(root, args[2]).OperatorOwner
                : (UpdateReceipt.Load(root) ?? throw new UsageException("Missing update owner.")).Plan.OperatorOwner)
            : Select(root, resume);
        return await InvokeAsync(root, args, selected, token, admission);
    }

    /// <summary>Execute only a validated retained owner; callers never overwrite the bootstrap or installed executable.</summary>
    private static async Task<int> InvokeAsync(string root, string[] args, ReleaseBundle selected, CancellationToken token, UpdateAdmission? admission = null)
    {
        admission?.Stage = "launch";
        var executable = Path.Combine(selected.Directory, "wayfarerctl");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--deployment-root");
        start.ArgumentList.Add(root);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.ToArray())
            if (key.StartsWith("DOTNET_", StringComparison.Ordinal) || key.StartsWith("CORECLR_", StringComparison.Ordinal) ||
                key.StartsWith("LD_", StringComparison.Ordinal)) start.Environment.Remove(key);
        using var process = Process.Start(start) ?? throw new IOException("Retained operator did not start.");
        admission?.Stage = "wait";
        admission?.Authorization = "unknown";
        // Cancellation of the bootstrap does not kill an operation owner during a durable transition.
        await process.WaitForExitAsync(token);
        admission?.Stage = "child-result";
        return process.ExitCode;
    }

    /// <summary>Pin the running executable to the selected release before ordinary mutation or new restore authorization.</summary>
    public static ReleaseAuthority? CurrentOwner(string root, Deployment config) => CurrentOwner(root, config, null);

    /// <summary>Use the same retained authority for hosted tests with a protected executable fixture.</summary>
    internal static ReleaseAuthority? CurrentOwner(string root, Deployment config, string? executable)
    {
        var retained = TripDispatchIngress.PlanningOwner(root);
        if (retained != null && config.OperatorAuthority != retained)
            throw new IOException("Deployment does not retain the Planning ingress owner.");
        if (config.OperatorAuthority is not { } owner) return null;
        var bundle = ReleaseStore.Select(root, owner);
        RequireExecutable(bundle, executable);
        return ReleaseAuthority.From(bundle);
    }

    /// <summary>Bind direct execution as well as dispatch to the retained executable's actual bytes.</summary>
    public static void RequireExecutable(ReleaseBundle bundle) => RequireExecutable(bundle, null);

    /// <summary>Validate the same protected path and SHA-256 contract for native execution and hosted executable fixtures.</summary>
    internal static void RequireExecutable(ReleaseBundle bundle, string? executable)
    {
        executable ??= Environment.ProcessPath ?? throw new IOException("Current operator path unavailable.");
        ProtectedFiles.SafePath(executable);
        using var file = File.OpenRead(executable);
        if (Convert.ToHexStringLower(SHA256.HashData(file)) != ReleaseAuthority.From(bundle).OperatorSha256)
            throw new IOException("Invoke the exact retained release operator through dispatch.");
    }

    /// <summary>New receipts cannot be resumed by an unrelated executable, even through a direct invocation.</summary>
    public static void RequireOwner(string root, RestorePlan plan)
    {
        var retained = TripDispatchIngress.PlanningOwner(root);
        if (retained != null && plan.OperatorOwner != retained)
            throw new IOException("Restore cannot change the retained Planning ingress owner.");
        if (plan.OperatorOwner is not { } owner) return; // Existing receipts retain their explicit recovery path.
        var bundle = ReleaseStore.Select(root, owner);
        var schema = plan.FromUpdate is { } operation ? UpdateReceipt.Find(root, operation)?.Plan.UpdateProtocol : 1;
        if (schema is null || !bundle.Manifest.Operator.RestoreReceiptSchemas.Contains(schema.Value))
            throw new IOException("Unsupported receipt owner.");
        RequireExecutable(bundle);
    }
}
