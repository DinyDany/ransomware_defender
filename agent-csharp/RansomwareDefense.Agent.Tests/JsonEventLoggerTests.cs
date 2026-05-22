using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Logging;
using System.Text.Json;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class JsonEventLoggerTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task WriteAsync_CreatesLogsDirectoryAndJsonlFile()
    {
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var logger = new JsonEventLogger(Options.Create(new AgentOptions
        {
            JsonLogPath = logPath
        }));

        await logger.WriteAsync("test_event", new { value = 42 });

        Assert.True(Directory.Exists(Path.GetDirectoryName(logPath)));
        Assert.True(File.Exists(logPath));
        Assert.Contains("test_event", await File.ReadAllTextAsync(logPath));
    }

    [Fact]
    public async Task ConcurrentWrites_DoNotThrow_AndWriteAllLines()
    {
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var logger = new JsonEventLogger(Options.Create(new AgentOptions
        {
            JsonLogPath = logPath
        }));
        const int eventCount = 200;

        var tasks = Enumerable.Range(0, eventCount)
            .Select(index => logger.WriteAsync($"concurrent_json_event_{index}", new { index }))
            .ToArray();

        var exception = await Record.ExceptionAsync(() => Task.WhenAll(tasks));

        Assert.Null(exception);
        Assert.True(File.Exists(logPath));
        var lines = await File.ReadAllLinesAsync(logPath);
        Assert.Equal(eventCount, lines.Length);
        foreach (var line in lines)
        {
            using var _ = JsonDocument.Parse(line);
        }
    }

    [Fact]
    public async Task WriteAsync_ConcurrentWritesWithoutFileShareErrors()
    {
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var logger = new JsonEventLogger(Options.Create(new AgentOptions
        {
            JsonLogPath = logPath
        }));

        var tasks = new List<Task>();
        for (int i = 0; i < 100; i++)
        {
            int index = i;
            tasks.Add(logger.WriteAsync($"concurrent_event_{index}", new { index }));
        }

        await Task.WhenAll(tasks);

        Assert.True(File.Exists(logPath));
        var lines = (await File.ReadAllLinesAsync(logPath)).Length;
        Assert.Equal(100, lines);
    }

    [Fact]
    public async Task WriteAsync_AllRowsAreValidJson()
    {
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var logger = new JsonEventLogger(Options.Create(new AgentOptions
        {
            JsonLogPath = logPath
        }));

        for (int i = 0; i < 10; i++)
        {
            await logger.WriteAsync($"json_test_{i}", new { value = i, nested = new { test = true } });
        }

        var lines = await File.ReadAllLinesAsync(logPath);
        Assert.Equal(10, lines.Length);

        foreach (var line in lines)
        {
            var ex = Record.Exception(() => JsonDocument.Parse(line));
            Assert.Null(ex);
        }
    }

    [Fact]
    public async Task WriteAsync_NoLinesAreLost()
    {
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var logger = new JsonEventLogger(Options.Create(new AgentOptions
        {
            JsonLogPath = logPath
        }));

        var tasks = new List<Task>();
        var eventCount = 50;
        for (int i = 0; i < eventCount; i++)
        {
            int index = i;
            tasks.Add(logger.WriteAsync($"event_{index:D3}", new { value = index }));
        }

        await Task.WhenAll(tasks);

        var lines = await File.ReadAllLinesAsync(logPath);
        Assert.Equal(eventCount, lines.Length);

        var writtenEventIds = new HashSet<int>();
        foreach (var line in lines)
        {
            var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("payload", out var payload))
            {
                if (payload.TryGetProperty("value", out var valueElem))
                {
                    writtenEventIds.Add(valueElem.GetInt32());
                }
            }
        }

        Assert.Equal(eventCount, writtenEventIds.Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
