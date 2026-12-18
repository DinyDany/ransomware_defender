using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class UserAlertServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-user-alert-{Guid.NewGuid():N}");

    [Fact]
    public async Task PublishFileActivityAsync_DoesNotCreateAlert_ForAllowDecision()
    {
        var notifier = new RecordingNotifier();
        var alertService = CreateAlertService(out var alertsPath, notifier);

        var alert = await alertService.PublishFileActivityAsync(
            new FeatureVector { total_events = 10 },
            new ModelScore(0.1, "benign", "allow", Source: "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Allow, true, "Allow"));

        Assert.Null(alert);
        Assert.False(File.Exists(alertsPath));
        Assert.Empty(notifier.Alerts);
    }

    [Fact]
    public async Task PublishFileActivityAsync_CreatesMediumAlertAndNotification_ForWarnDecision()
    {
        var notifier = new RecordingNotifier();
        var alertService = CreateAlertService(out var alertsPath, notifier);

        var alert = await alertService.PublishFileActivityAsync(
            new FeatureVector { total_events = 100, estimated_write_intensity = 20 },
            new ModelScore(0.65, "review", "warn", Source: "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Warn, true, "Warn"));

        Assert.NotNull(alert);
        Assert.Equal("medium", alert.Severity);
        Assert.True(alert.NotificationShown);
        Assert.True(File.Exists(alertsPath));
        Assert.Contains("\"severity\":\"medium\"", await File.ReadAllTextAsync(alertsPath));
        Assert.Single(notifier.Alerts);
    }

    [Fact]
    public async Task PublishFileActivityAsync_DoesNotNotifyMediumAlert_WhenMinSeverityIsHigh()
    {
        var notifier = new RecordingNotifier();
        var alertService = CreateAlertService(
            out var alertsPath,
            notifier,
            new NotificationOptions { MinSeverity = "high", CooldownSeconds = 10 });

        var alert = await alertService.PublishFileActivityAsync(
            new FeatureVector { total_events = 100, estimated_write_intensity = 20 },
            new ModelScore(0.65, "review", "warn", Source: "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Warn, true, "Warn"));

        Assert.NotNull(alert);
        Assert.Equal("medium", alert.Severity);
        Assert.False(alert.NotificationShown);
        Assert.True(alert.NotificationSuppressed);
        Assert.Empty(notifier.Alerts);
        Assert.True(File.Exists(alertsPath));
    }

    [Fact]
    public async Task PublishFileActivityAsync_CreatesHighAlertAndNotification_WhenMinSeverityIsHigh()
    {
        var notifier = new RecordingNotifier();
        var alertService = CreateAlertService(
            out var alertsPath,
            notifier,
            new NotificationOptions { MinSeverity = "high", CooldownSeconds = 10 });

        var alert = await alertService.PublishFileActivityAsync(
            new FeatureVector { renamed_count = 80, total_events = 160 },
            new ModelScore(0.95, "mass rename", "block", Source: "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Block, true, "DryRun block"));

        Assert.NotNull(alert);
        Assert.Equal("high", alert.Severity);
        Assert.True(alert.NotificationShown);
        Assert.True(File.Exists(alertsPath));
        Assert.Contains("\"severity\":\"high\"", await File.ReadAllTextAsync(alertsPath));
        Assert.Single(notifier.Alerts);
    }

    [Fact]
    public async Task PublishFileActivityAsync_CooldownSuppressesRepeatedNotificationsButLogsEveryAlert()
    {
        var notifier = new RecordingNotifier();
        var alertService = CreateAlertService(
            out var alertsPath,
            notifier,
            new NotificationOptions { MinSeverity = "medium", CooldownSeconds = 10 });

        var first = await alertService.PublishFileActivityAsync(
            new FeatureVector { total_events = 100 },
            new ModelScore(0.65, "first", "warn", Source: "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Warn, true, "Warn"));
        var second = await alertService.PublishFileActivityAsync(
            new FeatureVector { total_events = 120 },
            new ModelScore(0.65, "second", "warn", Source: "FILE_ACTIVITY_HEURISTIC"),
            new ResponsePolicyResult(ResponseDecision.Warn, true, "Warn"));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.True(first.NotificationShown);
        Assert.False(second.NotificationShown);
        Assert.True(second.NotificationSuppressed);
        Assert.Single(notifier.Alerts);

        var lines = await File.ReadAllLinesAsync(alertsPath);
        Assert.Equal(2, lines.Length);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private RansomwareDefense.Agent.Alerts.AlertService CreateAlertService(
        out string alertsPath,
        RecordingNotifier notifier,
        NotificationOptions? notifications = null)
    {
        alertsPath = Path.Combine(_tempDirectory, "logs", "alerts.jsonl");
        return new RansomwareDefense.Agent.Alerts.AlertService(
            Options.Create(new AgentOptions
            {
                AlertsLogPath = alertsPath,
                Notifications = notifications ?? new NotificationOptions
                {
                    MinSeverity = "medium",
                    CooldownSeconds = 10
                }
            }),
            [notifier],
            new RecordingResponseEngine(),
            NullLogger<RansomwareDefense.Agent.Alerts.AlertService>.Instance);
    }

    private sealed class RecordingNotifier : RansomwareDefense.Agent.Alerts.IUserNotifier
    {
        public List<RansomwareDefense.Agent.Alerts.AlertRecord> Alerts { get; } = [];

        public Task NotifyAsync(
            RansomwareDefense.Agent.Alerts.AlertRecord alert,
            CancellationToken cancellationToken)
        {
            Alerts.Add(alert);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingResponseEngine : IResponseEngine
    {
        public List<RansomwareDefense.Agent.Alerts.AlertRecord> Alerts { get; } = [];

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
            Alerts.Add(alert);
            return Task.CompletedTask;
        }
    }
}
