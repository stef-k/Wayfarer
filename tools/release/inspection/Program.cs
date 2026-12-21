using System.Text.Json;
using WayfarerCtl;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

// Read only the acquired JSON. Never open candidate paths or invoke the recorded operator.
using var evidence = JsonDocument.Parse(Console.OpenStandardInput());
var record = evidence.RootElement;
// A live fixture has no accepted forward receipt yet. Verify only the original joined
// authorization and return a bounded refusal for malformed protected input.
if (args is ["--joined-plan-only"])
{
    try
    {
        var plan = JoinedAuthorization(record.GetProperty("joinedRestoreReceipt")).Plan;
        if (plan.Operation == Guid.Empty || plan.Archive == Guid.Empty || plan.SourceInstallation == Guid.Empty)
            Environment.ExitCode = 1;
    }
    catch (Exception error) when (error is JsonException or IOException or InvalidOperationException or KeyNotFoundException)
    {
        Environment.ExitCode = 1;
    }
    return;
}

var joined = JoinedAuthorization(record.GetProperty("joinedRestoreReceipt"));
var root = joined.Plan.Root;
joined.Plan.Target.Validate();
var restored = JsonSerializer.Deserialize<Deployment>(joined.NewConfiguration ?? "")
    ?? throw new IOException("Missing restored configuration.");
restored.Validate();
if (restored.StorageGeneration != joined.EffectivePlan.CandidateGeneration)
    throw new IOException("Wrong effective restore generation.");
foreach (var key in new[] { "interruptedReceipt", "restoredReceipt", "acceptedReceipt" })
{
    var receipt = record.GetProperty(key).Deserialize<UpdateReceipt>()
        ?? throw new IOException("Missing update.");
    receipt.Validate(root);
    var plan = receipt.Plan;
    // Refuse unknown or defaulted fields that the typed hash would silently omit or supply.
    if (!JsonElement.DeepEquals(record.GetProperty(key).GetProperty("Plan"), JsonSerializer.SerializeToElement(plan)))
        throw new IOException("Plan differs from its typed representation.");
    if (plan.Current.EnvironmentFile(root) != plan.OldEnvironment)
        throw new IOException("Retained deployment environment changed.");
    plan.Capacity.Validate();
}


// Recompute the original typed plan hash before trusting a retained restore binding.
static RestoreReceipt JoinedAuthorization(JsonElement element)
{
    var joined = element.Deserialize<RestoreReceipt>()
        ?? throw new IOException("Missing joined restore.");
    // RestoreReceipt.Validate also opens the local handoff. Inspect the original authorization
    // here and leave physical handoff validation to the installation's restore command.
    if (joined.Plan is null || !JsonElement.DeepEquals(element.GetProperty("Plan"),
            JsonSerializer.SerializeToElement(joined.Plan)) ||
        joined.Plan.Hash() != joined.PlanHash || joined.CandidateAttempt is < 0 or > 100)
        throw new IOException("Invalid original restore authorization.");
    return joined;
}
