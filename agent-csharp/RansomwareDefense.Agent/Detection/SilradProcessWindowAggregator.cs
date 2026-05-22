using System.Text.Json;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Alerts;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Detection;

public sealed class SilradProcessWindowAggregator(
    IOptions<AgentOptions> options,
    JsonEventLogger eventLogger,
    IAggregateEnforcementDispatcher enforcementDispatcher)
{
    private const string DecisionSource = "SILRAD_PROCESS_WINDOW_AGGREGATION";
    private const string SafetyMarkerFileName = ".ransomware_defense_test_marker";
    private readonly AgentOptions _options = options.Value;
    private readonly object _sync = new();
    private readonly Dictionary<string, WindowState> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _responseCandidateWindowKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? _cachedMeasurementId;
    private DateTimeOffset _measurementIdCheckedAt = DateTimeOffset.MinValue;

    public async Task ObserveAsync(
        SysmonEventRecord record,
        ModelScore score,
        CancellationToken cancellationToken = default)
    {
        var aggregation = _options.SilradModel.Aggregation;
        if (!aggregation.Enabled)
        {
            return;
        }

        var timestamp = record.UtcTime == default ? DateTimeOffset.UtcNow : record.UtcTime;
        var snapshots = new List<WindowSnapshot>(capacity: 2);
        lock (_sync)
        {
            var key = AggregationKey(record);
            if (_windows.TryGetValue(key, out var existing)
                && timestamp > existing.WindowStart.AddSeconds(Math.Max(1, aggregation.WindowSeconds)))
            {
                var closedSnapshot = CreateSnapshot(existing, closed: true, responseCandidate: false);
                if (ShouldCreateResponseCandidate(closedSnapshot))
                {
                    _responseCandidateWindowKeys.Add(ResponseCandidateKey(closedSnapshot));
                    closedSnapshot = closedSnapshot with { EnforcementCandidate = true };
                }

                snapshots.Add(closedSnapshot);
                _windows.Remove(key);
            }

            if (!_windows.TryGetValue(key, out var window))
            {
                window = new WindowState(
                    key,
                    record.ProcessId,
                    record.ProcessGuid,
                    record.Image,
                    ProcessName(record.Image),
                    timestamp,
                    timestamp.AddSeconds(Math.Max(1, aggregation.WindowSeconds)));
                _windows[key] = window;
            }

            window.Observe(record, score, timestamp, _options.TargetDirectory);
            var snapshot = CreateSnapshot(window, closed: false, responseCandidate: false);
            if (ShouldCreateResponseCandidate(snapshot))
            {
                _responseCandidateWindowKeys.Add(ResponseCandidateKey(snapshot));
                snapshot = snapshot with { EnforcementCandidate = true };
            }

            snapshots.Add(snapshot);
        }

        foreach (var snapshot in snapshots)
        {
            if (snapshot.EnforcementCandidate)
            {
                var measurementId = await GetMeasurementIdAsync(cancellationToken);
                await enforcementDispatcher.DispatchAsync(
                    CreateAggregateBlockDecision(snapshot, measurementId),
                    cancellationToken);
            }

            await WriteDecisionAsync(snapshot, cancellationToken);
            if (snapshot.EnforcementCandidate)
            {
                await WriteResponseCandidateAsync(snapshot, cancellationToken);
            }
        }
    }

    public async Task FlushAllWindowsAsync(
        string reason = "measurement_finalization",
        CancellationToken cancellationToken = default)
    {
        var snapshots = new List<WindowSnapshot>();
        lock (_sync)
        {
            foreach (var window in _windows.Values)
            {
                var snapshot = CreateSnapshot(window, closed: true, responseCandidate: false);
                snapshot = snapshot with
                {
                    FlushReason = reason,
                    FinalizationLateBlock = string.Equals(
                        snapshot.AggregateDecision,
                        "block",
                        StringComparison.OrdinalIgnoreCase)
                };

                if (ShouldCreateResponseCandidate(snapshot))
                {
                    _responseCandidateWindowKeys.Add(ResponseCandidateKey(snapshot));
                    snapshot = snapshot with { EnforcementCandidate = true };
                }

                snapshots.Add(snapshot);
            }

            _windows.Clear();
        }

        foreach (var snapshot in snapshots)
        {
            await WriteDecisionAsync(snapshot, cancellationToken);
            if (snapshot.EnforcementCandidate)
            {
                await WriteResponseCandidateAsync(snapshot, cancellationToken);
            }
        }
    }

    private async Task WriteDecisionAsync(WindowSnapshot snapshot, CancellationToken cancellationToken)
    {
        var measurementId = await GetMeasurementIdAsync(cancellationToken);
        await eventLogger.WriteAsync(
            "SILRAD_PROCESS_WINDOW_DECISION",
            new
            {
                measurement_id = measurementId,
                timestamp = snapshot.DecisionCreatedAt,
                process_id = snapshot.ProcessId,
                process_guid = snapshot.ProcessGuid,
                image = snapshot.Image,
                process_name = snapshot.ProcessName,
                window_start = snapshot.WindowStart,
                window_end = snapshot.WindowEnd,
                total_event_count = snapshot.TotalEventCount,
                silrad_event_count = snapshot.SilradEventCount,
                file_create_count = snapshot.FileCreateCount,
                file_delete_count = snapshot.FileDeleteCount,
                file_delete_detected_count = snapshot.FileDeleteDetectedCount,
                registry_event_count = snapshot.RegistryEventCount,
                process_access_count = snapshot.ProcessAccessCount,
                image_load_count = snapshot.ImageLoadCount,
                dns_event_count = snapshot.DnsEventCount,
                unique_target_object_count = snapshot.UniqueTargetObjectCount,
                unique_target_directory_count = snapshot.UniqueTargetDirectoryCount,
                test_directory_event_count = snapshot.TestDirectoryEventCount,
                safe_worker_event_count = snapshot.SafeWorkerEventCount,
                average_silrad_probability = snapshot.AverageSilradProbability,
                max_silrad_probability = snapshot.MaxSilradProbability,
                probability_sum = snapshot.ProbabilitySum,
                event_code_mix_count = snapshot.EventCodeMixCount,
                file_event_ratio = snapshot.FileEventRatio,
                delete_to_create_ratio = snapshot.DeleteToCreateRatio,
                high_volume_file_activity = snapshot.HighVolumeFileActivity,
                rapid_file_mutation = snapshot.RapidFileMutation,
                silrad_aggregate_score = snapshot.SilradAggregateScore,
                aggregate_decision = snapshot.AggregateDecision,
                aggregate_reason = snapshot.AggregateReason,
                early_block_triggered = snapshot.EarlyBlockTriggered,
                finalization_late_block = snapshot.FinalizationLateBlock,
                flush_reason = snapshot.FlushReason,
                decision_source = DecisionSource,
                final_decision_candidate = snapshot.AggregateDecision == "block",
                enforcement_enabled = IsEnforcementEnabled(),
                enforcement_candidate = snapshot.EnforcementCandidate,
                worker_process_id = snapshot.ProcessId,
                worker_process_name = snapshot.ProcessName,
                window_closed = snapshot.Closed
            },
            cancellationToken);
    }

    private async Task WriteResponseCandidateAsync(WindowSnapshot snapshot, CancellationToken cancellationToken)
    {
        var measurementId = await GetMeasurementIdAsync(cancellationToken);
        var safetyMarkerVerified = SafetyMarkerVerified();
        var allowedProcess = IsAllowedAggregateProcess(snapshot.ProcessName);
        await eventLogger.WriteAsync(
            "SILRAD_PROCESS_WINDOW_RESPONSE_CANDIDATE",
            new
            {
                timestamp = snapshot.DecisionCreatedAt,
                measurement_id = measurementId,
                process_id = snapshot.ProcessId,
                process_name = snapshot.ProcessName,
                worker_process_id = snapshot.ProcessId,
                worker_process_name = snapshot.ProcessName,
                image = snapshot.Image,
                aggregate_score = snapshot.SilradAggregateScore,
                aggregate_decision = snapshot.AggregateDecision,
                aggregate_reason = snapshot.AggregateReason,
                total_event_count = snapshot.TotalEventCount,
                file_create_count = snapshot.FileCreateCount,
                file_delete_count = snapshot.FileDeleteCount,
                file_delete_detected_count = snapshot.FileDeleteDetectedCount,
                event_code_mix_count = snapshot.EventCodeMixCount,
                unique_target_object_count = snapshot.UniqueTargetObjectCount,
                early_block_triggered = snapshot.EarlyBlockTriggered,
                finalization_late_block = snapshot.FinalizationLateBlock,
                flush_reason = snapshot.FlushReason,
                decision_source = DecisionSource,
                enforcement_enabled = IsEnforcementEnabled(),
                safety_marker_verified = safetyMarkerVerified,
                target_directory = _options.TargetDirectory,
                allowed_process = allowedProcess,
                action_candidate = "controlled_test_process_termination"
            },
            cancellationToken);
    }

    private AggregateBlockDecision CreateAggregateBlockDecision(WindowSnapshot snapshot, string? measurementId)
    {
        var features = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["window_start"] = snapshot.WindowStart,
            ["window_end"] = snapshot.WindowEnd,
            ["total_event_count"] = snapshot.TotalEventCount,
            ["file_create_count"] = snapshot.FileCreateCount,
            ["file_delete_count"] = snapshot.FileDeleteCount,
            ["file_delete_detected_count"] = snapshot.FileDeleteDetectedCount,
            ["event_code_mix_count"] = snapshot.EventCodeMixCount,
            ["unique_target_object_count"] = snapshot.UniqueTargetObjectCount,
            ["max_silrad_probability"] = snapshot.MaxSilradProbability,
            ["average_silrad_probability"] = snapshot.AverageSilradProbability,
            ["silrad_aggregate_score"] = snapshot.SilradAggregateScore,
            ["aggregate_reason"] = snapshot.AggregateReason,
            ["early_block_triggered"] = snapshot.EarlyBlockTriggered,
            ["finalization_late_block"] = snapshot.FinalizationLateBlock,
            ["flush_reason"] = snapshot.FlushReason,
            ["worker_process_id"] = snapshot.ProcessId,
            ["worker_process_name"] = snapshot.ProcessName,
            ["attribution_source"] = "aggregate_process_id",
            ["target_directory"] = _options.TargetDirectory
        };

        return new AggregateBlockDecision(
            measurementId,
            snapshot.DecisionCreatedAt,
            snapshot.ProcessId,
            snapshot.ProcessName,
            snapshot.Image,
            snapshot.ProcessGuid,
            snapshot.WindowStart,
            snapshot.WindowEnd,
            snapshot.SilradAggregateScore,
            snapshot.MaxSilradProbability,
            snapshot.AggregateReason,
            features,
            "aggregate_process_id",
            DecisionSource);
    }

    private WindowSnapshot CreateSnapshot(WindowState window, bool closed, bool responseCandidate)
    {
        var aggregation = _options.SilradModel.Aggregation;
        var fileEvents = window.FileCreateCount + window.FileDeleteCount + window.FileDeleteDetectedCount;
        var fileEventRatio = window.TotalEventCount > 0
            ? (double)fileEvents / window.TotalEventCount
            : 0;
        var deleteToCreateRatio = window.FileCreateCount > 0
            ? (double)(window.FileDeleteCount + window.FileDeleteDetectedCount) / window.FileCreateCount
            : (double?)null;
        var highVolumeFileActivity = fileEvents >= aggregation.MinEvents || window.FileCreateCount >= 10;
        var rapidFileMutation =
            window.FileCreateCount >= 10
            && (window.FileDeleteCount + window.FileDeleteDetectedCount >= 5 || window.UniqueTargetObjects.Count >= 10);
        var score = window.MaxProbability;
        var earlyBoostTriggered = aggregation.EarlyBlockEnabled
            && fileEvents >= aggregation.MinFileEventsForEarlyBlock
            && window.UniqueTargetObjects.Count >= 8
            && window.EventCodes.Count >= 2
            && window.MaxProbability >= 0.13;

        if (window.FileCreateCount >= 10)
        {
            score += 0.15;
        }

        if (window.FileDeleteCount >= 5 || window.FileDeleteDetectedCount >= 5)
        {
            score += 0.15;
        }

        if (window.UniqueTargetObjects.Count >= 10)
        {
            score += 0.10;
        }

        if (window.EventCodes.Count >= 3)
        {
            score += 0.10;
        }

        if (rapidFileMutation)
        {
            score += 0.10;
        }

        if (earlyBoostTriggered)
        {
            score = Math.Max(score, aggregation.BlockScoreThreshold);
        }

        score = Math.Min(1.0, score);
        var earlyBlockTriggered = aggregation.EarlyBlockEnabled
            && fileEvents >= aggregation.MinFileEventsForEarlyBlock
            && window.UniqueTargetObjects.Count >= 8
            && window.EventCodes.Count >= 2
            && score >= aggregation.BlockScoreThreshold;
        var decision = "allow";
        var reason = $"event_count={window.TotalEventCount}; below min_events={aggregation.MinEvents}";
        if (earlyBlockTriggered)
        {
            decision = "block";
            reason = earlyBoostTriggered
                ? "early process-window aggregate score crossed block threshold with file-activity boost"
                : "early process-window aggregate score crossed block threshold";
        }
        else if (window.TotalEventCount >= aggregation.MinEvents && score >= aggregation.BlockScoreThreshold)
        {
            decision = "block";
            reason = "process-window aggregate score crossed block threshold";
        }
        else if (window.TotalEventCount >= aggregation.MinEvents && score >= aggregation.WarnScoreThreshold)
        {
            decision = "warn";
            reason = "process-window aggregate score crossed warn threshold";
        }

        return new WindowSnapshot(
            window.ProcessId,
            window.ProcessGuid,
            window.Image,
            window.ProcessName,
            window.WindowStart,
            window.WindowEnd,
            window.TotalEventCount,
            window.SilradEventCount,
            window.FileCreateCount,
            window.FileDeleteCount,
            window.FileDeleteDetectedCount,
            window.RegistryEventCount,
            window.ProcessAccessCount,
            window.ImageLoadCount,
            window.DnsEventCount,
            window.UniqueTargetObjects.Count,
            window.UniqueTargetDirectories.Count,
            window.TestDirectoryEventCount,
            window.SafeWorkerEventCount,
            window.SilradEventCount > 0 ? window.ProbabilitySum / window.SilradEventCount : 0,
            window.MaxProbability,
            window.ProbabilitySum,
            window.EventCodes.Count,
            fileEventRatio,
            deleteToCreateRatio,
            highVolumeFileActivity,
            rapidFileMutation,
            score,
            decision,
            reason,
            earlyBlockTriggered,
            responseCandidate,
            closed,
            DateTimeOffset.UtcNow,
            false,
            null);
    }

    private bool ShouldCreateResponseCandidate(WindowSnapshot snapshot)
    {
        return string.Equals(snapshot.AggregateDecision, "block", StringComparison.OrdinalIgnoreCase)
            && IsEnforcementEnabled()
            && !_responseCandidateWindowKeys.Contains(ResponseCandidateKey(snapshot));
    }

    private bool IsEnforcementEnabled()
    {
        var aggregation = _options.SilradModel.Aggregation;
        return aggregation.Enabled
            && aggregation.EnforcementEnabled
            && string.Equals(aggregation.BlockAction, "ControlledTestProcessTermination", StringComparison.OrdinalIgnoreCase)
            && aggregation.EnforcementProfiles.Any(profile =>
                string.Equals(profile, _options.Profile, StringComparison.OrdinalIgnoreCase));
    }

    private bool SafetyMarkerVerified()
    {
        if (!_options.SilradModel.Aggregation.RequireSafetyMarker)
        {
            return true;
        }

        var markerPath = Path.Combine(_options.TargetDirectory, SafetyMarkerFileName);
        return File.Exists(markerPath);
    }

    private bool IsAllowedAggregateProcess(string? processName)
    {
        return !string.IsNullOrWhiteSpace(processName)
            && _options.SilradModel.Aggregation.AllowedProcessNames.Any(allowed =>
                string.Equals(allowed, processName, StringComparison.OrdinalIgnoreCase));
    }

    private static string ResponseCandidateKey(WindowSnapshot snapshot)
    {
        return $"{snapshot.ProcessId}|{snapshot.ProcessGuid}|{snapshot.Image}|{snapshot.WindowStart:O}";
    }

    private async Task<string?> GetMeasurementIdAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _measurementIdCheckedAt < TimeSpan.FromSeconds(2))
        {
            return _cachedMeasurementId;
        }

        _measurementIdCheckedAt = now;
        var logDirectory = Path.GetDirectoryName(Path.GetFullPath(_options.JsonLogPath)) ?? "logs";
        foreach (var candidate in new[]
                 {
                     Path.Combine(logDirectory, "current_measurement_context.json"),
                     Path.Combine(logDirectory, "run_metadata.json")
                 })
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(candidate, cancellationToken));
                if (document.RootElement.TryGetProperty("measurement_id", out var idElement))
                {
                    _cachedMeasurementId = idElement.GetString();
                    return _cachedMeasurementId;
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
            {
            }
        }

        _cachedMeasurementId = null;
        return null;
    }

    private static string AggregationKey(SysmonEventRecord record)
    {
        if (record.ProcessId > 0)
        {
            return $"pid:{record.ProcessId}";
        }

        if (!string.IsNullOrWhiteSpace(record.ProcessGuid))
        {
            return $"guid:{record.ProcessGuid}";
        }

        if (!string.IsNullOrWhiteSpace(record.Image))
        {
            return $"image:{record.Image}";
        }

        return $"process:{ProcessName(record.Image)}";
    }

    private static string ProcessName(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return "unknown";
        }

        try
        {
            return Path.GetFileNameWithoutExtension(image);
        }
        catch (ArgumentException)
        {
            return image;
        }
    }

    private static bool IsUnderTestDirectory(string? value, string targetDirectory)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains(targetDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsSafeWorker(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains("RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase);
    }

    private static string? DirectoryNameOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetDirectoryName(path);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private sealed class WindowState(
        string key,
        int processId,
        string processGuid,
        string image,
        string processName,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd)
    {
        public string Key { get; } = key;

        public int ProcessId { get; } = processId;

        public string ProcessGuid { get; } = processGuid;

        public string Image { get; } = image;

        public string ProcessName { get; } = processName;

        public DateTimeOffset WindowStart { get; } = windowStart;

        public DateTimeOffset WindowEnd { get; } = windowEnd;

        public int TotalEventCount { get; private set; }

        public int SilradEventCount { get; private set; }

        public int FileCreateCount { get; private set; }

        public int FileDeleteCount { get; private set; }

        public int FileDeleteDetectedCount { get; private set; }

        public int RegistryEventCount { get; private set; }

        public int ProcessAccessCount { get; private set; }

        public int ImageLoadCount { get; private set; }

        public int DnsEventCount { get; private set; }

        public int TestDirectoryEventCount { get; private set; }

        public int SafeWorkerEventCount { get; private set; }

        public double ProbabilitySum { get; private set; }

        public double MaxProbability { get; private set; }

        public HashSet<string> UniqueTargetObjects { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> UniqueTargetDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<int> EventCodes { get; } = [];

        public void Observe(
            SysmonEventRecord record,
            ModelScore score,
            DateTimeOffset timestamp,
            string targetDirectory)
        {
            TotalEventCount++;
            SilradEventCount++;
            EventCodes.Add(record.EventCode);
            var probability = score.RansomwareProbability ?? 0;
            ProbabilitySum += probability;
            MaxProbability = Math.Max(MaxProbability, probability);

            switch (record.EventCode)
            {
                case 7:
                    ImageLoadCount++;
                    break;
                case 10:
                    ProcessAccessCount++;
                    break;
                case 11:
                    FileCreateCount++;
                    break;
                case 12:
                case 13:
                case 14:
                    RegistryEventCount++;
                    break;
                case 22:
                    DnsEventCount++;
                    break;
                case 23:
                    FileDeleteCount++;
                    break;
                case 26:
                    FileDeleteDetectedCount++;
                    break;
            }

            if (!string.IsNullOrWhiteSpace(record.TargetObject))
            {
                UniqueTargetObjects.Add(record.TargetObject);
                var directory = DirectoryNameOrNull(record.TargetObject);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    UniqueTargetDirectories.Add(directory);
                }
            }

            if (IsUnderTestDirectory(record.TargetObject, targetDirectory)
                || IsUnderTestDirectory(record.Image, targetDirectory)
                || IsUnderTestDirectory(record.CommandLine, targetDirectory))
            {
                TestDirectoryEventCount++;
            }

            if (ContainsSafeWorker(record.Image)
                || ContainsSafeWorker(record.CommandLine)
                || ContainsSafeWorker(record.ParentImage)
                || ContainsSafeWorker(record.ParentCommandLine))
            {
                SafeWorkerEventCount++;
            }
        }
    }

    private sealed record WindowSnapshot(
        int ProcessId,
        string ProcessGuid,
        string Image,
        string ProcessName,
        DateTimeOffset WindowStart,
        DateTimeOffset WindowEnd,
        int TotalEventCount,
        int SilradEventCount,
        int FileCreateCount,
        int FileDeleteCount,
        int FileDeleteDetectedCount,
        int RegistryEventCount,
        int ProcessAccessCount,
        int ImageLoadCount,
        int DnsEventCount,
        int UniqueTargetObjectCount,
        int UniqueTargetDirectoryCount,
        int TestDirectoryEventCount,
        int SafeWorkerEventCount,
        double AverageSilradProbability,
        double MaxSilradProbability,
        double ProbabilitySum,
        int EventCodeMixCount,
        double FileEventRatio,
        double? DeleteToCreateRatio,
        bool HighVolumeFileActivity,
        bool RapidFileMutation,
        double SilradAggregateScore,
        string AggregateDecision,
        string AggregateReason,
        bool EarlyBlockTriggered,
        bool EnforcementCandidate,
        bool Closed,
        DateTimeOffset DecisionCreatedAt,
        bool FinalizationLateBlock,
        string? FlushReason);
}
