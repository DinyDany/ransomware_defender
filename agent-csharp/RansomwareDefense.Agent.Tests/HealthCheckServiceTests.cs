using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Configuration;
using RansomwareDefense.Agent.Health;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Monitoring;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class HealthCheckServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-health-{Guid.NewGuid():N}");

    [Fact]
    public async Task RunHealthCheckAsync_ReturnsHealthy_WhenAllComponentsAreAvailable()
    {
        var service = CreateService();

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("healthy", record.OverallStatus);
        Assert.Equal("DemoSafe", record.ActiveProfile);
        Assert.Empty(record.ProfileWarnings);
        Assert.True(record.PythonApiAvailable);
        Assert.Equal("ok", record.PythonApiHealthStatus);
        Assert.True(record.SysmonLogAvailable);
        Assert.True(record.EnableSysmonEventMonitor);
        Assert.True(record.EnableFileActivityMonitor);
        Assert.True(record.DryRun);
        Assert.True(record.ResponseEngineEnabled);
        Assert.False(record.AllowProcessTermination);
        Assert.True(record.ProcessAttributionEnabled);
        Assert.Equal("heuristic_v1", record.AttributionMode);
        Assert.Equal(0, record.ProcessCacheSize);
        Assert.True(record.FeatureColumnsLoaded);
        Assert.Equal(36, record.FeatureColumnCount);
        Assert.True(record.LogsDirectoryWritable);
        Assert.Empty(record.Warnings);
    }

    [Fact]
    public async Task RunHealthCheckAsync_ReturnsDegraded_WhenPythonApiIsUnavailable()
    {
        var service = CreateService(probe: new FakeHealthDependencyProbe
        {
            PythonApiHealth = new PythonApiHealthResult(
                false,
                "unavailable",
                "Python API is not available; REST_SYSMON scoring may be unavailable.")
        });

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("degraded", record.OverallStatus);
        Assert.False(record.PythonApiAvailable);
        Assert.Contains("Python API is not available; REST_SYSMON scoring may be unavailable.", record.Warnings);
    }

    [Fact]
    public async Task RunHealthCheckAsync_ReturnsDegraded_WhenSysmonIsEnabledButUnavailable()
    {
        var service = CreateService(probe: new FakeHealthDependencyProbe
        {
            SysmonHealth = new SysmonHealthResult(false, "Sysmon log is not available.")
        });

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("degraded", record.OverallStatus);
        Assert.False(record.SysmonLogAvailable);
        Assert.Contains("Sysmon log is not available.", record.Warnings);
    }

    [Fact]
    public async Task RunHealthCheckAsync_ReturnsUnhealthy_WhenLogsDirectoryIsNotWritable()
    {
        var service = CreateService(probe: new FakeHealthDependencyProbe
        {
            LogsDirectoryWritable = false,
            LogsDirectoryWarning = "Logs directory is not writable: access denied"
        });

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("unhealthy", record.OverallStatus);
        Assert.False(record.LogsDirectoryWritable);
        Assert.Contains("Logs directory is not writable: access denied", record.Warnings);
    }

    [Fact]
    public async Task RunHealthCheckAsync_ReportsFeatureColumnCount()
    {
        var service = CreateService(probe: new FakeHealthDependencyProbe
        {
            FeatureColumnCount = 42
        });

        var record = await service.RunHealthCheckAsync();

        Assert.True(record.FeatureColumnsLoaded);
        Assert.Equal(42, record.FeatureColumnCount);
    }

    [Fact]
    public async Task RunHealthCheckAsync_WarnsWhenTerminationIsConfiguredButDryRunPreventsRealActions()
    {
        var options = CreateOptions();
        options.Response.AllowProcessTermination = true;
        var service = CreateService(
            options,
            profileValidation: new ProfileValidationResult(
                "DemoSafe",
                ["Process termination is enabled in config but DryRun prevents real actions."]));

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("degraded", record.OverallStatus);
        Assert.Contains("Process termination is enabled in config but DryRun prevents real actions.", record.Warnings);
        Assert.Contains("Process termination is enabled in config but DryRun prevents real actions.", record.ProfileWarnings);
    }

    [Fact]
    public async Task RunHealthCheckAsync_IncludesActiveProfile()
    {
        var service = CreateService(profileValidation: new ProfileValidationResult("Research", []));

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("Research", record.ActiveProfile);
    }

    [Fact]
    public async Task RunHealthCheckAsync_DoesNotMarkControlledTerminationDemoUnhealthy_WhenSafetyConfigIsValid()
    {
        var options = CreateOptions();
        options.Profile = "ControlledTerminationDemo";
        options.DryRun = false;
        options.Response.DryRun = false;
        options.Response.AllowProcessTermination = false;
        options.Response.AllowControlledTestTermination = true;
        options.Response.AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"];
        var service = CreateService(
            options,
            profileValidation: new ProfileValidationResult("ControlledTerminationDemo", []));

        var record = await service.RunHealthCheckAsync();

        Assert.NotEqual("unhealthy", record.OverallStatus);
        Assert.Equal("ControlledTerminationDemo", record.ActiveProfile);
        Assert.False(record.DryRun);
        Assert.False(record.AllowProcessTermination);
    }

    [Fact]
    public async Task RunHealthCheckAsync_ReturnsUnhealthy_ForControlledTerminationDemoWithGeneralTermination()
    {
        var options = CreateOptions();
        options.Profile = "ControlledTerminationDemo";
        options.DryRun = false;
        options.Response.DryRun = false;
        options.Response.AllowProcessTermination = true;
        options.Response.AllowControlledTestTermination = true;
        options.Response.AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"];
        var service = CreateService(
            options,
            profileValidation: new ProfileValidationResult("ControlledTerminationDemo", []));

        var record = await service.RunHealthCheckAsync();

        Assert.Equal("unhealthy", record.OverallStatus);
        Assert.Contains("ControlledTerminationDemo must not enable general process termination.", record.Warnings);
    }

    private HealthCheckService CreateService(
        AgentOptions? options = null,
        FakeHealthDependencyProbe? probe = null,
        ProfileValidationResult? profileValidation = null,
        MonitoringRuntimeStatus? runtimeStatus = null)
    {
        Directory.CreateDirectory(_tempDirectory);
        return new HealthCheckService(
            Options.Create(options ?? CreateOptions()),
            probe ?? new FakeHealthDependencyProbe(),
            new ProcessAttributionService(Options.Create(options ?? CreateOptions())),
            profileValidation ?? new ProfileValidationResult("DemoSafe", []),
            NullLogger<HealthCheckService>.Instance, runtimeStatus: runtimeStatus);
    }

    [Fact]
    public async Task WatcherOverflowCannotReportHealthyEvenWhenDependenciesAreAvailable()
    {
        var status = new MonitoringRuntimeStatus();
        status.Overflow("file_activity");
        var result = await CreateService(runtimeStatus: status).RunHealthCheckAsync();
        Assert.Equal("unhealthy", result.OverallStatus);
        Assert.Contains(result.Warnings, warning => warning.Contains("overflow"));
    }

    [Fact]
    public async Task RunHealthCheckAsync_ReportsProcessEventQueueFailureAsUnhealthy()
    {
        var options = CreateOptions();
        options.Model.InputRepresentation = ProcessEventSchema.Representation;
        options.MonitoringScope.Mode = "FullMachineLab";
        options.MonitoringScope.LabOnly = true;
        var status = new ProcessEventMonitoringStatus();
        status.MarkFailure("Process event queue overflowed.");
        var service = new HealthCheckService(Options.Create(options), new FakeHealthDependencyProbe(),
            new ProcessAttributionService(Options.Create(options)), new ProfileValidationResult("SilradProcessEvents", []),
            NullLogger<HealthCheckService>.Instance, status);
        var report = await service.RunHealthCheckAsync();
        Assert.Equal("unhealthy", report.OverallStatus);
        Assert.Contains("Process event queue overflowed.", report.Warnings);
    }

    private AgentOptions CreateOptions()
    {
        return new AgentOptions
        {
            DryRun = true,
            JsonLogPath = Path.Combine(_tempDirectory, "events.jsonl"),
            HealthStatusPath = Path.Combine(_tempDirectory, "health_status.json"),
            HealthCheckIntervalSeconds = 60,
            Monitoring =
            {
                EnableFileActivityMonitor = true,
                EnableSysmonEventMonitor = true,
                SysmonLogName = "Microsoft-Windows-Sysmon/Operational"
            },
            Model =
            {
                Mode = "REST",
                RestEndpoint = "http://127.0.0.1:8000/predict",
                FeatureColumnsPath = Path.Combine(_tempDirectory, "silrad_feature_columns.json")
            },
            Response =
            {
                DryRun = true,
                EnableResponseEngine = true,
                AllowProcessTermination = false
            }
        };
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private sealed class FakeHealthDependencyProbe : IHealthDependencyProbe
    {
        public PythonApiHealthResult PythonApiHealth { get; init; } = new(true, "ok");

        public SysmonHealthResult SysmonHealth { get; init; } = new(true);

        public int FeatureColumnCount { get; init; } = 36;

        public bool LogsDirectoryWritable { get; init; } = true;

        public string? LogsDirectoryWarning { get; init; }

        public Task<PythonApiHealthResult> CheckPythonApiAsync(
            string restEndpoint,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(PythonApiHealth);
        }

        public SysmonHealthResult CheckSysmonLog(string logName)
        {
            return SysmonHealth;
        }

        public int GetFeatureColumnCount()
        {
            return FeatureColumnCount;
        }

        public bool CheckLogsDirectoryWritable(string logPath, out string? warning)
        {
            warning = LogsDirectoryWarning;
            return LogsDirectoryWritable;
        }
    }
}
