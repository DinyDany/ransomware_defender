using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class AlertServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-alert-{Guid.NewGuid():N}");

    [Fact]
    public async Task PublishDecisionAsync_WritesExpectedResponseDecisionPayload()
    {
        var logPath = Path.Combine(_tempDirectory, "logs", "events.jsonl");
        var alertsLogPath = Path.Combine(_tempDirectory, "logs", "alerts.jsonl");
        var options = Options.Create(new AgentOptions
        {
            JsonLogPath = logPath,
            AlertsLogPath = alertsLogPath
        });
        var logger = new JsonEventLogger(Options.Create(new AgentOptions
        {
            JsonLogPath = logPath
        }));
        var alertService = new RansomwareDefense.Agent.Alerts.AlertService(
            options,
            [],
            new NullResponseEngine(),
            NullLogger<RansomwareDefense.Agent.Alerts.AlertService>.Instance);
        var service = new AlertService(
            logger,
            alertService,
            new ProcessAttributionService(options),
            NullLogger<AlertService>.Instance);

        await service.PublishDecisionAsync(
            new FeatureVector { total_events = 12, estimated_write_intensity = 2.4 },
            new ModelScore(
                0.65,
                "Elevated file activity volume or write intensity; review recommended.",
                "allow",
                "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Allow, true, "Allow: activity remains below configured thresholds."));

        var json = await File.ReadAllTextAsync(logPath);

        Assert.Contains("\"eventType\":\"response_decision\"", json);
        Assert.Contains("\"risk_score\":0.65", json);
        Assert.Contains("\"source\":\"FILE_ACTIVITY_HEURISTIC\"", json);
        Assert.Contains("\"decision\":\"allow\"", json);
        Assert.Contains("\"dryRun\":true", json);
        Assert.Contains("\"reason\":\"Elevated file activity volume or write intensity; review recommended.\"", json);
        Assert.Contains("\"created_count\":0", json);
        Assert.Contains("\"changed_count\":0", json);
        Assert.Contains("\"deleted_count\":0", json);
        Assert.Contains("\"renamed_count\":0", json);
        Assert.Contains("\"total_events\":12", json);
        Assert.Contains("\"unique_extension_count\":0", json);
        Assert.Contains("\"unique_directory_count\":0", json);
        Assert.Contains("\"estimated_write_intensity\":2.4", json);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private sealed class NullResponseEngine : IResponseEngine
    {
        public Task<ResponseActionRecord?> HandleAggregateBlockAsync(
            AggregateBlockDecision decision,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<ResponseActionRecord?>(null);
        }

        public Task HandleAsync(
            RansomwareDefense.Agent.Alerts.AlertRecord alert,
            CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
