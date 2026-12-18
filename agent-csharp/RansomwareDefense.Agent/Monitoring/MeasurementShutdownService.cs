using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Health;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Reporting;

namespace RansomwareDefense.Agent.Monitoring;

/// <summary>Local runner handshake: freeze producers, drain, flush, report, acknowledge.</summary>
public sealed class MeasurementShutdownService(
    IOptions<AgentOptions> options, IServiceProvider services, IHostApplicationLifetime lifetime,
    MonitoringRuntimeStatus status, JsonEventLogger eventLogger,
    ILogger<MeasurementShutdownService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var requestPath = options.Value.MeasurementStopRequestPath;
        if (string.IsNullOrWhiteSpace(requestPath)) return;
        requestPath = Path.GetFullPath(requestPath);
        try
        {
            while (!File.Exists(requestPath)) await Task.Delay(100, stoppingToken);
        }
        catch (OperationCanceledException) { return; }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(options.Value.MeasurementDrainTimeoutSeconds, 5, 120)));
        var drained = false;
        try
        {
            var token = timeout.Token;
            var reports = services.GetRequiredService<DetectionReportService>();
            await reports.StopAsync(token);
            await services.GetRequiredService<ProcessMonitor>().StopAsync(token);
            var fileMonitor = services.GetService<FileActivityMonitor>();
            var sysmon = OperatingSystem.IsWindows() ? services.GetService<SysmonEventMonitor>() : null;
            fileMonitor?.StopAcquisition();
            if (OperatingSystem.IsWindows()) sysmon?.StopAcquisition();
            if (fileMonitor is not null) await fileMonitor.DrainAsync(token);
            if (OperatingSystem.IsWindows() && sysmon is not null) await sysmon.DrainAsync(token);
            var windows = services.GetService<WindowEvaluationService>();
            if (windows is not null) await windows.StopAsync(token);
            await services.GetRequiredService<SilradProcessWindowAggregator>().FlushAllWindowsAsync("measurement_finalization", token);
            await eventLogger.FlushAsync(token);
            await services.GetRequiredService<HealthCheckService>().WriteHealthStatusAsync(token);
            await reports.WriteReportAsync(token);
            drained = true;
        }
        catch (Exception exception)
        {
            status.Fail("Measurement shutdown did not finish draining: " + exception.Message);
            logger.LogError(exception, "Measurement finalization failed.");
        }
        finally
        {
            var acknowledgment = new
            {
                generated_at = DateTimeOffset.UtcNow,
                drain_completed = drained,
                data_quality = drained && !status.HasFailures ? "complete" : "incomplete",
                collection_health = status.Snapshot(),
                logging_write_failures = eventLogger.InstanceWriteFailureCount
            };
            var path = Path.Combine(Path.GetDirectoryName(requestPath)!, "measurement_shutdown.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(acknowledgment));
            lifetime.StopApplication();
        }
    }
}
