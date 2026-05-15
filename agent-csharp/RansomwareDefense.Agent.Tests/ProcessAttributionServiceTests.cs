using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Features;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ProcessAttributionServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-attribution-{Guid.NewGuid():N}");

    [Fact]
    public async Task AttributeFileActivity_ReturnsSafeWorkerHighConfidence_FromControlledWorkerState()
    {
        Directory.CreateDirectory(_tempDirectory);
        var statePath = Path.Combine(_tempDirectory, "controlled_worker_state.json");
        await File.WriteAllTextAsync(
            statePath,
            """
            {
              "scenario": "controlled-termination-demo",
              "worker_process_id": 1234,
              "worker_process_name": "RansomwareDefense.SafeWorker",
              "worker_executable_path": "C:\\repo\\simulator\\RansomwareDefense.SafeWorker\\bin\\Debug\\net8.0\\RansomwareDefense.SafeWorker.exe",
              "started_at": "2026-05-08T00:00:00Z",
              "allowed_for_controlled_termination": true
            }
            """);
        var service = CreateService(new AgentOptions
        {
            Profile = "ControlledTerminationDemo",
            ControlledWorkerStatePath = statePath
        });

        var result = service.AttributeFileActivity(CreateWindow());

        Assert.True(result.HasCandidate);
        Assert.Equal("RansomwareDefense.SafeWorker", result.BestCandidate?.ProcessName);
        Assert.Equal(1.0, result.AttributionConfidence);
    }

    [Fact]
    public void AttributeFileActivity_ReturnsNoCandidate_WhenCacheIsEmpty()
    {
        var service = CreateService(new AgentOptions());

        var result = service.AttributeFileActivity(CreateWindow());

        Assert.False(result.HasCandidate);
    }

    [Fact]
    public void AttributeFileActivity_DoesNotGiveSystemProcessHighConfidence()
    {
        var service = CreateService(new AgentOptions());
        service.ObserveProcess(
            4,
            "System",
            @"C:\Windows\System32\System",
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            "test");

        var result = service.AttributeFileActivity(CreateWindow());

        Assert.False(result.HasCandidate);
    }

    [Fact]
    public void AttributeFileActivity_ScoresSafeSimulatorProcessAboveThreshold()
    {
        var window = CreateWindow();
        var service = CreateService(new AgentOptions());
        service.ObserveProcess(
            2222,
            "RansomwareDefense.SafeSimulator",
            @"C:\repo\ransomware_defender\simulator\RansomwareDefense.SafeSimulator\bin\Debug\net8.0\RansomwareDefense.SafeSimulator.exe",
            null,
            null,
            null,
            window.window_start.AddSeconds(-5),
            "test");

        var result = service.AttributeFileActivity(window);

        Assert.True(result.HasCandidate);
        Assert.Equal(2222, result.BestCandidate?.ProcessId);
        Assert.True(result.AttributionConfidence >= 0.7);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static ProcessAttributionService CreateService(AgentOptions options)
    {
        return new ProcessAttributionService(Options.Create(options));
    }

    private static FeatureVector CreateWindow()
    {
        var end = DateTimeOffset.UtcNow;
        return new FeatureVector
        {
            window_start = end.AddSeconds(-5),
            window_end = end,
            total_events = 100,
            changed_count = 80
        };
    }
}
