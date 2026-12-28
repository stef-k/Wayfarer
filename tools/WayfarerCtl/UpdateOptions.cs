namespace WayfarerCtl;

/// <summary>Exact update grammar has no bypass or implicit non-interactive authorization.</summary>
public sealed record UpdateOptions(string? Bundle = null, bool Plan = false, string? Accept = null,
    Guid? Resume = null, Guid? Abort = null, Guid? Restore = null, string? PublicVersion = null, bool ReplaceRelease = false, bool PromotePlanning = false)
{
    public static UpdateOptions Parse(string[] args)
    {
        if (args is ["--promote-planning", "--bundle", var target, "--plan"])
        {
            BackupPolicy.LiteralPath(target);
            return new(Bundle: target, Plan: true, PromotePlanning: true);
        }
        if (args is ["--replace-release", .. var replacement])
        {
            var parsed = Parse(replacement);
            if (!parsed.Plan || parsed.ReplaceRelease || parsed.PromotePlanning) throw new UsageException("Replacement mode is one explicit planning choice only.");
            return parsed with { ReplaceRelease = true };
        }
        if (args is ["--plan"]) return new(Plan: true, PublicVersion: "latest");
        if (args is [var version, "--plan"])
        {
            if (!ReleaseContract.VersionSyntax(version)) throw new UsageException("Update requires an exact X.Y.Z version.");
            return new(Plan: true, PublicVersion: version);
        }
        if (args is ["--bundle", var bundle, "--plan"])
        {
            BackupPolicy.LiteralPath(bundle);
            return new(Bundle: bundle, Plan: true);
        }
        if (args is ["--accept-plan", var hash] && ReleaseContract.Hash(hash)) return new(Accept: hash);
        if (args is [var action, var id] && Guid.TryParseExact(id, "D", out var operation) && operation != Guid.Empty)
            return action switch
            {
                "--resume" => new(Resume: operation),
                "--abort" => new(Abort: operation),
                "--restore" => new(Restore: operation),
                _ => throw new UsageException("Unknown update recovery action.")
            };
        throw new UsageException("Use update [X.Y.Z] --plan, [--replace-release|--promote-planning] --bundle /trusted/bundle --plan, --accept-plan SHA256, or --resume|--abort|--restore OPERATION.");
    }

    /// <summary>Candidate execution exists only in explicitly compiled disposable qualification operators.</summary>
    internal static bool QualificationCandidates(string root, string project)
    {
#if UPDATE_QUALIFICATION
        return root.StartsWith("/tmp/wayfarer-533-", StringComparison.Ordinal) &&
            System.Text.RegularExpressions.Regex.IsMatch(project, "^wayfarer-648-[a-f0-9]{10}$");
#else
        return false;
#endif
    }

    /// <summary>Ordering does not grant compatibility: the exact retained source fingerprint must be declared.</summary>
    public static ReleaseSourceBoundary Boundary(ReleaseBundle current, ReleaseBundle target, bool candidates = false, bool replacement = false)
    {
        var source = current.Manifest;
        var next = target.Manifest;
        if ((!candidates && (source.Status != "stable" || next.Status != "stable")) ||
            source.Platform != next.Platform || Version.Parse(next.Version) <= Version.Parse(source.Version) ||
            source.Images.PlatformDigest == next.Images.PlatformDigest ||
            source.Images.DatabaseDigest != next.Images.DatabaseDigest || !replacement && source.Images.CaddyDigest != next.Images.CaddyDigest)
            throw new UsageException("Update requires a later supported release and unchanged DB/proxy authority.");
        if (replacement) CaddyReplacement.Require(current, target);
        var boundary = next.Sources.SingleOrDefault(value => value.Fingerprint == current.Fingerprint && value.Version == source.Version)
            ?? throw new UsageException("Target does not authorize this exact source release.");
        if (!boundary.ExactOrderedPrefix || boundary.ReferenceSeeding || boundary.TerminalMigration != source.Application.TerminalMigration ||
            !next.Application.Migrations.Take(source.Application.Migrations.Length).SequenceEqual(source.Application.Migrations))
            throw new UsageException("Unsupported migration prefix or reference seeding boundary.");
        ReleaseContract.RequireUse(next, ReleaseCommands.OperatorVersion);
        var protocol = Protocol(source, next, replacement);
        // Protocol 1 retains the installed operator and cannot repair a pre-replacement floor.
        if (PlanningIngressPolicy.Supports(source)) TripDispatchIngress.RequirePlanningOperator(source);
        if (PlanningIngressPolicy.Supports(next)) TripDispatchIngress.RequirePlanningOperator(next);
        if (TripDispatchIngress.Capable(next)) TripDispatchIngress.RequireOperator(next);
        if (TripDispatchIngress.Capable(source) && !TripDispatchIngress.Capable(next))
            throw new UsageException("Update would lose the Trip dispatch floor.");
        if (!ReleaseContract.CurrentOperator.UpdateReceiptSchemas.Contains(protocol) || !next.Operator.UpdateReceiptSchemas.Contains(protocol))
            throw new UsageException("Operator cannot own this update receipt protocol.");
        return boundary;
    }

    /// <summary>Both ingress promotions require the target-owned protocol and exact target executable.</summary>
    internal static int Protocol(ReleaseManifest source, ReleaseManifest target, bool replacement) =>
        replacement ? 2 : IsPlanningPromotion(source, target) || TripDispatchIngress.Capable(target) && !TripDispatchIngress.Capable(source) ? 3 : 1;

    /// <summary>Detects when a target first claims the retained Planning and lifecycle policy.</summary>
    internal static bool IsPlanningPromotion(ReleaseManifest source, ReleaseManifest target) =>
        !PlanningIngressPolicy.Supports(source) && PlanningIngressPolicy.Supports(target);

    /// <summary>The authenticated replacement bridge uses its own flag and protocol for first activation.</summary>
    internal static void RequirePlanningBoundary(ReleaseManifest source, ReleaseManifest target, bool promotion, bool replacement)
    {
        if (promotion != (!replacement && IsPlanningPromotion(source, target)) ||
            promotion && (source.Application.CompiledVersion != TripDispatchIngress.MinimumOperator ||
                target.Application.CompiledVersion != PlanningIngressPolicy.Minimum || !TripDispatchIngress.Capable(source)))
            throw new UsageException("Planning promotion requires the exact v1.9.23 source and v1.9.24 target with --promote-planning.");
    }

    /// <summary>Exact ownership follows the authorized update protocol, including a retained operator after restore.</summary>
    internal static void RequireOwner(UpdatePlan plan)
    {
        var expected = plan.UpdateProtocol switch
        {
            1 => plan.Current.OperatorAuthority,
            2 or 3 => plan.Target.Release,
            _ => throw new IOException("Unknown update protocol.")
        };
        if (plan.OperatorOwner != expected) throw new IOException("Update protocol/operator owner mismatch.");
    }
}
