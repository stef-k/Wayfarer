namespace WayfarerCtl;

/// <summary>Named helper ownership survives Docker client cancellation and uncertain daemon acknowledgements.</summary>
public sealed class RestoreContainers(IProcessRunner runner)
{
    /// <summary>Optional progress for the accepting operator only.</summary>
    internal UpdateAdmission? Admission { get; init; }

    /// <summary>Wait for the actual container; on failure stop/wait it independently before reporting cleanup.</summary>
    /// <param name="retainEvidence">Keep receipt-backed transaction helpers; reap successful preparation helpers after confirmed termination.</param>
    public async Task<string> RunAsync(string name, string[] create, CancellationToken token, bool retainEvidence = true)
    {
        Exception? primary = null;
        try
        {
            var project = name[..name.LastIndexOf("-restore-", StringComparison.Ordinal)];
            Admission?.HelperExit = null;
            Admission?.Stage = "helper-create";
            await Required(["create", "--name", name, "--label", "wayfarer.restore-helper=" + project,
                "--restart=no", "--pull=never", .. create], token);
            Admission?.Stage = "helper-start";
            await Required(["start", name], token);
            Admission?.Stage = "helper-wait";
            var exit = await Required(["wait", name], token);
            Admission?.Stage = "helper-exit";
            if (int.TryParse(exit.Trim(), out var code)) Admission?.HelperExit = code;
            if (exit.Trim() != "0") throw new IOException("Restore helper failed.");
            Admission?.Stage = "helper-logs";
            return await Required(["logs", "--tail", "1", name], token);
        }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            // Failed operations retain evidence; preparation must not leave successful unreceipted helpers.
            try
            {
                if (primary is null) Admission?.Stage = "helper-cleanup";
                var known = await Required(["ps", "-a", "--format", "{{.Names}}"], cleanup.Token);
                if (known.Split('\n').Contains(name))
                {
                    await Required(["stop", "--time", "20", name], cleanup.Token);
                    await Required(["wait", name], cleanup.Token);
                    if (!retainEvidence && primary is null) await Required(["rm", name], cleanup.Token);
                }
            }
            catch
            {
                if (primary is null)
                {
                    Admission?.CleanupOnly = true;
                    throw;
                }
                Admission?.CleanupFailed = true;
                try { Console.Error.WriteLine("Restore helper cleanup uncertain; original failure retained."); }
                catch { /* Preserve primary failure. */ }
            }
        }
    }

    /// <summary>Fixed hardening shared by parsers and SQL helpers; only the caller adds necessary mounts/network.</summary>
    public static string[] Unprivileged() => ["--platform=" + WayfarerRecovery.NativePlatform.Current, "--user=1654:1654", "--read-only",
        "--cap-drop=ALL", "--security-opt=no-new-privileges:true", "--init", "--cpus=1", "--memory=512m",
        "--pids-limit=64", "--tmpfs=/tmp:uid=1654,gid=1654,mode=0700,size=67108864",
        "--tmpfs=/var/lib/postgresql:ro,mode=000,size=65536"];

    public async Task<string> Required(string[] command, CancellationToken token)
    {
        var result = await runner.RunAsync(command, null, token);
        if (result.Code != 0) throw new IOException("Restore Docker operation failed; resource state may be uncertain.");
        return result.Output;
    }
}
