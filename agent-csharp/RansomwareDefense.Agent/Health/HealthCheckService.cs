using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Configuration;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Health;

public sealed class HealthCheckService(
    IOptions<AgentOptions> options,
    IHealthDependencyProbe probe,
    ProcessAttributionService attributionService,
    ProfileValidationResult profileValidation,
    ILogger<HealthCheckService> logger,
    ProcessEventMonitoringStatus? processEventStatus = null,
    MonitoringRuntimeStatus? runtimeStatus = null) : BackgroundService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly AgentOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await WriteHealthStatusAsync(stoppingToken);

        var intervalSeconds = Math.Max(5, _options.HealthCheckIntervalSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(intervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await WriteHealthStatusAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
    }

    public async Task<HealthCheckRecord> RunHealthCheckAsync(CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        warnings.AddRange(profileValidation.Warnings);
        var unhealthy = false;
        if (runtimeStatus?.HasFailures == true)
        {
            unhealthy = true;
            warnings.AddRange(runtimeStatus.Failures);
        }
        if (_options.Model.IsProcessEventModel && processEventStatus?.Failure is { } monitoringFailure)
        {
            warnings.Add(monitoringFailure);
            unhealthy = true;
        }
        var isControlledTerminationDemo = string.Equals(
            profileValidation.ActiveProfile,
            "ControlledTerminationDemo",
            StringComparison.OrdinalIgnoreCase);
        var isIsolatedLabProfile =
            string.Equals(profileValidation.ActiveProfile, "IsolatedLabEnforced", StringComparison.OrdinalIgnoreCase)
            || string.Equals(profileValidation.ActiveProfile, "IsolatedLabObserveOnly", StringComparison.OrdinalIgnoreCase)
            || profileValidation.ActiveProfile.StartsWith("SilradProcessEvents", StringComparison.OrdinalIgnoreCase);
        var pythonHealth = string.Equals(_options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase)
            ? await probe.CheckPythonApiAsync(_options.Model.RestEndpoint, cancellationToken)
            : new PythonApiHealthResult(true, "not_required");
        if (!pythonHealth.Available && !string.IsNullOrWhiteSpace(pythonHealth.Warning))
        {
            warnings.Add(pythonHealth.Warning);
        }
        if (_options.Model.IsProcessEventModel && !pythonHealth.Available) unhealthy = true;

        var sysmonHealth = probe.CheckSysmonLog(_options.Monitoring.SysmonLogName);
        if (!_options.Monitoring.EnableSysmonEventMonitor)
        {
            warnings.Add("Sysmon monitoring is disabled.");
        }

        if (_options.Monitoring.EnableSysmonEventMonitor && !sysmonHealth.Available)
        {
            warnings.Add(sysmonHealth.Warning ?? "Sysmon log is not available.");
            if (_options.Model.IsProcessEventModel) unhealthy = true;
        }

        if (!_options.Monitoring.EnableFileActivityMonitor && !_options.Monitoring.EnableSysmonEventMonitor)
        {
            warnings.Add("No monitoring source is enabled.");
            unhealthy = true;
        }

        var featureColumnCount = probe.GetFeatureColumnCount();
        if (featureColumnCount == 0)
        {
            warnings.Add("SILRAD feature columns could not be loaded.");
        }

        var logsWritable = probe.CheckLogsDirectoryWritable(_options.HealthStatusPath, out var logsWarning);
        if (!logsWritable && !string.IsNullOrWhiteSpace(logsWarning))
        {
            warnings.Add(logsWarning);
            unhealthy = true;
        }

        if ((!_options.DryRun || !_options.Response.DryRun) && !isControlledTerminationDemo && !isIsolatedLabProfile)
        {
            warnings.Add("DryRun is disabled; this prototype is expected to run in DryRun mode.");
            unhealthy = true;
        }

        if (isIsolatedLabProfile)
        {
            warnings.Add("Isolated lab profile is active. Use only on a network-isolated lab machine.");
            if (!string.Equals(_options.MonitoringScope.Mode, "FullMachineLab", StringComparison.OrdinalIgnoreCase)
                || !_options.MonitoringScope.LabOnly)
            {
                warnings.Add("Isolated lab profile requires MonitoringScope.Mode=FullMachineLab and LabOnly=true.");
                unhealthy = true;
            }
        }

        if (isControlledTerminationDemo)
        {
            var allowedNames = _options.Response.AllowedTestProcessNames;
            var safeWorkerOnly = allowedNames.Count == 1
                && string.Equals(
                    allowedNames[0],
                    "RansomwareDefense.SafeWorker",
                    StringComparison.OrdinalIgnoreCase);

            if (_options.Response.AllowProcessTermination)
            {
                warnings.Add("ControlledTerminationDemo must not enable general process termination.");
                unhealthy = true;
            }

            if (!_options.Response.AllowControlledTestTermination)
            {
                warnings.Add("ControlledTerminationDemo requires AllowControlledTestTermination=true.");
                unhealthy = true;
            }

            if (!safeWorkerOnly)
            {
                warnings.Add("ControlledTerminationDemo may only allow RansomwareDefense.SafeWorker.");
                unhealthy = true;
            }

            if (_options.DryRun || _options.Response.DryRun)
            {
                warnings.Add("ControlledTerminationDemo is selected, but DryRun is still enabled; no test process will be terminated.");
            }
        }

        if (_options.Response.AllowProcessTermination && (_options.DryRun || _options.Response.DryRun))
        {
            warnings.Add("Process termination is enabled in config but DryRun prevents real actions.");
        }

        if (isControlledTerminationDemo
            && profileValidation.Warnings.Any(warning =>
                warning.Contains("non-SafeWorker", StringComparison.OrdinalIgnoreCase)
                || warning.Contains("General process termination", StringComparison.OrdinalIgnoreCase)))
        {
            unhealthy = true;
        }

        var overallStatus = unhealthy
            ? "unhealthy"
            : warnings.Count == 0 ? "healthy" : "degraded";

        return new HealthCheckRecord(
            DateTimeOffset.UtcNow,
            overallStatus,
            profileValidation.ActiveProfile,
            profileValidation.Warnings,
            pythonHealth.Available,
            pythonHealth.Status,
            _options.Model.Mode,
            _options.Model.RestEndpoint,
            sysmonHealth.Available,
            _options.Monitoring.EnableSysmonEventMonitor,
            _options.Monitoring.EnableFileActivityMonitor,
            _options.DryRun,
            _options.Response.EnableResponseEngine,
            _options.Response.AllowProcessTermination,
            _options.Attribution.EnableProcessAttribution,
            attributionService.ProcessCacheSize,
            "heuristic_v1",
            featureColumnCount > 0,
            featureColumnCount,
            logsWritable,
            warnings) { CollectionHealth = runtimeStatus?.Snapshot() };
    }

    public async Task<HealthCheckRecord> WriteHealthStatusAsync(CancellationToken cancellationToken = default)
    {
        var record = await RunHealthCheckAsync(cancellationToken);
        var path = Path.GetFullPath(_options.HealthStatusPath);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(record, SerializerOptions);
            await File.WriteAllTextAsync(path, json + Environment.NewLine, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not write health status file: {Path}", path);
        }

        Console.WriteLine(
            $"health_status={record.OverallStatus} active_profile={record.ActiveProfile} " +
            $"python_api_available={record.PythonApiAvailable} " +
            $"sysmon_available={record.SysmonLogAvailable} dryRun={record.DryRun} " +
            $"response_engine_enabled={record.ResponseEngineEnabled}");
        logger.LogInformation(
            "Health status {OverallStatus}; Python API available: {PythonApiAvailable}; Sysmon available: {SysmonLogAvailable}; DryRun: {DryRun}; Response engine enabled: {ResponseEngineEnabled}",
            record.OverallStatus,
            record.PythonApiAvailable,
            record.SysmonLogAvailable,
            record.DryRun,
            record.ResponseEngineEnabled);
        return record;
    }
}
