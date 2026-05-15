using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Logging;

namespace RansomwareDefense.Agent.Monitoring;

public sealed class ProcessMonitor(
    JsonEventLogger eventLogger,
    ProcessAttributionService attributionService,
    ILogger<ProcessMonitor> logger) : BackgroundService
{
    private readonly HashSet<int> _seenProcessIds = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var process in Process.GetProcesses())
        {
            _seenProcessIds.Add(process.Id);
            process.Dispose();
        }

        logger.LogInformation("Process monitor started in logging-only mode.");

        while (!stoppingToken.IsCancellationRequested)
        {
            await LogNewProcessesAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    private async Task LogNewProcessesAsync(CancellationToken cancellationToken)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (!_seenProcessIds.Add(process.Id))
                {
                    continue;
                }

                var startTime = TryReadStartTime(process);
                var processName = TryReadProcessName(process);
                var imagePath = TryReadImagePath(process);
                attributionService.ObserveProcess(
                    process.Id,
                    processName,
                    imagePath,
                    commandLine: null,
                    parentProcessId: null,
                    parentImagePath: null,
                    startTime,
                    "ProcessMonitor");

                await eventLogger.WriteAsync(
                    "process_started",
                    new
                    {
                        processId = process.Id,
                        processName,
                        imagePath,
                        startTime
                    },
                    cancellationToken);

                logger.LogInformation(
                    "New process detected: {ProcessId} {ProcessName} {StartTime}",
                    process.Id,
                    processName,
                    startTime?.ToString("O") ?? "unavailable");
            }
        }
    }

    private static DateTimeOffset? TryReadStartTime(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static string TryReadProcessName(Process process)
    {
        try
        {
            return process.ProcessName;
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private static string? TryReadImagePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
