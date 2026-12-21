using Wayfarer.Tests.Infrastructure;
using Moq;
using System.Net;
using System.Net.Sockets;
using WayfarerCtl;
using Xunit;

namespace Wayfarer.Tests.Services;

/// <summary>Exercise refusal through the operator's actual endpoint probe and helper lifecycle.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class ManagedDiagnosticTests
{
    /// <summary>Only a conflicting bind establishes overlap, and only external mode offers a port choice.</summary>
    [Fact]
    public void OccupiedExternalPortFailsBeforeMutation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var error = Assert.Throws<UsageException>(() => Preflight.CheckPorts(new Deployment
            { Mode = "external", LoopbackPort = port }));
        Assert.Contains($"bind TCP IPv4 loopback port={port}", error.Message);
        Assert.Contains("overlapping", error.Message);
        Assert.Contains("another external", error.Message);
    }

    /// <summary>A construction failure precedes any bind or installation and still maps to setup exit two.</summary>
    [Fact]
    public void ConstructionFailureReportsResourcePrerequisite()
    {
        var error = Assert.Throws<UsageException>(() => Preflight.CheckPorts(new Deployment { Mode = "managed" },
            (_, _) => throw new SocketException((int)SocketError.TooManyOpenSockets)));
        Assert.Contains("construct TCP IPv4 wildcard port=80", error.Message);
        Assert.Contains("descriptor limits", error.Message);
        Assert.DoesNotContain("conflict", error.Message);
        Assert.Equal(2, new Setup(new ProcessRunner(), new Terminal()).ReportFailure(error, Setup.Recovery.Retry));
    }

    /// <summary>Fail marker creation after active replacement, then independently corrupt a completed save.</summary>
    [Fact, Trait("Category", "RequiresRoot")]
    public async Task ActiveVisibilityDoesNotProveAuthorizationAndFailedLookupCannotUndoIt()
    {
        using var root = new TestDirectory();
        using var destination = new TestDirectory();
        using var releases = new ReleaseBundleTests();
        File.SetUnixFileMode(root.Path, ProtectedFiles.PrivateDirectory);
        var bundle = releases.RetainOperator(root.Path, "1.9.21", runningOperator: false);
        var receipt = ManagedHistoryUpgradePostgresTests.Receipt(root.Path, destination.Path, bundle) with
            { Phase = UpdatePhase.Authorized };
        var marker = Path.Combine(root.Path, "recovery-control", "update-in-progress");
        Directory.CreateDirectory(marker);
        var failed = new UpdateAdmission(false);
        Assert.ThrowsAny<Exception>(() => failed.Authorize(root.Path, receipt));
        Assert.Equal(UpdatePhase.Authorized, UpdateReceipt.Load(root.Path)?.Phase);
        Assert.Equal("unconfirmed", failed.Authorization);

        using var independent = new TestDirectory();
        File.SetUnixFileMode(independent.Path, ProtectedFiles.PrivateDirectory);
        Directory.CreateDirectory(Path.Combine(independent.Path, "recovery-control"));
        var plan = receipt.Plan with { Root = independent.Path, Operation = Guid.NewGuid() };
        var second = receipt with { Plan = plan, PlanHash = plan.Hash() };
        var completed = new UpdateAdmission(false);
        completed.Authorize(independent.Path, second);
        File.WriteAllText(UpdateReceipt.PathFor(independent.Path), "{");
        var terminal = new Mock<ITerminal>();
        var command = new UpdateCommands(Mock.Of<IProcessRunner>(), terminal.Object) { Admission = completed };
        Assert.Equal(1, await command.ReportIncompleteAsync(independent.Path, second, new UsageException("primary")));
        terminal.Verify(t => t.Error("primary"));
        terminal.Verify(t => t.Error(It.Is<string>(message => message.Contains("fencing uncertain"))));
        Assert.Equal("completed", completed.Authorization);
        Assert.Equal("execution", completed.Stage);
    }

    /// <summary>A secondary stop/inspection failure must never replace a failed wait.</summary>
    [Theory]
    [InlineData(true, "helper-wait")]
    [InlineData(false, "helper-cleanup")]
    public async Task HelperCleanupRetainsFirstFailure(bool failWait, string expected)
    {
        var runner = new FailingHelper(failWait);
        var admission = new UpdateAdmission(false);
        var verifier = new ReleaseImagesVerifier(runner) { Admission = admission };
        var helper = new RestoreContainers(runner) { Admission = admission };
        var error = await Assert.ThrowsAsync<IOException>(() =>
            verifier.ProbeAsync(helper, "wayfarer-release-restore-probe", [], default));
        Assert.Equal(failWait ? "wait" : "ps", error.Message);
        Assert.Equal(expected, admission.Stage);
        Assert.True(admission.CleanupFailed);
        Assert.Equal(!failWait, admission.CleanupOnly);
        Assert.Equal("before-save", admission.Authorization);
    }

    /// <summary>Inspection uncertainty after success survives later progress without changing the exit.</summary>
    [Theory]
    [InlineData(0, "false", false)]
    [InlineData(1, "", true)]
    [InlineData(0, "true", true)]
    public async Task SuccessfulHelperRequiresConfirmedRemoval(int inspect, string running, bool uncertain)
    {
        var runner = new InspectHelper(inspect, running);
        var admission = new UpdateAdmission(false);
        var verifier = new ReleaseImagesVerifier(runner) { Admission = admission };
        var helper = new RestoreContainers(runner) { Admission = admission };
        Assert.Equal("0", await verifier.ProbeAsync(helper, "wayfarer-release-restore-probe", [], default));
        Assert.Equal(!uncertain, runner.Removed);
        admission.Stage = "accepted";
        var terminal = new Mock<ITerminal>();
        admission.Report(terminal.Object, 0);
        terminal.Verify(t => t.Error(It.Is<string>(line =>
            line.Contains($"secondaryCleanup=False cleanupOnly={uncertain} exit=0"))));
    }

    /// <summary>Expose only inspection and removal after successful helper execution.</summary>
    private sealed class InspectHelper(int code, string state) : IProcessRunner
    {
        internal bool Removed { get; private set; }

        public Task<ProcessResult> RunAsync(string[] args, string? input, CancellationToken cancellation,
            Action<string>? lineOutput = null)
        {
            if (args[0] == "rm") Removed = true;
            return Task.FromResult(args[0] == "inspect" ? new ProcessResult(code, state) : new ProcessResult(0, "0"));
        }
    }

    /// <summary>Only the wait and cleanup commands fail. No Docker daemon is used.</summary>
    private sealed class FailingHelper(bool failWait) : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string[] args, string? input, CancellationToken cancellation,
            Action<string>? lineOutput = null)
        {
            if (args[0] is "ps" or "inspect" || failWait && args[0] == "wait") throw new IOException(args[0]);
            return Task.FromResult(new ProcessResult(0, "0"));
        }
    }
}
