namespace WayfarerCtl;

/// <summary>One acceptance attempt. File visibility and child exit never attest to a completed durable save.</summary>
internal sealed class UpdateAdmission(bool parent)
{
    internal string Stage { get; set; } = parent ? "selection" : "setup";
    internal string Authorization { get; set; } = "before-save";
    internal bool CleanupFailed { get; set; }
    /// <summary>Sticky across probes even when subsequent work proceeds to acceptance.</summary>
    internal bool CleanupOnly { get; set; }
    internal int LockCode { get; set; }
    internal int? HelperExit { get; set; }
    internal string Exclusion { get; set; } = "unobserved";

    /// <summary>Only instrument explicit acceptance, including selection failures before the child exists.</summary>
    internal static UpdateAdmission? For(string[] args)
    {
        if (args is ["--deployment-root", _, ..]) args = args[2..];
        return args switch
        {
            ["dispatch", "update", "--accept-plan", _] => new(true),
            ["update", "--accept-plan", _] => new(false),
            _ => null
        };
    }

    /// <summary>Bracket the existing full persistence operation, including its final directory flush.</summary>
    internal void Authorize(string root, UpdateReceipt receipt)
    {
        Stage = "initial-save";
        Authorization = "unconfirmed";
        receipt.Save(root);
        Authorization = "completed";
        Stage = "execution";
    }

    /// <summary>Emit fixed vocabulary only. A lost wait leaves the retained child free to continue.</summary>
    internal void Report(ITerminal terminal, int code)
    {
        var role = parent ? "parent" : "owner";
        try
        {
            terminal.Error($"Update admission role={role} stage={Stage} authorization={Authorization} " +
                $"lock={Exclusion} errno={LockCode} helperExit={HelperExit?.ToString() ?? "unknown"} secondaryCleanup={CleanupFailed} cleanupOnly={CleanupOnly} exit={code}");
            if (code != 0)
                terminal.Error("Preserve evidence. Check status and doctor with the exact retained owner. " +
                    "Reconcile phase, possible writes and fencing before further action. A child may still be running.");
        }
        catch { /* Reporting cannot replace the operator outcome. */ }
    }
}
