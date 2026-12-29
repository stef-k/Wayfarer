using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Quartz;
using Serilog;
using Serilog.Context;
using Wayfarer.Areas.Admin.Controllers;
using Wayfarer.Jobs;
using Wayfarer.Models.ViewModels;
using Wayfarer.Services;
using Wayfarer.Tests.Infrastructure;
using Xunit;
using Xunit.Sdk;

namespace Wayfarer.Tests.Services;

/// <summary>Qualifies the actual file sink, Admin reader and cleanup against one external log authority.</summary>
[Collection(OperationalLoggingCollection.Name)]
public sealed class OperationalLogStorageTests : TestBase
{
    /// <summary>Startup registers the resolved instance and the daily file is visible through Admin.</summary>
    [Fact]
    public async Task StartupFileSinkAndAdminShareExternalLogRoot()
    {
        var root = CreateTestDirectory();
        var appRoot = Path.Combine(root, "published");
        Directory.CreateDirectory(appRoot);
        await File.WriteAllTextAsync(Path.Combine(appRoot, "appsettings.json"), "{}");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = appRoot, EnvironmentName = "Production"
        });
        var expected = TestDirectory.Storage(root);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:DataRoot"] = expected.DataRoot, ["Storage:CacheRoot"] = expected.CacheRoot,
            ["Storage:LogRoot"] = expected.LogRoot, ["Storage:TempRoot"] = expected.TempRoot,
            // The legacy key cannot redirect logs.
            ["Logging:LogFilePath:Default"] = Path.Combine(appRoot, "Logs", "ignored-.log")
        });
        var storage = ApplicationConfiguration.Configure(builder);
        // Configure adds environment overrides last. Fail before opening any unexpected path.
        Assert.Equal(expected.LogRoot, storage.LogRoot);
        builder.Configuration["ConnectionStrings:DefaultConnection"] =
            "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Timeout=1";
        var request = Guid.NewGuid().ToString("N");
        var import = Guid.NewGuid().ToString("N");
        var console = await CaptureAsync(builder, storage, async () =>
        {
            await using var app = builder.Build();
            Assert.Same(storage, app.Services.GetRequiredService<StoragePaths>());
            using (LogContext.PushProperty("RequestId", request))
                Log.Error(new InvalidOperationException("Synthetic failure"), "Import {ImportId}", import);
        }, readOnlyRoot: appRoot);

        var name = $"wayfarer-{DateTime.Now:yyyyMMdd}.log";
        var controller = new LogsController(NullLogger<LogsController>.Instance, CreateDbContext(), storage, WebText);
        var list = Assert.IsType<ViewResult>(controller.Index());
        Assert.Contains(Assert.IsType<List<LogFileInfo>>(list.Model), file => file.FileName == name && file.IsCurrent);
        var download = Assert.IsType<FileStreamResult>(controller.DownloadLog(name));
        using var reader = new StreamReader(download.FileStream);
        foreach (var output in new[] { console, await reader.ReadToEndAsync() })
        {
            var line = Assert.Single(output.Split('\n'), text => text.Contains($"Import {import}"));
            Assert.Contains("RequestId", line);
            Assert.Contains(request, line);
            Assert.Contains("InvalidOperationException: Synthetic failure", output);
            Assert.Contains("Final diagnostic marker", output);
        }
        Assert.False(Directory.Exists(Path.Combine(appRoot, "Logs")));
        Assert.False(Directory.Exists(Path.Combine(appRoot, "wwwroot")));
    }

    /// <summary>Capture the real sinks through disposal without closing a pre-existing global logger.</summary>
    internal static async Task<string> CaptureAsync(WebApplicationBuilder builder, StoragePaths storage,
        Func<Task> emit, string? readOnlyRoot = null)
    {
        var previousLogger = Log.Logger;
        var previousOutput = Console.Out;
        using var console = new StringWriter();
        // Keep the original setup or assertion failure even if an independent cleanup step also fails.
        var errors = new ExceptionAggregator();
        await errors.RunAsync(async () =>
        {
            if (readOnlyRoot != null && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(readOnlyRoot, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Console.SetOut(console);
            ApplicationConfiguration.ConfigureLogging(builder, storage);
            await emit();
            Log.Information("Final diagnostic marker");
        });

        var owned = Log.Logger;
        Log.Logger = previousLogger;
        errors.Run(() => Console.SetOut(previousOutput));
        if (!ReferenceEquals(owned, previousLogger) && owned is IDisposable disposable)
            errors.Run(disposable.Dispose);
        errors.Run(() =>
        {
            if (readOnlyRoot != null && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(readOnlyRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        });
        if (errors.ToException() is { } failure)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return console.ToString();
    }

    /// <summary>An unusable configured root aborts logging setup rather than falling back into the application.</summary>
    [Fact]
    public async Task UnusableLogRootFailsClearly()
    {
        var root = CreateTestDirectory();
        var blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "not a directory");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        await Assert.ThrowsAsync<IOException>(() =>
            CaptureAsync(builder, TestDirectory.Storage(root, blocked), () => Task.CompletedTask));
        Assert.Empty(Directory.GetFiles(root, "*.log", SearchOption.AllDirectories));
    }

    /// <summary>Missing roots complete with zero deletions; arbitrary filenames and nested logs survive cleanup.</summary>
    [Fact]
    public async Task CleanupIsBoundedToDailyFilesAndMissingRootIsSafe()
    {
        var storage = TestDirectory.Storage(CreateTestDirectory());
        var detail = JobBuilder.Create<LogCleanupJob>().Build();
        var context = Mock.Of<IJobExecutionContext>(c => c.JobDetail == detail);
        var job = new LogCleanupJob(storage, NullLogger<LogCleanupJob>.Instance);
        await job.Execute(context);
        Assert.Equal("Completed", detail.JobDataMap["Status"]);
        Assert.Equal("Deleted 0 old log files", detail.JobDataMap["StatusMessage"]);
        Directory.CreateDirectory(Path.Combine(storage.LogRoot, "nested"));
        var unknown = Path.Combine(storage.LogRoot, "wayfarer-evidence.log");
        var nested = Path.Combine(storage.LogRoot, "nested", "wayfarer-20200101.log");
        foreach (var path in new[] { unknown, nested })
        {
            File.WriteAllText(path, "keep");
            File.SetCreationTime(path, DateTime.Now.AddYears(-1));
        }
        await job.Execute(context);
        Assert.True(File.Exists(unknown));
        Assert.True(File.Exists(nested));
        var controller = new LogsController(NullLogger<LogsController>.Instance, CreateDbContext(), storage, WebText);
        Assert.Empty(Assert.IsType<List<LogFileInfo>>(Assert.IsType<ViewResult>(controller.Index()).Model));
    }
}

/// <summary>Console output and Serilog configuration are process-wide.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OperationalLoggingCollection
{
    /// <summary>Serializes all tests that replace the operational logger.</summary>
    public const string Name = "Operational logging";
}
