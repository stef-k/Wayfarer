using System.Text.Json;
using Moq;
using Wayfarer.Tests.Infrastructure;
using WayfarerCtl;
using WayfarerRecovery;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Focused replacement admission and retained-owner tests leave the existing migration matrix to its owner.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class CaddyReplacementTests
{
    private const string Replacement = "20261227092853_TripReplacement";

    /// <summary>The same shipped policy owns both native source fingerprints and the only allowed template delta.</summary>
    private static (ReleaseBundle Source, ReleaseBundle Target) Pair(string platform)
    {
        using var stream = typeof(CaddyReplacement).Assembly.GetManifestResourceStream("WayfarerCtl.caddy-replacement.json")!;
        using var document = JsonDocument.Parse(stream);
        var policy = document.RootElement;
        var files = policy.GetProperty("unchanged").EnumerateObject().Select(file =>
            new ReleaseFile(file.Name, file.Value.GetString()!, "file", ReleaseContract.Mode(file.Name)))
            .Append(new("compose.yaml", policy.GetProperty("sourceCompose").GetString()!, "file", 420))
            .Append(new("wayfarerctl", new string('a', 64), "file", 365)).ToArray();
        var source = new ReleaseManifest(1, 1, 1, "stable", "1.9.22", "v1.9.22", "https://github.com/stef-k/Wayfarer",
            policy.GetProperty("sourceRevision").GetString()!, platform,
            new("ghcr.io/stef-k/wayfarer", "sha256:" + new string('a', 64), "sha256:" + new string('a', 64), "1.9.22",
                "sha256:" + new string('b', 64), ReleaseContract.LegacyCaddyDigest, 18, "3.6.4", "1.8", "UTF8", "C.UTF-8", "C.UTF-8", "c"),
            new("1.9.22", ["20260101000000_Initial"], "20260101000000_Initial", "quartz", [2], new string('c', 64),
                "Wayfarer", "uploads", "data-protection", "ready", "1.9.22.0"), ReleaseContract.CurrentOperator, [], files, null);
        var fingerprint = policy.GetProperty("sources").GetProperty(platform).GetString()!;
        var target = source with { Version = "9999.0.0", Tag = "v9999.0.0",
            Images = source.Images with { PlatformDigest = "sha256:" + new string('d', 64), CaddyDigest = ReleaseContract.CaddyDigest },
            Sources = [new("1.9.22", fingerprint, source.Application.TerminalMigration, true, false, "manual-recovery", "held recovery")],
            Files = files.Select(file => file.Path == "compose.yaml" ? file with { Sha256 = policy.GetProperty("targetCompose").GetString()! } : file).ToArray() };
        return (new("/source", source, fingerprint), new("/target", target, new string('e', 64)));
    }

    /// <summary>Ordering and exact source permission remain necessary even with explicit replacement admission.</summary>
    [Fact]
    public void OnlyExplicitForwardQualifiedPairPasses()
    {
        var (source, target) = Pair(NativePlatform.Current);
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(source, target));
        Assert.Equal(source.Fingerprint, UpdateOptions.Boundary(source, target, replacement: true).Fingerprint);
        var sameProxy = target with { Manifest = target.Manifest with { Images = target.Manifest.Images with
            { CaddyDigest = source.Manifest.Images.CaddyDigest } } };
        Assert.Equal(source.Fingerprint, UpdateOptions.Boundary(source, sameProxy).Fingerprint);
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(target, source, replacement: true));
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(source with { Fingerprint = new string('f', 64) }, target, replacement: true));
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(source, target with { Manifest = target.Manifest with { Sources = [] } }, replacement: true));
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(source, target with { Manifest = target.Manifest with
            { Images = target.Manifest.Images with { DatabaseDigest = "sha256:" + new string('f', 64) } } }, replacement: true));
    }

    /// <summary>A pre-v4 operator cannot own either the ordinary cutover or its joined restore.</summary>
    [Fact]
    public void OrdinaryDispatchCutoverPinsTargetWhileReplacementKeepsProtocolTwo()
    {
        var (source, target) = Pair(NativePlatform.Current);
        var next = target.Manifest with { Application = target.Manifest.Application with
            { Migrations = [.. source.Manifest.Application.Migrations, TripDispatchIngress.BasisMigration] } };
        var ordinary = target with { Manifest = next with { Images = next.Images with { CaddyDigest = source.Manifest.Images.CaddyDigest } } };
        Assert.Throws<IOException>(() => ReleaseContract.RequireUse(ordinary.Manifest, source.Manifest.Version));
        Assert.Equal(source.Fingerprint, UpdateOptions.Boundary(source, ordinary).Fingerprint);
        Assert.Equal(3, UpdateOptions.Protocol(source.Manifest, ordinary.Manifest, replacement: false));
        Assert.Equal(source.Fingerprint, UpdateOptions.Boundary(source, target with { Manifest = next }, replacement: true).Fingerprint);
        Assert.Equal(2, UpdateOptions.Protocol(source.Manifest, next, replacement: true));
        var missingRecovery = ordinary with { Manifest = ordinary.Manifest with
            { Operator = ordinary.Manifest.Operator with { RestoreReceiptSchemas = [1, 2] } } };
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(source, missingRecovery));

        var current = new Deployment { Release = ReleaseAuthority.From(source) };
        var deployment = new Deployment { Release = ReleaseAuthority.From(ordinary) };
        var plan = new UpdatePlan(Guid.NewGuid(), "/root", current, deployment, deployment.Release!, next.Sources[0],
            [TripDispatchIngress.BasisMigration], "", "", "", new(1, 2, 2, 2, 1, 1)) { UpdateProtocol = 3 };
        UpdateOptions.RequireOwner(plan);
        Assert.Throws<IOException>(() => UpdateOptions.RequireOwner(plan with { OperatorOwner = current.Release! }));
    }

    /// <summary>The same-proxy Planning flag is scoped to the exact successor pair.</summary>
    [Fact]
    public void PlanningPromotionRequiresPinnedPairAndTargetMinimum()
    {
        var (source, target) = Pair(NativePlatform.Current);
        var v4 = source.Manifest with
        {
            Version = "1.9.23", Tag = "v1.9.23",
            Images = source.Manifest.Images with { CaddyDigest = ReleaseContract.CaddyDigest },
            Application = source.Manifest.Application with { CompiledVersion = "1.9.23",
                Migrations = [TripDispatchIngress.BasisMigration], TerminalMigration = TripDispatchIngress.BasisMigration },
            Operator = source.Manifest.Operator with { MinimumVersion = "1.9.23", Version = "1.9.23" }
        };
        var v5 = v4 with
        {
            Version = "1.9.24", Tag = "v1.9.24",
            Application = v4.Application with { CompiledVersion = "1.9.24",
                Migrations = [TripDispatchIngress.BasisMigration, Replacement], TerminalMigration = Replacement },
            Operator = ReleaseContract.CurrentOperator,
            Images = v4.Images with { PlatformDigest = target.Manifest.Images.PlatformDigest },
            Sources = [new("1.9.23", source.Fingerprint, TripDispatchIngress.BasisMigration, true, false, "manual-recovery", "held")]
        };
        var qualified = target with { Manifest = v5 };
        source = source with { Manifest = v4 };
        // A version-matched pre-replacement candidate still selects protocol 3 but cannot activate.
        var earlier = v5 with { Application = v4.Application with { CompiledVersion = "1.9.24" } };
        Assert.Equal(3, UpdateOptions.Protocol(v4, earlier, replacement: false));
        Assert.Throws<UsageException>(() => UpdateOptions.Boundary(source, qualified with { Manifest = earlier }));
        Assert.Throws<UsageException>(() => PlanningIngressPolicy.Mode(earlier));
        Assert.Equal(PlanningIngressPolicy.Capable, PlanningIngressPolicy.Mode(v5));
        Assert.Equal(PlanningIngressPolicy.SegmentOnly, PlanningIngressPolicy.Mode(v4));
        Assert.Equal(1, UpdateOptions.Protocol(v5, v5, replacement: false));
        Assert.True(UpdateOptions.Parse(["--promote-planning", "--bundle", "/trusted/target", "--plan"]).PromotePlanning);
        UpdateOptions.RequirePlanningBoundary(v4, v5, promotion: true, replacement: false);
        Assert.Equal(source.Fingerprint, UpdateOptions.Boundary(source, qualified).Fingerprint);
        Assert.Equal(3, UpdateOptions.Protocol(v4, v5, replacement: false));
        Assert.Throws<IOException>(() => ReleaseContract.RequireUse(v5, v4.Operator.Version));
        Assert.Throws<UsageException>(() => UpdateOptions.RequirePlanningBoundary(v4, v5, promotion: false, replacement: false));
        Assert.Throws<UsageException>(() => UpdateOptions.RequirePlanningBoundary(v4, v5, promotion: true, replacement: true));
        Assert.Throws<UsageException>(() => UpdateOptions.RequirePlanningBoundary(v4 with
            { Application = v4.Application with { CompiledVersion = "1.9.22" } }, v5, promotion: true, replacement: false));
    }

    /// <summary>The authenticated replacement bridge can establish the floor without changing its recovery protocol.</summary>
    [Fact]
    public void ReplacementAdmitsPlanningTargetWithoutSeparatePromotionFlag()
    {
        var (source, target) = Pair(NativePlatform.Current);
        target = target with { Manifest = target.Manifest with
        {
            Version = PlanningIngressPolicy.Minimum, Tag = "v" + PlanningIngressPolicy.Minimum,
            Application = target.Manifest.Application with
            {
                CompiledVersion = PlanningIngressPolicy.Minimum,
                Migrations = [.. source.Manifest.Application.Migrations, TripDispatchIngress.BasisMigration, Replacement],
                TerminalMigration = Replacement
            },
            Operator = ReleaseContract.CurrentOperator
        } };

        UpdateOptions.RequirePlanningBoundary(source.Manifest, target.Manifest, promotion: false, replacement: true);
        Assert.True(UpdateOptions.IsPlanningPromotion(source.Manifest, target.Manifest));
        Assert.Equal(2, UpdateOptions.Protocol(source.Manifest, target.Manifest, replacement: true));
        Assert.Equal(source.Fingerprint, UpdateOptions.Boundary(source, target, replacement: true).Fingerprint);
    }

    /// <summary>Both native authorities are supported; no unrelated template change gains admission.</summary>
    [Theory]
    [InlineData("linux/amd64")]
    [InlineData("linux/arm64")]
    public void ExactTemplatesAndNativeSourceAreRequired(string platform)
    {
        var (source, target) = Pair(platform);
        CaddyReplacement.Require(source, target);
        foreach (var file in target.Manifest.Files.Where(file => file.Path != "wayfarerctl"))
            Assert.Throws<UsageException>(() => CaddyReplacement.Require(source, target with { Manifest = target.Manifest with
            { Files = target.Manifest.Files.Select(value => value.Path == file.Path ? value with { Sha256 = new string('f', 64) } : value).ToArray() } }));
    }

    /// <summary>Schema one keeps the historical installed owner; schema two cannot substitute that owner for the target.</summary>
    [Fact]
    public void ReplacementOwnerCannotBeSubstituted()
    {
        var (source, target) = Pair(NativePlatform.Current);
        var current = new Deployment { Release = ReleaseAuthority.From(source) };
        var next = current with { Release = ReleaseAuthority.From(target) };
        var plan = new UpdatePlan(Guid.NewGuid(), "/root", current, next, next.Release!, target.Manifest.Sources[0], [], "", "", "", new(1, 2, 2, 2, 1, 1))
            { UpdateProtocol = 2 };
        UpdateOptions.RequireOwner(plan);
        Assert.Throws<IOException>(() => UpdateOptions.RequireOwner(plan with { OperatorOwner = current.Release! }));
        Assert.Throws<IOException>(() => UpdateOptions.RequireOwner(plan with { UpdateProtocol = 1 }));
        UpdateOptions.RequireOwner(plan with { UpdateProtocol = 1, OperatorOwner = current.Release! });
    }

    /// <summary>Labels alone cannot authorize a different proxy configuration, TLS store, mode or native payload.</summary>
    [Fact]
    public async Task ProxyFenceRequiresActualPayloadAndExactTlsMounts()
    {
        var config = new Deployment { Bundle = "/trusted/source", Project = "replacement", Hostname = "wayfarer.example.org", Mode = "managed", Platform = NativePlatform.Current };
        var payload = "sha256:" + new string('a', 64);
        var proxy = InspectedProxy(config, payload);
        CaddyReplacement.VerifyProxy("/root", config, proxy);
        Assert.Throws<IOException>(() => CaddyReplacement.VerifyProxy("/root", config with { Mode = "external" }, proxy));
        foreach (var (before, after) in new[] { ("replacement_caddy-data", "foreign_data"), ("replacement_caddy-config", "foreign_config"),
                     ("/trusted/source/caddy/Caddyfile", "/foreign/Caddyfile"), ("PUBLIC_HOST=wayfarer.example.org", "PUBLIC_HOST=foreign.example.org") })
        {
            using var changed = JsonDocument.Parse(proxy.GetRawText().Replace(before, after, StringComparison.Ordinal));
            Assert.Throws<IOException>(() => CaddyReplacement.VerifyProxy("/root", config, changed.RootElement));
        }
        await CaddyReplacement.VerifyImageAsync(new ProxyImage(payload), config, proxy, default);
        await Assert.ThrowsAsync<IOException>(() => CaddyReplacement.VerifyImageAsync(new ProxyImage("sha256:" + new string('b', 64)), config, proxy, default));
        // Ordinary same-image updates still recreate Caddy with the target bundle's exact configuration mount.
        var target = config with { Bundle = "/trusted/target" };
        using var recreated = JsonDocument.Parse(proxy.GetRawText().Replace(config.Bundle, target.Bundle, StringComparison.Ordinal));
        var runner = new ProxyImage(payload, recreated.RootElement.Clone());
        var plan = new UpdatePlan(Guid.NewGuid(), "/root", config, target, null!, null!, [], "", "", "", new(1, 2, 2, 2, 1, 1));
        await new UpdateRuntime(runner).StopWritersAsync("/root", new UpdateReceipt
            { Plan = plan, PlanHash = "unused", Phase = UpdatePhase.PostflightConfirmed, Containers = ["proxy"] }, default);
        Assert.Equal(new[] { "update", "stop" }, runner.Mutations);
    }

    /// <summary>A restored writer stays stopped when its proxy still points at the original bundle policy.</summary>
    [Theory]
    [InlineData("start")]
    [InlineData("restart")]
    [Trait("Category", "RequiresRoot")]
    public async Task RetainedLifecycleRefusesWrongProxyBindBeforeWriterStartup(string operation)
    {
        using var fixture = new TestDirectory();
        var root = fixture.Path;
        ProtectedFiles.Create(Path.Combine(root, "trip-dispatch-minimum"), "4\n");
        ProtectedFiles.Create(Path.Combine(root, "trip-dispatch-closed.Caddyfile"), TripDispatchIngress.Render(capable: false));
        ProtectedFiles.Create(Path.Combine(root, "trip-dispatch-v4.Caddyfile"), TripDispatchIngress.Render(capable: true));
        var config = new Deployment { Bundle = Path.Combine(root, "v3-bundle"), Hostname = "wayfarer.example.org" };
        var proxy = InspectedProxy(config, "sha256:" + new string('a', 64), running: operation == "start");
        var calls = new List<string[]>();
        var runner = new Mock<IProcessRunner>();
        runner.Setup(process => process.RunAsync(It.IsAny<string[]>(), null, It.IsAny<CancellationToken>(), null))
            .ReturnsAsync((string[] args, string? _, CancellationToken _, Action<string>? _) =>
            {
                calls.Add(args);
                var output = args is ["inspect", "proxy"] ? "[" + proxy.GetRawText() + "]" : args.Contains("-aq") ? "proxy" : "";
                return new ProcessResult(0, output);
            });

        var error = await Assert.ThrowsAsync<IOException>(() =>
            new DeploymentLifecycle(runner.Object, Mock.Of<ITerminal>()).RunAsync(root, config, operation, default));

        Assert.Equal("Proxy configuration mount changed.", error.Message);
        Assert.DoesNotContain(calls, args => args.Contains("up") || args[0] == "start");
    }

    /// <summary>Creating a missing retained proxy preserves dependencies and verifies ingress before starting the writer.</summary>
    [Theory]
    [InlineData("start")]
    [InlineData("restart")]
    [Trait("Category", "RequiresRoot")]
    public async Task RetainedLifecycleCreatesMissingProxyBeforeStartingWriter(string operation)
    {
        using var fixture = new TestDirectory();
        var root = fixture.Path;
        var policy = Path.Combine(root, "trip-dispatch-closed.Caddyfile");
        ProtectedFiles.Create(Path.Combine(root, "trip-dispatch-minimum"), "4\n");
        ProtectedFiles.Create(policy, TripDispatchIngress.Render(capable: false));
        ProtectedFiles.Create(Path.Combine(root, "trip-dispatch-v4.Caddyfile"), TripDispatchIngress.Render(capable: true));
        var config = new Deployment { Bundle = Path.Combine(root, "v3-bundle"), Hostname = "wayfarer.example.org" };
        var overlay = Path.ChangeExtension(policy, ".yaml");
        var lookup = config.Compose(root, "-f", overlay, "ps", "-aq", "caddy");
        var payload = "sha256:" + new string('a', 64);
        var proxy = InspectedProxy(config, payload, policy: policy);
        var image = "caddy@" + config.CaddyDigest;
        var steps = new Queue<(string[] Command, string Output)>();
        if (operation == "restart")
            steps.Enqueue((config.Compose(root, "stop", "--timeout", "70"), ""));
        steps.Enqueue((lookup, ""));
        steps.Enqueue((config.Compose(root, "-f", overlay, "create", "--no-recreate", "--pull", "never", "caddy"), ""));
        steps.Enqueue((lookup, "proxy"));
        steps.Enqueue((["inspect", "proxy"], "[" + proxy.GetRawText() + "]"));
        steps.Enqueue((["image", "inspect", image], JsonSerializer.Serialize(new[]
        {
            new { Id = payload, Os = "linux", Architecture = config.RuntimePlatform.Split('/')[1], RepoDigests = new[] { image } }
        })));
        steps.Enqueue((config.Compose(root, "up", "-d", "--no-recreate", "--pull", "never", "--wait", "--wait-timeout", "180", "wayfarer"), ""));
        steps.Enqueue((["start", "proxy"], ""));
        var runner = new Mock<IProcessRunner>();
        runner.Setup(process => process.RunAsync(It.IsAny<string[]>(), null, It.IsAny<CancellationToken>(), null))
            .ReturnsAsync((string[] args, string? _, CancellationToken _, Action<string>? _) =>
            {
                var (expected, output) = steps.Dequeue();
                Assert.Equal(expected, args);
                return new ProcessResult(0, output);
            });
        var terminal = new Mock<ITerminal>();
        var diagnostics = new InvalidOperationException("Reached live diagnostics.");
        terminal.Setup(value => value.Write(It.Is<string>(message => message.StartsWith("Deployment:")))).Throws(diagnostics);

        var result = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DeploymentLifecycle(runner.Object, terminal.Object).RunAsync(root, config, operation, default));

        Assert.Same(diagnostics, result);
        Assert.Empty(steps);
    }

    /// <summary>Represents a retained proxy with its selected configuration and named TLS volumes.</summary>
    private static JsonElement InspectedProxy(Deployment config, string payload, bool running = false, string? policy = null) =>
        JsonSerializer.SerializeToElement(new
        {
            Image = payload,
            Config = new
            {
                Image = "caddy@" + config.CaddyDigest,
                Cmd = new[] { "caddy", "run", "--config", "/etc/caddy/Caddyfile", "--adapter", "caddyfile" },
                Env = new[] { "PUBLIC_HOST=" + config.Hostname },
                Labels = new Dictionary<string, string> { ["com.docker.compose.project"] = config.Project,
                    ["com.docker.compose.service"] = "caddy", ["com.docker.compose.project.working_dir"] = config.Bundle,
                    ["com.docker.compose.project.config_files"] = Path.Combine(config.Bundle, "compose.yaml") +
                        (policy is null ? "" : "," + Path.ChangeExtension(policy, ".yaml")) }
            },
            State = new { Running = running },
            Mounts = new object[] {
                new { Type = "volume", Name = config.Project + "_caddy-data", Destination = "/data", RW = true },
                new { Type = "volume", Name = config.Project + "_caddy-config", Destination = "/config", RW = true },
                new { Type = "bind", Source = policy ?? Path.Combine(config.Bundle, "caddy/Caddyfile"), Destination = "/etc/caddy/Caddyfile", RW = false } },
            NetworkSettings = new { Networks = new Dictionary<string, object> { [config.Project + "_edge"] = new { } } }
        });

    /// <summary>Existing restore helpers have their own project label and must not be mistaken for managed proxy services.</summary>
    [Fact]
    public async Task RestoreFenceRetainsHistoricalHelperLabelContract()
    {
        var config = new Deployment { Bundle = "/trusted/source", Project = "replacement", Hostname = "wayfarer.example.org" };
        var helper = JsonSerializer.SerializeToElement(new
        {
            Config = new { Image = "ghcr.io/stef-k/wayfarer-db@" + config.DbDigest,
                Labels = new Dictionary<string, string> { ["wayfarer.restore-helper"] = config.Project } },
            Mounts = Array.Empty<object>()
        });
        var plan = new RestorePlan(Guid.NewGuid(), "/root", config, Guid.NewGuid(), Guid.NewGuid(), new string('a', 64),
            DateTimeOffset.UnixEpoch, "quiesced", "bundle", "capture", "restore", null, Guid.NewGuid().ToString("N"), false, true, true);
        var runner = new ProxyImage("unused", helper);
        await new RestoreFencing(runner).StopOwnedAsync(new RestoreReceipt
            { Plan = plan, PlanHash = plan.Hash(), Containers = ["proxy"] }, default);
        Assert.Equal(new[] { "update", "stop" }, runner.Mutations);
    }

    /// <summary>Only Docker's independently inspected content-addressed native image facts are substituted.</summary>
    private sealed class ProxyImage(string id, JsonElement? proxy = null) : IProcessRunner
    {
        public List<string> Mutations { get; } = [];

        /// <summary>Only inspect/list results are supplied; actual fencing commands are recorded as product behavior.</summary>
        public Task<ProcessResult> RunAsync(string[] args, string? input, CancellationToken cancellation, Action<string>? lineOutput = null)
        {
            if (args[0] == "ps") return Task.FromResult(new ProcessResult(0, "proxy"));
            if (args is ["inspect", "proxy"]) return Task.FromResult(new ProcessResult(0, "[" + proxy!.Value.GetRawText() + "]"));
            if (args is ["wait", "proxy"]) return Task.FromResult(new ProcessResult(0, "0"));
            if (args[0] is "update" or "stop")
            {
                Mutations.Add(args[0]);
                return Task.FromResult(new ProcessResult(0, ""));
            }
            Assert.Equal(new[] { "image", "inspect", "caddy@" + ReleaseContract.LegacyCaddyDigest }, args);
            return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new[] { new {
                Id = id, Os = "linux", Architecture = NativePlatform.Current.Split('/')[1], RepoDigests = new[] { "caddy@" + ReleaseContract.LegacyCaddyDigest } } })));
        }
    }
}
