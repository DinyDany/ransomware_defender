using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Logging;

namespace RansomwareDefense.Agent.Monitoring;

public sealed class FileActivityMonitor(
    IOptions<AgentOptions> options,
    SlidingWindowAggregator aggregator,
    JsonEventLogger eventLogger,
    ILogger<FileActivityMonitor> logger) : BackgroundService
{
    private readonly AgentOptions _options = options.Value;
    private readonly List<FileSystemWatcher> _watchers = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var directory in _options.WatchDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
                logger.LogInformation("Watch directory did not exist and was created: {Directory}", directory);
                await eventLogger.WriteAsync(
                    "watch_directory_created",
                    new { directory },
                    stoppingToken);
            }

            var watcher = CreateWatcher(directory);
            _watchers.Add(watcher);
            watcher.EnableRaisingEvents = true;

            logger.LogInformation("Watching test directory: {Directory}", directory);
            await eventLogger.WriteAsync("watch_directory_started", new { directory }, stoppingToken);
        }

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        finally
        {
            foreach (var watcher in _watchers)
            {
                watcher.Dispose();
            }
        }
    }

    private FileSystemWatcher CreateWatcher(string directory)
    {
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName
                | NotifyFilters.DirectoryName
                | NotifyFilters.LastWrite
                | NotifyFilters.Size
                | NotifyFilters.CreationTime
        };

        watcher.Created += (_, args) => _ = RecordAsync("created", args.FullPath);
        watcher.Changed += (_, args) => _ = RecordAsync("changed", args.FullPath);
        watcher.Deleted += (_, args) => _ = RecordAsync("deleted", args.FullPath);
        watcher.Renamed += (_, args) => _ = RecordAsync("renamed", args.FullPath, args.OldFullPath);
        watcher.Error += (_, args) => logger.LogError(args.GetException(), "FileSystemWatcher error.");

        return watcher;
    }

    private async Task RecordAsync(string eventKind, string path, string? oldPath = null)
    {
        try
        {
            var fileEvent = new FileActivityEvent(DateTimeOffset.UtcNow, eventKind, path, oldPath);
            aggregator.Record(fileEvent);

            await eventLogger.WriteAsync(
                "file_activity",
                new
                {
                    activity = eventKind,
                    path,
                    oldPath,
                    timestamp = fileEvent.Timestamp
                });

            logger.LogInformation("File {Activity}: {Path}", eventKind, path);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to record file activity event for {Path}", path);
        }
    }
}
