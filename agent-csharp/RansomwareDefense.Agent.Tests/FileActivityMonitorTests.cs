using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FileActivityMonitorTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-watch-{Guid.NewGuid():N}");

    [Fact]
    public async Task StartAsync_CreatesMissingWatchDirectory()
    {
        var watchDirectory = Path.Combine(_tempDirectory, "watch");
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var options = Options.Create(new AgentOptions
        {
            WatchDirectories = [watchDirectory],
            JsonLogPath = logPath
        });

        var monitor = new FileActivityMonitor(
            options,
            new SlidingWindowAggregator(TimeSpan.FromSeconds(5)),
            new JsonEventLogger(options),
            NullLogger<FileActivityMonitor>.Instance);

        await monitor.StartAsync(CancellationToken.None);

        try
        {
            Assert.True(Directory.Exists(watchDirectory));
        }
        finally
        {
            await monitor.StopAsync(CancellationToken.None);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
