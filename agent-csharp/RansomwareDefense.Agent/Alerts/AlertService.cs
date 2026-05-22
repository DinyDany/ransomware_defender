using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Alerts;

public sealed class AlertService(
    IOptions<AgentOptions> options,
    IEnumerable<IUserNotifier> notifiers,
    IResponseEngine responseEngine,
    ILogger<AlertService> logger)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly AgentOptions _options = options.Value;
    private readonly IReadOnlyList<IUserNotifier> _notifiers = notifiers.ToList();
    private readonly Dictionary<string, DateTimeOffset> _lastNotificationByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _cooldownLock = new();

    public Task<AlertRecord?> PublishFileActivityAsync(
        FeatureVector features,
        ModelScore score,
        ResponsePolicyResult policyResult,
        ProcessAttributionResult? attribution = null,
        FileActivityModelPrediction? fileActivityModelPrediction = null,
        FileActivityDecisionComparison? comparison = null,
        CancellationToken cancellationToken = default)
    {
        var featureDictionary = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["created_count"] = features.created_count,
            ["changed_count"] = features.changed_count,
            ["deleted_count"] = features.deleted_count,
            ["renamed_count"] = features.renamed_count,
            ["total_events"] = features.total_events,
            ["unique_extension_count"] = features.unique_extension_count,
            ["unique_directory_count"] = features.unique_directory_count,
            ["estimated_write_intensity"] = features.estimated_write_intensity,
            ["process_count_started"] = features.process_count_started,
            ["build_like_path_count"] = features.ContextAnalysis.BuildLikePathCount,
            ["temp_like_path_count"] = features.ContextAnalysis.TempLikePathCount,
            ["executable_output_count"] = features.ContextAnalysis.ExecutableOutputCount,
            ["suspicious_extension_change_count"] = features.ContextAnalysis.SuspiciousExtensionChangeCount,
            ["encrypted_extension_count"] = features.ContextAnalysis.EncryptedExtensionCount,
            ["encrypted_extension_ratio"] = features.ContextAnalysis.EncryptedExtensionRatio,
            ["high_entropy_write_indicator"] = features.ContextAnalysis.HighEntropyWriteIndicator,
            ["extension_change_count"] = features.ContextAnalysis.ExtensionChangeCount,
            ["extension_change_ratio"] = features.ContextAnalysis.ExtensionChangeRatio,
            ["rapid_content_rewrite_count"] = features.ContextAnalysis.RapidContentRewriteCount,
            ["created_encrypted_file_count"] = features.ContextAnalysis.CreatedEncryptedFileCount,
            ["original_to_encrypted_rename_count"] = features.ContextAnalysis.OriginalToEncryptedRenameCount,
            ["rename_ratio"] = features.ContextAnalysis.RenameRatio,
            ["delete_ratio"] = features.ContextAnalysis.DeleteRatio,
            ["change_ratio"] = features.ContextAnalysis.ChangeRatio
        };

        return PublishAsync(
            score,
            policyResult,
            image: "file_activity_window",
            processId: null,
            eventCode: null,
            eventType: null,
            features: featureDictionary,
            attribution: attribution,
            fileActivityModelPrediction: fileActivityModelPrediction,
            comparison: comparison,
            cancellationToken: cancellationToken);
    }

    public Task<AlertRecord?> PublishSysmonAsync(
        SysmonEventRecord record,
        IReadOnlyDictionary<string, double> features,
        ModelScore score,
        ResponsePolicyResult policyResult,
        CancellationToken cancellationToken = default)
    {
        var featureDictionary = features.ToDictionary(
            pair => pair.Key,
            pair => (object?)pair.Value,
            StringComparer.Ordinal);

        return PublishAsync(
            score,
            policyResult,
            record.Image,
            record.ProcessId,
            record.EventCode,
            record.EventType,
            featureDictionary,
            attribution: null,
            cancellationToken: cancellationToken);
    }

    public async Task<AlertRecord?> PublishAsync(
        ModelScore score,
        ResponsePolicyResult policyResult,
        string? image,
        int? processId,
        int? eventCode,
        string? eventType,
        IReadOnlyDictionary<string, object?>? features,
        ProcessAttributionResult? attribution = null,
        FileActivityModelPrediction? fileActivityModelPrediction = null,
        FileActivityDecisionComparison? comparison = null,
        CancellationToken cancellationToken = default)
    {
        var decision = policyResult.Decision.ToString().ToLowerInvariant();
        var severity = SeverityFor(policyResult.Decision);
        if (severity is null)
        {
            return null;
        }

        var notificationShown = ShouldNotify(severity, score.Source, DateTimeOffset.UtcNow);
        var record = new AlertRecord(
            DateTimeOffset.UtcNow,
            severity,
            score.Source,
            decision,
            score.RiskScore,
            score.RansomwareProbability,
            score.Reason,
            policyResult.Action,
            image,
            processId,
            eventCode,
            eventType,
            features,
            attribution,
            attribution?.BestCandidate?.ProcessName,
            attribution?.BestCandidate?.ProcessId,
            attribution?.AttributionConfidence,
            fileActivityModelPrediction?.ModelAvailable,
            fileActivityModelPrediction?.SuspiciousProbability,
            fileActivityModelPrediction?.Decision,
            fileActivityModelPrediction?.Threshold,
            fileActivityModelPrediction?.ReportingOnly,
            fileActivityModelPrediction?.Endpoint,
            fileActivityModelPrediction?.Error,
            comparison?.HeuristicDecision,
            comparison?.MlDecision,
            comparison?.DecisionAgreement,
            comparison?.DecisionDisagreementType,
            score.DecisionSource ?? score.Source,
            NotificationShown: notificationShown,
            NotificationSuppressed: !notificationShown);

        await WriteAlertAsync(record, cancellationToken);
        if (notificationShown)
        {
            await NotifyAsync(record, cancellationToken);
        }

        await responseEngine.HandleAsync(record, cancellationToken);
        return record;
    }

    private async Task WriteAlertAsync(AlertRecord record, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(_options.AlertsLogPath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var line = JsonSerializer.Serialize(record, SerializerOptions) + Environment.NewLine;
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await File.AppendAllTextAsync(path, line, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task NotifyAsync(AlertRecord record, CancellationToken cancellationToken)
    {
        foreach (var notifier in _notifiers)
        {
            try
            {
                await notifier.NotifyAsync(record, cancellationToken);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "User notifier failed for {Severity} alert from {Source}.", record.Severity, record.Source);
            }
        }
    }

    private bool ShouldNotify(string severity, string source, DateTimeOffset now)
    {
        if (_notifiers.Count == 0 || !PassesMinSeverity(severity))
        {
            return false;
        }

        var cooldown = TimeSpan.FromSeconds(Math.Max(0, _options.Notifications.CooldownSeconds));
        var key = $"{source}:{severity}";
        lock (_cooldownLock)
        {
            if (cooldown > TimeSpan.Zero
                && _lastNotificationByKey.TryGetValue(key, out var lastNotification)
                && now - lastNotification < cooldown)
            {
                return false;
            }

            _lastNotificationByKey[key] = now;
            return true;
        }
    }

    private bool PassesMinSeverity(string severity)
    {
        return _options.Notifications.MinSeverity.Trim().ToLowerInvariant() switch
        {
            "none" => false,
            "high" => string.Equals(severity, "high", StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(severity, "medium", StringComparison.OrdinalIgnoreCase)
                || string.Equals(severity, "high", StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string? SeverityFor(ResponseDecision decision)
    {
        return decision switch
        {
            ResponseDecision.Warn => "medium",
            ResponseDecision.Block => "high",
            _ => null
        };
    }
}
