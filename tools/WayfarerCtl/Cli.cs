using System.Reflection;

namespace WayfarerCtl;

/// <summary>Dispatches validated commands; menus re-enter this same handler path.</summary>
public sealed class Cli(IProcessRunner runner, ITerminal terminal)
{
    /// <summary>Hosted tests bind protected fixture bytes; native invocation uses the actual process executable.</summary>
    internal string? ExecutablePath { get; init; }

    /// <summary>Observe durable purge publication and cleanup for hosted fault injection without changing product decisions.</summary>
    internal Action<string>? PurgeCheckpoint { get; init; }

    /// <summary>Translate failures without printing potentially secret-bearing exception/child text.</summary>
    public async Task<int> RunAsync(string[] args, CancellationToken token = default)
    {
        var admission = UpdateAdmission.For(args);
        var code = await TranslateAsync(args, admission, token);
        admission?.Report(terminal, code);
        return code;
    }

    /// <summary>Retain the command's established exit mapping independently of diagnostic reporting.</summary>
    private async Task<int> TranslateAsync(string[] args, UpdateAdmission? admission, CancellationToken token)
    {
        try { return await DispatchAsync(args, admission, token); }
        catch (System.Text.Json.JsonException) { return Fail("Invalid installation JSON configuration; restore the trusted non-secret identity.", 2); }
        catch (AcquisitionException e) { return Fail(e.Message + "\n" + e.NextAction, 1); }
        catch (UsageException e) { return Fail(e.Message, 2); }
        catch (OperationCanceledException) { return Fail("Cancellation requested. State retained; use status/doctor to confirm worker and operation state before retrying.", 1); }
        catch (Exception) { return Fail("Operation failed. State retained; check Docker access, protected configuration and doctor.", 1); }

        int Fail(string message, int code)
        {
            try { terminal.Error(message); }
            catch { /* Preserve exit status even if the terminal has disconnected. */ }
            return code;
        }
    }

    /// <summary>Gate intentional uninstall before ordinary dispatch; mutations select deployment/executable authority under host exclusion.</summary>
    private async Task<int> DispatchAsync(string[] args, UpdateAdmission? admission, CancellationToken token)
    {
        var root = "/etc/wayfarer";
        if (args is ["--deployment-root", var selected, ..])
        {
            if (!Path.IsPathFullyQualified(selected) || selected.IndexOfAny(['\n', '\r', '$', '"', '\'', '`']) >= 0)
                throw new UsageException("--deployment-root requires a literal absolute path.");
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
            args = args[2..];
        }
        if (args.Length == 0)
        {
            if (terminal.Interactive) return await MenuAsync(root, token);
            terminal.Write(Help.Text("")); return 0;
        }
        if (args[0] == "help" || args[^1] is "--help" or "-h")
        {
            var context = args[0] == "help" ? string.Join(' ', args[1..]) : string.Join(' ', args[..^1]);
            terminal.Write(Help.Text(context)); return 0;
        }
        if (args is ["version"])
        {
            terminal.Write("wayfarerctl " + typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion +
                "\nDeployed Wayfarer: use status (independent image identity)."); return 0;
        }
        if (args is ["release", "protocol"])
        {
            if (UninstallReceipt.State(root) == UninstallState.Purged)
                throw new UsageException("Wayfarer was intentionally purged; use fresh wayfarerctl setup.");
            terminal.Write(System.Text.Json.JsonSerializer.Serialize(ReleaseContract.CurrentOperator));
            return 0;
        }
        ValidateCommand(args);
        if (args is ["ingress-policy", var mode]) return RenderIngress(mode);
        if (args[0] == "uninstall") UninstallOptions.Parse(args[1..]).CheckInteraction(terminal.Interactive);
        if (args[0] != "dispatch" && UninstallReceipt.State(root) == UninstallState.Purged)
        {
            if (args[0] == "setup" && !args.Contains("--resume"))
                return await new Setup(runner, terminal).RunAsync(root, args[1..], token);
            if (args is not ["uninstall", "--accept-plan", _])
                return new UninstallCommands(runner, terminal) { ExecutablePath = ExecutablePath }.Purged(root, args[0]);
        }
        if (args[0] is not ("dispatch" or "uninstall") && UninstallReceipt.Load(root) is { } uninstall)
        {
            ProtectedFiles.RequireRoot();
            if (uninstall.Phase == UninstallPhase.Preserved)
                return await new UninstallCommands(runner, terminal) { ExecutablePath = ExecutablePath }.PreservedAsync(root, args[0], token);
            if (args[0] is "status" or "doctor")
            {
                terminal.Write($"Uninstall {uninstall.Plan.Operation:D}; phase={uninstall.Phase}; accepted plan={uninstall.PlanHash}. " +
                    $"Replay wayfarerctl uninstall --accept-plan {uninstall.PlanHash}.");
                return 1;
            }
            UninstallReceipt.RequireActive(root);
        }
        // Setup owns native/root preflight diagnostics and its retry-versus-resume boundary.
        if (args[0] == "setup") return await new Setup(runner, terminal).RunAsync(root, args[1..], token);
        Preflight.Platform();
        if (args is ["release", "inspect" or "target" or "corroborate" or "unpack", ..])
            return await new ReleaseCommands(runner, terminal).RunAsync(root, args[1..], token);
        ProtectedFiles.RequireRoot();
        if (args[0] == "dispatch") return await ReleaseDispatch.RunAsync(root, args[1..], token, admission);
        if (args[0] == "uninstall")
            return await new UninstallCommands(runner, terminal) { ExecutablePath = ExecutablePath, PurgeCheckpoint = PurgeCheckpoint }.RunAsync(root, args[1..], token);
        if (args[0] == "release") return await new ReleaseCommands(runner, terminal).RunAsync(root, args[1..], token);
        if (args[0] == "update") return await new UpdateCommands(runner, terminal) { Admission = admission }.RunAsync(root, args[1..], token);
        if (args[0] == "restore") return await new RestoreCommands(runner, terminal).RunAsync(root, args[1..], token);
        if (args[0] is "status" or "doctor" && ReportIntent(root)) return 1;
        if (args[0] is "status" or "doctor")
            return await new Diagnostics(runner, terminal).RunAsync(root, Deployment.Load(root), args[0] == "doctor", token);
        if (File.Exists(Path.Combine(root, "backup-transition.json")) && args is not ["backup", "configure", "--recover"])
            throw new UsageException("Interrupted backup configuration; run backup configure --recover before mutation.");
        RestoreReceipt.RequireResolved(root);
        UpdateReceipt.RequireResolved(root);
        // Validate host path safety without selecting deployment authority before opening the lock inode.
        ProtectedFiles.SafePath(root);
        ProtectedFiles.Check(root, 0, directory: true);
        Deployment.CheckSecrets(root);
        await new Preflight(runner).DockerAsync(token);
        UninstallReceipt.RequireActive(root);
        if (args[0] == "logs") return await LogsAsync(root, Deployment.Load(root), args[1..], token);
        using var operationLock = Setup.Lock(root);
        UninstallReceipt.RequireActive(root);
        RestoreReceipt.RequireResolved(root);
        UpdateReceipt.RequireResolved(root);
        if (File.Exists(Path.Combine(root, "backup-transition.json")) && args is not ["backup", "configure", "--recover"])
            throw new UsageException("Interrupted backup configuration; run backup configure --recover before mutation.");
        if (!InstallationCompletion.IsComplete(root))
            throw new UsageException("Setup incomplete; follow interrupted-setup recovery before lifecycle/user operations.");
        var config = Deployment.Load(root);
        // A retained child dispatched before an update must not mutate the newly selected release.
        try { _ = ReleaseDispatch.CurrentOwner(root, config, ExecutablePath); }
        catch (IOException) { throw new UsageException("Active release operator could not be verified; retry this command through stable dispatch."); }
        Deployment.CheckSecrets(root);
        if (args[0] is "backup" or "backups" or "verify-backup")
            return await new BackupCommands(runner, terminal).RunAsync(root, config, args, token);
        using var recovery = config.Backup is not null ? new WayfarerRecovery.RecoveryLock(Path.Combine(root, "recovery-control/recovery.lock")) : null;
        if (File.Exists(Path.Combine(root, "recovery-control/host-operation.json"))) throw new IOException("Unresolved recovery operation.");
        if (args[0] == "user") return await UserAsync(root, config, args, token);
        return await new DeploymentLifecycle(runner, terminal).RunAsync(root, config, args[0], token);
    }

    /// <summary>Report both sides of an unresolved ownership handoff before ordinary deployment loading can reject transition state.</summary>
    private bool ReportIntent(string root)
    {
        var unresolved = false;
        if (UpdateReceipt.Load(root) is { } update)
        {
            terminal.Write($"Update: {update.Plan.Operation:D}; phase: {update.Phase}; migration possible: {update.MigrationPossible}; " +
                $"writes possible: {update.WritesPossible}; restore: {update.RestoreOperation}; recovered by restore: {update.RestoreAccepted}.");
            unresolved = !update.Resolved;
        }
        if (RestoreReceipt.Load(root) is { } restore)
        {
            terminal.Write($"Restore: {restore.Plan.Operation:D}; phase: {restore.Phase}; writes possible: {restore.WritesPossible}.");
            unresolved |= restore.Phase is not (RestorePhase.Accepted or RestorePhase.Aborted);
        }
        return unresolved;
    }

    /// <summary>Prints the exact retained policy for an administrator-operated ingress.</summary>
    private int RenderIngress(string mode)
    {
        terminal.Write((mode switch
        {
            "planning" => PlanningIngressPolicy.Render(PlanningIngressPolicy.Capable, external: true),
            "segment-only" => PlanningIngressPolicy.Render(PlanningIngressPolicy.SegmentOnly, external: true),
            "planning-closed" => PlanningIngressPolicy.Render(PlanningIngressPolicy.Closed, external: true),
            _ => TripDispatchIngress.Render(mode == "capable", external: true)
        }).TrimEnd());
        return 0;
    }

    /// <summary>Validate all direct argument forms before touching deployment state.</summary>
    public static void ValidateCommand(string[] args)
    {
        if (args is ["version"] or ["release", "protocol"] or ["help"] or ["ingress-policy", "capable" or "closed" or "planning" or "segment-only" or "planning-closed"]) return;
        if (args is ["dispatch", ..] && args.Length > 1 && args[1] != "dispatch") { ValidateCommand(args[1..]); return; }
        if (args is ["release", ..]) { ReleaseCommands.Validate(args[1..]); return; }
        if (args is ["update", ..]) { UpdateOptions.Parse(args[1..]); return; }
        if (args is ["restore", ..]) { RestoreOptions.Parse(args[1..]); return; }
        if (args is ["uninstall", ..]) { UninstallOptions.Parse(args[1..]); return; }
        if (args is ["backup", "configure", ..]) { BackupConfiguration.Options(args[2..]); return; }
        if (args is ["backup"] or ["backup", "--quiesced"] or ["backups"] or ["verify-backup"]) return;
        if (args is ["verify-backup", var archive] && archive.Length < 256 && archive.StartsWith("wayfarer-recovery-v1_") &&
            archive.EndsWith(".tar") && !archive.Any(c => char.IsControl(c) || c is '/' or '\\' or ':')) return;
        if (args is ["setup", ..]) { Setup.Options(args[1..]); return; }
        if (args is ["status" or "doctor" or "start" or "stop" or "restart"]) return;
        if (args is ["logs", ..]) { LogOptions(args[1..]); return; }
        if (args is ["user", "find", var identity] && ValidIdentity(identity)) return;
        if (args is ["user", "reset-password", var name] && ValidIdentity(name)) return;
        if (args is ["user", "reset-password", var user, "--password-stdin"] && ValidIdentity(user)) return;
        var hint = args[0] == "user" ? "user" : Help.Commands.ContainsKey(args[0]) ? args[0] : "";
        throw new UsageException($"Invalid command/options. Use 'wayfarerctl help {hint}'.");
    }

    private static bool ValidIdentity(string value) => value.Length is > 0 and <= 256 && !value.StartsWith('-') && !value.Any(char.IsControl);

    /// <summary>The menu supplies command arguments only, keeping maintenance logic in common handlers.</summary>
    private async Task<int> MenuAsync(string root, CancellationToken token)
    {
        var entries = new[] { "setup", "status", "doctor", "start", "stop", "restart", "logs", "user", "help", "backup", "backups", "verify-backup" };
        while (!token.IsCancellationRequested)
        {
            terminal.Write("1 Setup  2 Status  3 Doctor  4 Start  5 Stop  6 Restart  7 Logs  8 User recovery  9 Help  10 Backup  11 Backups  12 Verify backup  0 Exit");
            var choice = terminal.Read("> ");
            if (choice is null or "0") return 0;
            if (!int.TryParse(choice, out var index) || index < 1 || index > entries.Length) { terminal.Error("Choose 0..12."); continue; }
            string[] command = [entries[index - 1]];
            if (command[0] == "user")
            {
                var operation = terminal.Read("1 Find  2 Reset password  (Enter to return): ");
                if (operation is not ("1" or "2")) continue;
                var identity = terminal.Read("Exact username: ");
                if (identity is null) return 0;
                command = ["user", operation == "1" ? "find" : "reset-password", identity];
            }
            await RunAsync(["--deployment-root", root, .. command], token);
        }
        return 1;
    }

    internal async Task<int> UserAsync(string root, Deployment config, string[] args, CancellationToken token)
    {
        var reset = args[1] == "reset-password";
        var password = reset ? terminal.Password(args.Contains("--password-stdin")) : null;
        var command = reset ? new[] { "admin", "reset", args[2], "--stdin" } : new[] { "user", "find", args[2] };
        var result = await runner.RunAsync(config.Compose(root, ["run", "--rm", "--no-deps", "-T", "wayfarer", .. command]), password, token);
        if (result.Code != 0) { terminal.Error("User operation failed: verify exact username, database and password policy. No identity guessing was performed."); return 1; }
        terminal.Write(reset ? "Password reset completed." : result.Output.Trim());
        return 0;
    }

    public static (string Service, int Tail, bool Follow) LogOptions(string[] args)
    {
        var service = "wayfarer"; var tail = 100; var follow = false;
        if (args.Length > 0 && !args[0].StartsWith('-')) { service = args[0]; args = args[1..]; }
        if (service is not ("wayfarer" or "db" or "caddy")) throw new UsageException("Unknown log service. Use 'wayfarerctl help logs'.");
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--follow" && !follow) follow = true;
            else if (args[i] == "--tail" && ++i < args.Length && int.TryParse(args[i], out var number) && number is >= 1 and <= 10000) tail = number;
            else throw new UsageException("Invalid logs option. Use 'wayfarerctl help logs'.");
        }
        return (service, tail, follow);
    }

    private async Task<int> LogsAsync(string root, Deployment config, string[] args, CancellationToken token)
    {
        var (service, tail, follow) = LogOptions(args);
        if (service == "caddy" && config.Mode != "managed") throw new UsageException("Caddy is absent in external mode.");
        var options = new List<string> { "logs", "--no-color", "--tail", tail.ToString() };
        if (follow) options.Add("--follow");
        options.Add(service);
        var secrets = new[] { "db-password", "app-password" }.Select(name => File.ReadAllText(Path.Combine(root, "secrets", name))).ToArray();
        void Display(string line)
        {
            if (secrets.Any(line.Contains) || System.Text.RegularExpressions.Regex.IsMatch(line,
                "password|token|connectionstring|securitystamp|authorization|Host=|Server=|postgresql://|-----BEGIN|<key", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                terminal.Write("[sensitive log line withheld]");
            else terminal.Write(new string(line.Where(character => !char.IsControl(character) || character == '\t').ToArray()));
        }
        var result = await runner.RunAsync(config.Compose(root, options.ToArray()), null, token, Display);
        return result.Code == 0 ? 0 : 1;
    }

}
