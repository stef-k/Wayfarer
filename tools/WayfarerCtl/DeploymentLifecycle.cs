using System.Text.Json;

namespace WayfarerCtl;

/// <summary>Ordinary retained start/stop/restart behavior is also the healthy-runtime seam for deliberate reactivation.</summary>
internal sealed class DeploymentLifecycle(IProcessRunner runner, ITerminal terminal)
{
    /// <summary>Use retained Compose inputs without pull or migration; the caller owns host and recovery exclusion.</summary>
    internal async Task<int> RunAsync(string root, Deployment config, string operation, CancellationToken token)
    {
        if (operation is "stop" or "restart" && config.Backup is not null)
            await Required(BackupCompose.Command(root, config, "stop", "--timeout", "30", "backup-scheduler"), token);
        if (operation is "stop" or "restart")
            await Required(config.Compose(root, "stop", "--timeout", "70"), token);
        if (operation != "stop")
        {
            var policy = await TripDispatchIngress.PrepareAsync(root, config, token, initialize: false);
            // Verify ingress before a running proxy can reach the writer.
            var proxyToStart = policy is null ? null : await PrepareFencedProxyAsync(root, config, policy, token);
            var services = policy is null ? Array.Empty<string>() : ["wayfarer"];
            await Required(config.Compose(root, ["up", "-d", "--no-recreate", "--pull", "never", "--wait", "--wait-timeout", "180", .. services]), token);
            await StartPreparedProxyAsync(proxyToStart, token);
            await TripDispatchIngress.VerifyActivePlanningAsync(root, config, token);
            if (config.Backup is { Enabled: true })
                await Required(BackupCompose.Command(root, config, "up", "-d", "--no-deps", "--pull", "never", "backup-scheduler"), token);
            return await new Diagnostics(runner, terminal).RunAsync(root, config, true, token);
        }
        terminal.Write("Stopped. All durable volumes retained.");
        return 0;
    }

    /// <summary>Starts verified retained ingress during setup after the writer is ready.</summary>
    internal async Task StartFencedProxyAsync(string root, Deployment config, string policy, CancellationToken token) =>
        await StartPreparedProxyAsync(await PrepareFencedProxyAsync(root, config, policy, token), token);

    /// <summary>Verifies or creates the fenced proxy and returns its ID when it still needs to start.</summary>
    private async Task<string?> PrepareFencedProxyAsync(string root, Deployment config, string policy, CancellationToken token)
    {
        var owner = new RestoreContainers(runner);
        var overlay = TripDispatchIngress.Overlay(root, policy);
        string[] Compose(params string[] args) => config.Compose(root, ["-f", overlay, .. args]);
        var id = (await owner.Required(Compose("ps", "-aq", "caddy"), token)).Trim();
        if (id.Length == 0)
        {
            // Compose 2.24.4 preserves existing dependency containers with --no-recreate.
            await owner.Required(Compose("create", "--no-recreate", "--pull", "never", "caddy"), token);
            id = (await owner.Required(Compose("ps", "-aq", "caddy"), token)).Trim();
        }
        if (id.Length == 0 || id.Any(char.IsWhiteSpace)) throw new IOException("Ambiguous retained proxy identity.");
        using var inspected = JsonDocument.Parse(await owner.Required(["inspect", id], token));
        var proxy = inspected.RootElement[0];
        CaddyReplacement.VerifyProxy(root, config, proxy, policy);
        await CaddyReplacement.VerifyImageAsync(runner, config, proxy, token);
        return proxy.GetProperty("State").GetProperty("Running").GetBoolean() ? null : id;
    }

    /// <summary>Starts a prepared proxy after Compose confirms writer readiness.</summary>
    private async Task StartPreparedProxyAsync(string? id, CancellationToken token)
    {
        if (id is not null)
            await new RestoreContainers(runner).Required(["start", id], token);
    }

    /// <summary>Child diagnostics remain private; client success is followed by ordinary live diagnostics on start.</summary>
    private async Task Required(string[] arguments, CancellationToken token)
    {
        if ((await runner.RunAsync(arguments, null, token)).Code != 0) throw new IOException("Docker operation failed.");
    }
}
