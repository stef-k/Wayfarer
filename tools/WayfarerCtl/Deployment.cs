using System.Text.Json;
using System.Text.RegularExpressions;

namespace WayfarerCtl;

/// <summary>Persisted non-secret discovery/config identity; unrelated cwd/environment never selects state.</summary>
public sealed record Deployment
{
    public int Schema { get; init; } = 1;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Guid Installation { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BackupPolicy? Backup { get; init; }
    /// <summary>One locally generated identity selects the complete active durable generation.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StorageGeneration { get; init; }
    /// <summary>Optional retained release identity; old operators reject this additive unknown field.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReleaseAuthority? Release { get; init; }
    /// <summary>Retains the ingress-capable operator when restore selects an older application release.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReleaseAuthority? IngressOperator { get; init; }
    /// <summary>Application release and lifecycle executable may differ after a fenced restore.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ReleaseAuthority? OperatorAuthority => IngressOperator ?? Release;

    public string Bundle { get; init; } = "";
    public string Project { get; init; } = "wayfarer";
    public string Hostname { get; init; } = "";
    public string Mode { get; init; } = "managed";
    public string AppDigest { get; init; } = "";
    public string DbDigest { get; init; } = "sha256:bd9b3bbfe1e879b56b0742646c18d0dcc9ec95180095f8f6d02e03b54feeeb61";
    /// <summary>Selected native release platform; absent historical configurations retain AMD64.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Platform { get; init; }
    /// <summary>Legacy installations have the original fixed AMD64 authority.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string RuntimePlatform => Platform ?? "linux/amd64";
    /// <summary>Historical deployments retain their proxy; release-aware deployments use exact fingerprint-bound bundle authority.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string CaddyDigest
    {
        get
        {
            if (Release is null) return ReleaseContract.LegacyCaddyDigest;
            var bundle = ReleaseBundle.Validate(Bundle);
            if (ReleaseAuthority.From(bundle) != Release) throw new IOException("Proxy release authority changed.");
            return bundle.Manifest.Images.CaddyDigest;
        }
    }
    public string EdgePrefix { get; init; } = "172.30.64";
    public int LoopbackPort { get; init; } = 8080;

    public static readonly string[] EnvironmentKeys = ["PUBLIC_HOST", "WAYFARER_DIGEST", "DB_DIGEST", "PROXY_MODE",
        "EDGE_PREFIX", "DB_PASSWORD_FILE", "DB_APP_PASSWORD_FILE", "APP_PASSWORD_FILE", "EXTERNAL_PROXY_ADDRESS",
        "LOOPBACK_ADDRESS", "LOOPBACK_PORT", "WAYFARER_PLATFORM"];

    /// <summary>Fail closed on unknown schema, identities, input expansion and unsupported proxy topology.</summary>
    public void Validate()
    {
        if (Schema is not (1 or 2 or 3 or 4) || Schema == 1 && (Installation != Guid.Empty || Backup is not null) ||
            Schema is 2 or 3 && Installation == Guid.Empty || !Path.IsPathFullyQualified(Bundle) || Bundle.IndexOfAny(['\n', '\r', '$', '"', '\'','`']) >= 0)
            throw new UsageException("Invalid installation schema or absolute bundle path.");
        Release?.Validate();
        IngressOperator?.Validate();
        if (IngressOperator is not null && Release is null)
            throw new UsageException("A retained ingress operator requires release authority.");
        if (!WayfarerRecovery.NativePlatform.Supported(RuntimePlatform) || RuntimePlatform != WayfarerRecovery.NativePlatform.Current)
            throw new UsageException("Deployment platform must match the supported native operator/host.");
        if ((Schema == 4) != (Release is not null) || Backup is not null && Installation == Guid.Empty)
            throw new UsageException("Release authority requires installation schema four.");
        ActiveStorage.Validate(this);
        Backup?.Validate();
        if (!Regex.IsMatch(Project, "^[a-z0-9][a-z0-9_-]{0,62}$")) throw new UsageException("Invalid project identity.");
        if (!Regex.IsMatch(AppDigest, "^sha256:[a-f0-9]{64}$") || !Regex.IsMatch(DbDigest, "^sha256:[a-f0-9]{64}$"))
            throw new UsageException("Immutable sha256 application and database digests are required.");
        if (Mode is not ("managed" or "external")) throw new UsageException("Proxy mode must be managed or external.");
        if (Hostname.Length > 253 || !Regex.IsMatch(Hostname, "^[a-zA-Z0-9]([a-zA-Z0-9.-]*[a-zA-Z0-9])?$") ||
            !Hostname.Contains('.') || Hostname.Split('.').Any(label => label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-')) ||
            !Hostname.Split('.').Last().Any(char.IsAsciiLetter) ||
            new[] { ".localhost", ".local", ".internal", ".home.arpa", ".test", ".invalid", ".example", ".onion", ".alt" }
                .Any(suffix => Hostname.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
            throw new UsageException("A public DNS hostname is required.");
        if (!Regex.IsMatch(EdgePrefix, @"^172\.(1[6-9]|2[0-9]|3[01])\.(0|[1-9][0-9]?|1[0-9]{2}|2[0-4][0-9]|25[0-5])$") ||
            LoopbackPort is < 1 or > 65535) throw new UsageException("Invalid private edge /24 or loopback port.");
    }

    /// <summary>Inspect bundle inputs before any Compose operation; no script execution is needed.</summary>
    public void CheckBundle()
    {
        Validate();
        foreach (var file in new[] { "compose.yaml", "external.yaml", "caddy/Caddyfile", "db/20-wayfarer.sh", "config/deployment.env.example" })
        {
            var path = Path.Combine(Bundle, file);
            ProtectedFiles.SafePath(path);
            if (!File.Exists(path)) throw new UsageException("Required bundle file missing; obtain the complete trusted bundle.");
        }
    }

    /// <summary>Read the one explicit installation identity and verify its generated Compose input.</summary>
    public static Deployment Load(string root) => Load(root, root);

    /// <summary>Validate initial staged inputs against their final installation paths and retained release authority.</summary>
    internal static Deployment Load(string root, string inputs)
    {
        ProtectedFiles.SafePath(root);
        ProtectedFiles.Check(root, 0, directory: true);
        ProtectedFiles.SafePath(inputs);
        ProtectedFiles.Check(inputs, 0, directory: true);
        var path = Path.Combine(inputs, "installation.json");
        ProtectedFiles.Check(path, 0);
        if (new FileInfo(path).Length > 262144) throw new UsageException("Installation configuration exceeds its bound.");
        var config = JsonSerializer.Deserialize<Deployment>(File.ReadAllText(path), new JsonSerializerOptions
        { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow })
            ?? throw new UsageException("Missing installation identity.");
        config.CheckBundle();
        if (config.Release is { } release) ReleaseStore.Select(root, release).Corroborate(config);
        if (config.IngressOperator is { } owner)
            TripDispatchIngress.RequireOperator(ReleaseStore.Select(root, owner).Manifest);
        if (config.Backup is not null && !InstallationCompletion.HasCompletionEvidence(root))
            throw new UsageException("Incomplete setup cannot use backup schema/policy.");
        var environment = inputs == root ? config.EnvironmentPath(root) : Path.Combine(inputs, "deployment.env");
        ProtectedFiles.Check(environment, 0);
        if (File.ReadAllText(environment) != config.EnvironmentFile(root))
            throw new UsageException("Configuration differs from installation identity; reconcile it explicitly before operation.");
        ActiveStorage.Check(root, config);
        return config;
    }

    /// <summary>Immutable release-specific inputs let one installation pointer commit the deployment transition.</summary>
    public string EnvironmentPath(string root)
    {
        var retained = Release is null ? null : Path.Combine(root, "deployment-generations", Release.Fingerprint, "deployment.env");
        return retained is not null && File.Exists(retained) ? retained : Path.Combine(root, "deployment.env");
    }

    /// <summary>Literal non-secret interpolation file; credentials are always bounded mounted files.</summary>
    public string EnvironmentFile(string root) => $"PUBLIC_HOST={Hostname}\nWAYFARER_DIGEST={AppDigest}\nDB_DIGEST={DbDigest}\n" +
        $"PROXY_MODE={Mode}\nEDGE_PREFIX={EdgePrefix}\nDB_PASSWORD_FILE={root}/secrets/db-password\n" +
        $"DB_APP_PASSWORD_FILE={root}/secrets/db-app-password\nAPP_PASSWORD_FILE={root}/secrets/app-password\n" +
        $"EXTERNAL_PROXY_ADDRESS={EdgePrefix}.1\nLOOPBACK_ADDRESS=127.0.0.1\nLOOPBACK_PORT={LoopbackPort}\n" +
        (Platform is null ? "" : $"WAYFARER_PLATFORM={RuntimePlatform}\n");

    /// <summary>Fixed project and explicit mode prevent ambient Compose files/profiles selecting resources.</summary>
    public string[] Compose(string root, params string[] arguments)
    {
        var prefix = new List<string> { "compose", "--project-name", Project, "--project-directory", Bundle,
            "--env-file", EnvironmentPath(root), "-f", Path.Combine(Bundle, "compose.yaml") };
        if (Mode == "managed") prefix.AddRange(["--profile", "managed"]);
        else prefix.AddRange(["-f", Path.Combine(Bundle, "external.yaml")]);
        if (StorageGeneration is not null) prefix.AddRange(["-f", ActiveStorage.OverlayPath(root, this)]);
        return [.. prefix, .. arguments];
    }

    /// <summary>Validate all consumer copies and their common private parent without exposing bytes.</summary>
    public static void CheckSecrets(string root)
    {
        var directory = Path.Combine(root, "secrets");
        ProtectedFiles.Check(directory, 0, directory: true);
        foreach (var (name, owner) in new[] { ("db-password", 0u), ("db-app-password", 999u), ("app-password", 1654u) })
        {
            var path = Path.Combine(directory, name);
            ProtectedFiles.Check(path, owner);
            if (!Regex.IsMatch(File.ReadAllText(path), "^[A-F0-9]{64}$")) throw new UsageException("Invalid generated secret material.");
        }
        var app = File.ReadAllText(Path.Combine(directory, "app-password"));
        if (app != File.ReadAllText(Path.Combine(directory, "db-app-password")) || app == File.ReadAllText(Path.Combine(directory, "db-password")))
            throw new UsageException("Credential copies do not match the distinct-role contract.");
    }
}
