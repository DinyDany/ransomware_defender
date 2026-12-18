using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Logging;
using System.Threading.Channels;

namespace RansomwareDefense.Agent.Monitoring;

public sealed class FileActivityMonitor(
    IOptions<AgentOptions> options,
    SlidingWindowAggregator aggregator,
    JsonEventLogger eventLogger,
    ILogger<FileActivityMonitor> logger,
    MonitoringRuntimeStatus? runtimeStatus = null) : BackgroundService
{
    private readonly AgentOptions _options = options.Value;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Channel<FileActivityEvent> _queue = Channel.CreateBounded<FileActivityEvent>(
        new BoundedChannelOptions(65536) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private int _stopped;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var directory in _options.WatchDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
                logger.LogInformation("Watch directory did not exist and was created: {Directory}", directory);
                await eventLogger.EnqueueAsync(
                    "watch_directory_created",
                    new { directory },
                    stoppingToken);
            }

            var watcher = CreateWatcher(directory);
            if (Volatile.Read(ref _stopped) != 0) { watcher.Dispose(); return; }
            _watchers.Add(watcher);
            watcher.EnableRaisingEvents = true;

            logger.LogInformation("Watching test directory: {Directory}", directory);
            await eventLogger.EnqueueAsync("watch_directory_started", new { directory }, stoppingToken);
        }

        try
        {
            await foreach (var fileEvent in _queue.Reader.ReadAllAsync())
            {
                try
                {
                    aggregator.Record(fileEvent);
                    await eventLogger.EnqueueAsync("file_activity", new
                    {
                        activity = fileEvent.EventType, path = fileEvent.Path,
                        oldPath = fileEvent.OldPath, timestamp = fileEvent.Timestamp
                    });
                }
                catch (Exception exception)
                {
                    runtimeStatus?.Fail("File activity processing failed.");
                    logger.LogError(exception, "Failed to process file activity.");
                }
                finally { runtimeStatus?.Processed("file_activity", fileEvent.Timestamp, Math.Max(5, _options.MonitoringWindowSeconds * 2)); }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        finally
        {
            StopAcquisition();
        }
    }

    private FileSystemWatcher CreateWatcher(string directory)
    {
        var watcher = new FileSystemWatcher(directory)
        {
            InternalBufferSize = 64 * 1024,
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName
                | NotifyFilters.DirectoryName
                | NotifyFilters.LastWrite
                | NotifyFilters.Size
                | NotifyFilters.CreationTime
        };

        watcher.Created += (_, args) => Queue("created", args.FullPath);
        watcher.Changed += (_, args) => Queue("changed", args.FullPath);
        watcher.Deleted += (_, args) => Queue("deleted", args.FullPath);
        watcher.Renamed += (_, args) => Queue("renamed", args.FullPath, args.OldFullPath);
        watcher.Error += (_, args) =>
        {
            if (args.GetException() is InternalBufferOverflowException) runtimeStatus?.Overflow("file_activity");
            else runtimeStatus?.Fail("FileSystemWatcher failed: " + args.GetException().Message);
            logger.LogError(args.GetException(), "FileSystemWatcher error.");
        };

        return watcher;
    }

    private void Queue(string eventKind, string path, string? oldPath = null)
    {
        lock (_watchers)
        {
            if (_stopped != 0) return;
            runtimeStatus?.Received("file_activity");
            if (!_queue.Writer.TryWrite(new FileActivityEvent(DateTimeOffset.UtcNow, eventKind, path, oldPath))) runtimeStatus?.Dropped("file_activity");
        }
    }

    public void StopAcquisition()
    {
        lock (_watchers)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            _queue.Writer.TryComplete();
        }
        foreach (var watcher in _watchers) { watcher.EnableRaisingEvents = false; watcher.Dispose(); }
    }

    public async Task DrainAsync(CancellationToken token)
    {
        StopAcquisition();
        if (ExecuteTask is not null) await ExecuteTask.WaitAsync(token);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        StopAcquisition();
        await base.StopAsync(cancellationToken);
    }
}
