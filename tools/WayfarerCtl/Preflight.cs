using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using WayfarerRecovery;

namespace WayfarerCtl;

/// <summary>Read-only host/deployment checks before the first installation write.</summary>
public sealed class Preflight(IProcessRunner runner)
{
    /// <summary>Check runtime platform before invoking Linux ownership APIs.</summary>
    public static void Platform()
    {
        CheckPlatform(OperatingSystem.IsLinux(), RuntimeInformation.OSArchitecture);
        _ = NativePlatform.Current;
    }

    /// <summary>Pure platform contract for deterministic unsupported-host tests.</summary>
    public static void CheckPlatform(bool linux, Architecture architecture)
    {
        if (!linux || architecture is not (Architecture.X64 or Architecture.Arm64))
            throw new UsageException("Supported host: native Linux AMD64 or ARM64 Docker Engine (local daemon).");
    }

    /// <summary>Fail closed when Docker cannot be reached or Compose lacks required override semantics.</summary>
    public async Task DockerAsync(CancellationToken token)
    {
        var engine = await runner.RunAsync(["info", "--format", "{{.OSType}}/{{.Architecture}}"], null, token);
        var platform = engine.Output.Trim() switch
        {
            "linux/x86_64" or "linux/amd64" => "linux/amd64",
            "linux/aarch64" or "linux/arm64" => "linux/arm64",
            _ => ""
        };
        if (engine.Code != 0 || platform != NativePlatform.Current)
            throw new UsageException("Local Docker Engine must match the native Linux AMD64 or ARM64 operator.");
        var compose = await runner.RunAsync(["compose", "version", "--short"], null, token);
        var version = compose.Output.Trim().TrimStart('v').Split('+', '-')[0];
        if (compose.Code != 0 || !Version.TryParse(version, out var parsed) || parsed < new Version(2, 24, 4) || parsed.Major != 2)
            throw new UsageException("Docker Compose v2 2.24.4+ is required.");
    }

    /// <summary>Validate the real Compose document using temporary non-secret inputs before installation writes.</summary>
    public async Task BundleAsync(string root, Deployment config, CancellationToken token) => await ResolveAsync(root, config, token);

    /// <summary>Return validated resolved Compose evidence with installation-root storage and secret paths preserved.</summary>
    internal async Task<JsonElement> ResolveAsync(string root, Deployment config, CancellationToken token)
    {
        var temporary = Directory.CreateTempSubdirectory("wayfarerctl-preflight-");
        try
        {
            var path = Path.Combine(temporary.FullName, "deployment.env");
            await File.WriteAllTextAsync(path, config.EnvironmentFile(root), token);
            // Only interpolation is temporary; active storage remains rooted at the installation authority.
            var command = config.Compose(root, "config", "--format", "json");
            command[Array.IndexOf(command, "--env-file") + 1] = path;
            var result = await runner.RunAsync(command, null, token);
            if (result.Code != 0) throw new UsageException("Bundle Compose validation failed; restore the trusted bundle/config.");
            using var document = JsonDocument.Parse(result.Output);
            VerifyImages(config, document.RootElement);
            return document.RootElement.Clone();
        }
        finally { temporary.Delete(recursive: true); }
    }

    /// <summary>Validate resolved images, not just digest-shaped inputs an altered bundle might ignore.</summary>
    public static void VerifyImages(Deployment config, JsonElement document)
    {
        var services = document.GetProperty("services");
        var expected = new Dictionary<string, string>
        {
            ["wayfarer"] = "ghcr.io/stef-k/wayfarer@" + config.AppDigest,
            ["db"] = "ghcr.io/stef-k/wayfarer-db@" + config.DbDigest
        };
        if (config.Mode == "managed")
            expected["caddy"] = "caddy@" + config.CaddyDigest;
        if (services.EnumerateObject().Any(service => !expected.ContainsKey(service.Name)))
            throw new UsageException("Unexpected service in immutable application bundle.");
        foreach (var (name, image) in expected)
        {
            if (!services.TryGetProperty(name, out var service) || service.GetProperty("image").GetString() != image ||
                service.GetProperty("platform").GetString() != config.RuntimePlatform)
                throw new UsageException("Bundle resolved image/platform differs from accepted immutable configuration.");
        }
    }

    /// <summary>Any labelled resource is existing/partial state, including stopped containers and volumes.</summary>
    public async Task FreshAsync(Deployment config, CancellationToken token)
    {
        foreach (var command in new[] { new[] { "ps", "-aq" }, new[] { "volume", "ls", "-q" }, new[] { "network", "ls", "-q" } })
        {
            var result = await runner.RunAsync([.. command, "--filter", $"label=com.docker.compose.project={config.Project}"], null, token);
            if (result.Code != 0 || !string.IsNullOrWhiteSpace(result.Output))
                throw new UsageException("Existing or unverifiable project state: setup refuses mutation. See interrupted-setup recovery.");
        }
        foreach (var kind in new[] { "volume", "network" })
        {
            var named = await runner.RunAsync([kind, "ls", "--format", "{{.Name}}"], null, token);
            if (named.Code != 0 || named.Output.Split('\n').Any(name => name.StartsWith(config.Project + "_", StringComparison.Ordinal)))
                throw new UsageException("Existing named project resources prevent clean-target installation.");
        }
        var containers = await runner.RunAsync(["ps", "-aq", "--filter", "name=^/" + config.Project + "-"], null, token);
        if (containers.Code != 0) throw new UsageException("Cannot inspect clean-target container names.");
        foreach (var id in containers.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var inspection = await runner.RunAsync(["inspect", id], null, token);
            if (inspection.Code != 0) throw new UsageException("Cannot inspect clean-target container ownership.");
            using var document = JsonDocument.Parse(inspection.Output);
            var container = document.RootElement[0];
            var name = container.GetProperty("Name").GetString()!;
            var labels = container.GetProperty("Config").GetProperty("Labels");
            if ((!name.StartsWith("/" + config.Project + "-restore-select-", StringComparison.Ordinal) &&
                 !name.StartsWith("/" + config.Project + "-restore-verify-", StringComparison.Ordinal) &&
                 !name.StartsWith("/" + config.Project + "-restore-version-", StringComparison.Ordinal)) ||
                labels.ValueKind != JsonValueKind.Object || !labels.TryGetProperty("wayfarer.restore-helper", out var owner) ||
                owner.GetString() != config.Project || container.GetProperty("State").GetProperty("Running").GetBoolean())
                throw new UsageException("Existing named project container prevents clean-target installation.");
        }
        CheckPorts(config);
        await NetworksAsync(config, token);
    }

    /// <summary>Refuse foreign project resources before resuming the receipt-owned Compose sequence.</summary>
    public async Task ResumeAsync(string root, Deployment config, CancellationToken token, bool requireDatabase = false)
    {
        // Include expected names even when a foreign resource has no Compose project label.
        var volumes = await runner.RunAsync(["volume", "ls", "--format", "{{.Name}}"], null, token);
        if (volumes.Code != 0) throw new UsageException("Cannot verify retained volumes.");
        var names = volumes.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (requireDatabase && new[] { "db-data", "app-data", "app-cache", "app-logs" }.Any(name => !names.Contains(ActiveStorage.Volume(config, name))))
            throw new UsageException("Previously prepared volume is missing; refusing to recreate durable state.");
        foreach (var kind in new[] { "container", "volume", "network" })
        {
            string[] list = kind == "container" ? ["ps", "-aq"] : [kind, "ls", "-q"];
            var result = await runner.RunAsync([.. list, "--filter", $"label=com.docker.compose.project={config.Project}"], null, token);
            if (result.Code != 0) throw new UsageException("Cannot verify retained project ownership.");
            var ids = result.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).AsEnumerable();
            if (kind != "container")
            {
                var named = kind == "volume" ? volumes : await runner.RunAsync(["network", "ls", "--format", "{{.Name}}"], null, token);
                if (named.Code != 0) throw new UsageException("Cannot verify retained resource names.");
                ids = ids.Concat(named.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Where(name => name.StartsWith(config.Project + "_", StringComparison.Ordinal))).Distinct();
            }
            foreach (var id in ids)
            {
                var inspection = await runner.RunAsync([kind, "inspect", id], null, token);
                if (inspection.Code != 0) throw new UsageException("Cannot inspect retained project ownership.");
                using var document = JsonDocument.Parse(inspection.Output);
                var resource = document.RootElement[0];
                VerifyRetainedResource(config, kind, resource, root);
            }
        }
        await NetworksAsync(config, token, installed: true);
    }

    /// <summary>Compare retained resource labels and names with the exact persisted Compose identity.</summary>
    public static void VerifyRetainedResource(Deployment config, string kind, JsonElement resource, string? root = null)
    {
        var labels = kind == "container" ? resource.GetProperty("Config").GetProperty("Labels") : resource.GetProperty("Labels");
        string? Label(string key) => labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty("com.docker.compose." + key, out var value) ? value.GetString() : null;
        if (Label("project") != config.Project) throw new UsageException("Foreign project resource refused.");
        if (kind == "container")
        {
            var bundle = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.Bundle));
            var files = Path.Combine(bundle, "compose.yaml") + (config.Mode == "external" ? "," + Path.Combine(bundle, "external.yaml") : "");
            if (config.StorageGeneration is not null)
            {
                if (root is null) throw new UsageException("Active generation requires deployment root.");
                files += "," + ActiveStorage.OverlayPath(root, config);
            }
            var service = Label("service");
            if (service is "backup-worker" or "backup-scheduler" or "backup-reader" or "backup-destination-check")
            {
                if (config.Backup is null || root is null) throw new UsageException("Unknown recovery service.");
                files += "," + Path.Combine(BackupCompose.DirectoryPath(root, config.Backup), "compose.json");
            }
            var actualFiles = Label("project.config_files");
            var transition = root is not null && actualFiles is not null &&
                (actualFiles.StartsWith(files + "," + Path.Combine(root, "restore-plans") + "/", StringComparison.Ordinal) ||
                 actualFiles.StartsWith(files + "," + Path.Combine(root, "update-plans") + "/", StringComparison.Ordinal)) &&
                System.Text.RegularExpressions.Regex.IsMatch(actualFiles[files.Length..], @",.*/[a-f0-9]{32}/(transition|exposure)\.yaml$");
            var ingress = service == "caddy" && config.Mode == "managed" && root is not null && actualFiles is not null &&
                actualFiles.StartsWith(files + ",", StringComparison.Ordinal) &&
                TripDispatchIngress.IsRetainedOverlay(root, actualFiles[files.Length..]);
            if (Label("project.working_dir") != bundle || actualFiles != files && !transition && !ingress ||
                service is not ("db" or "wayfarer" or "caddy" or "backup-worker" or "backup-scheduler" or "backup-reader" or "backup-destination-check"))
                throw new UsageException("Retained container belongs to different Compose inputs.");
        }
        else
        {
            var name = Label(kind);
            var allowed = kind == "network" ? new[] { "backend", "edge" } :
                new[] { "db-data", "app-data", "app-cache", "app-logs", "caddy-data", "caddy-config" };
            if (name is null || !allowed.Contains(name) || resource.GetProperty("Name").GetString() != (kind == "volume" ? ActiveStorage.Volume(config, name) : config.Project + "_" + name))
                throw new UsageException("Foreign retained volume/network refused.");
        }
    }

    /// <summary>Bind intended listeners briefly; Docker will arbitrate races at actual startup.</summary>
    public static void CheckPorts(Deployment config) =>
        CheckPorts(config, (type, protocol) => new Socket(AddressFamily.InterNetwork, type, protocol));

    /// <summary>Allow isolated socket construction faults without exhausting host resources.</summary>
    internal static void CheckPorts(Deployment config, Func<SocketType, ProtocolType, Socket> create)
    {
        var managed = config.Mode == "managed";
        Probe(managed ? 80 : config.LoopbackPort, ProtocolType.Tcp);
        if (!managed) return;
        Probe(443, ProtocolType.Tcp);
        Probe(443, ProtocolType.Udp);

        void Probe(int port, ProtocolType protocol)
        {
            var operation = "construct";
            try
            {
                using var socket = create(protocol == ProtocolType.Tcp ? SocketType.Stream : SocketType.Dgram, protocol);
                operation = "bind";
                socket.Bind(new IPEndPoint(managed ? IPAddress.Any : IPAddress.Loopback, port));
                operation = "dispose";
            }
            catch (SocketException error)
            {
                var advice = error.SocketErrorCode switch
                {
                    SocketError.AddressAlreadyInUse when operation == "bind" =>
                        "conflict. Investigate overlapping bindings before changing services." +
                        (managed ? "" : " You can choose another external loopback port."),
                    SocketError.AccessDenied => "denied. Check effective bind privileges and host policy.",
                    SocketError.TooManyOpenSockets or SocketError.NoBufferSpaceAvailable =>
                        "resources. Check host descriptor limits and socket memory.",
                    SocketError.AddressFamilyNotSupported or SocketError.ProtocolFamilyNotSupported or
                        SocketError.ProtocolNotSupported or SocketError.SocketNotSupported =>
                        "unsupported. Check host IPv4 and transport support.",
                    _ => "unknown. Investigate the host socket error before setup."
                };
                var transport = protocol == ProtocolType.Tcp ? "TCP" : "UDP";
                var scope = managed ? "wildcard" : "loopback";
                throw new UsageException($"Listener {operation} {transport} IPv4 {scope} port={port} code={error.NativeErrorCode} {advice}");
            }
        }
    }

    /// <summary>Reject overlapping Docker networks and Linux connected/static IPv4 routes.</summary>
    public async Task NetworksAsync(Deployment config, CancellationToken token, bool installed = false)
    {
        var networks = await runner.RunAsync(["network", "ls", "-q"], null, token);
        if (networks.Code != 0) throw new UsageException("Cannot inspect Docker networks.");
        foreach (var id in networks.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var result = await runner.RunAsync(["network", "inspect", id], null, token);
            if (result.Code != 0) throw new UsageException("Cannot inspect a Docker network.");
            using var json = JsonDocument.Parse(result.Output);
            var network = json.RootElement[0];
            var own = network.GetProperty("Labels").ValueKind == JsonValueKind.Object && network.GetProperty("Labels").TryGetProperty("com.docker.compose.project", out var project) && project.GetString() == config.Project;
            if (installed && own) continue;
            var subnets = network.GetProperty("IPAM").GetProperty("Config");
            if (subnets.ValueKind == JsonValueKind.Null) continue;
            foreach (var subnet in subnets.EnumerateArray())
                if (subnet.TryGetProperty("Subnet", out var value) && Overlaps(config.EdgePrefix + ".0/24", value.GetString()!))
                    throw new UsageException("Edge subnet overlaps a Docker network; choose --edge-prefix before setup.");
        }
        // During operation the own bridge route is expected. Fresh setup checks all host routes.
        if (!installed)
            foreach (var line in File.ReadLines("/proc/net/route").Skip(1))
            {
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var mask = Convert.ToUInt32(fields[7], 16);
                if (mask == 0) continue;
                var destination = Convert.ToUInt32(fields[1], 16);
                var route = new IPAddress(BitConverter.GetBytes(destination)) + "/" + System.Numerics.BitOperations.PopCount(mask);
                if (Overlaps(config.EdgePrefix + ".0/24", route))
                    throw new UsageException("Edge subnet overlaps a host route; choose --edge-prefix.");
            }
    }

    /// <summary>IPv4 interval comparison includes a more-specific subnet contained in the proposed /24.</summary>
    public static bool Overlaps(string first, string second)
    {
        static (uint Start, uint End)? Range(string text)
        {
            var parts = text.Split('/');
            if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address) || address.AddressFamily != AddressFamily.InterNetwork)
                return null;
            var bits = int.Parse(parts[1]);
            if (bits is < 0 or > 32) throw new UsageException("Invalid network prefix.");
            var bytes = address.GetAddressBytes();
            var value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
            var mask = bits == 0 ? 0u : uint.MaxValue << (32 - bits);
            return (value & mask, value | ~mask);
        }
        var a = Range(first); var b = Range(second);
        return a.HasValue && b.HasValue && a.Value.Start <= b.Value.End && b.Value.Start <= a.Value.End;
    }
}
