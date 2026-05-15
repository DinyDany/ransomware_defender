using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Attribution;

public sealed class ProcessAttributionService(IOptions<AgentOptions> options)
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly AgentOptions _options = options.Value;
    private readonly object _lock = new();
    private readonly Dictionary<int, ProcessObservation> _processCache = new();

    public int ProcessCacheSize
    {
        get
        {
            lock (_lock)
            {
                PruneExpired(DateTimeOffset.UtcNow);
                return _processCache.Count;
            }
        }
    }

    public void ObserveProcess(
        int? processId,
        string? processName,
        string? imagePath,
        string? commandLine,
        int? parentProcessId,
        string? parentImagePath,
        DateTimeOffset? startTime,
        string source)
    {
        if (!_options.Attribution.EnableProcessAttribution || processId is null or <= 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var seen = startTime ?? now;
        lock (_lock)
        {
            PruneExpired(now);
            if (_processCache.TryGetValue(processId.Value, out var existing))
            {
                _processCache[processId.Value] = existing with
                {
                    ProcessName = FirstNonEmpty(processName, existing.ProcessName),
                    ImagePath = FirstNonEmpty(imagePath, existing.ImagePath),
                    CommandLine = FirstNonEmpty(commandLine, existing.CommandLine),
                    ParentProcessId = parentProcessId > 0 ? parentProcessId : existing.ParentProcessId,
                    ParentImagePath = FirstNonEmpty(parentImagePath, existing.ParentImagePath),
                    FirstSeenUtc = existing.FirstSeenUtc < seen ? existing.FirstSeenUtc : seen,
                    LastSeenUtc = now,
                    Source = source
                };
                return;
            }

            _processCache[processId.Value] = new ProcessObservation(
                processId.Value,
                processName,
                imagePath,
                commandLine,
                parentProcessId > 0 ? parentProcessId : null,
                parentImagePath,
                seen,
                now,
                source);
        }
    }

    public void ObserveSysmonProcess(SysmonEventRecord record)
    {
        if (record.EventCode != 1)
        {
            return;
        }

        ObserveProcess(
            record.ProcessId,
            ExtractProcessName(record.Image),
            record.Image,
            record.CommandLine,
            record.ParentProcessId,
            record.ParentImage,
            record.UtcTime,
            "SysmonEventMonitor");
    }

    public ProcessAttributionResult AttributeFileActivity(FeatureVector features)
    {
        if (!_options.Attribution.EnableProcessAttribution)
        {
            return ProcessAttributionResult.None("Process attribution is disabled.");
        }

        var candidates = new List<ProcessAttributionCandidate>();
        var controlled = TryReadControlledWorkerCandidate(features.window_end);
        if (controlled is not null)
        {
            candidates.Add(controlled);
        }

        List<ProcessObservation> observations;
        lock (_lock)
        {
            PruneExpired(features.window_end);
            observations = _processCache.Values.ToList();
        }

        foreach (var observation in observations)
        {
            var candidate = ScoreObservation(observation, features);
            if (candidate is not null)
            {
                candidates.Add(candidate);
            }
        }

        var filtered = candidates
            .OrderByDescending(candidate => candidate.AttributionScore)
            .ThenByDescending(candidate => candidate.LastSeenUtc ?? DateTimeOffset.MinValue)
            .Take(5)
            .ToList();
        var best = filtered.FirstOrDefault();
        if (best is null || best.AttributionScore < _options.Attribution.MinConfidenceForReporting)
        {
            return new ProcessAttributionResult(
                false,
                null,
                filtered,
                "heuristic_v1",
                best?.AttributionScore ?? 0,
                "No attribution candidate reached the reporting confidence threshold.");
        }

        return new ProcessAttributionResult(
            true,
            best,
            filtered,
            "heuristic_v1",
            best.AttributionScore,
            best.AttributionReason);
    }

    public int CountProcessStarts(DateTimeOffset windowStart, DateTimeOffset windowEnd)
    {
        if (!_options.Attribution.EnableProcessAttribution)
        {
            return 0;
        }

        lock (_lock)
        {
            PruneExpired(windowEnd);
            return _processCache.Values.Count(observation =>
                observation.FirstSeenUtc >= windowStart
                && observation.FirstSeenUtc <= windowEnd);
        }
    }

    private ProcessAttributionCandidate? TryReadControlledWorkerCandidate(DateTimeOffset windowEnd)
    {
        if (!string.Equals(_options.Profile, "ControlledTerminationDemo", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = Path.GetFullPath(_options.ControlledWorkerStatePath);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<ControlledWorkerState>(
                File.ReadAllText(path),
                SerializerOptions);
            if (state is null || !state.AllowedForControlledTermination)
            {
                return null;
            }

            if (!string.Equals(state.WorkerProcessName, "RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new ProcessAttributionCandidate(
                state.WorkerProcessId,
                state.WorkerProcessName,
                state.WorkerExecutablePath,
                null,
                null,
                null,
                state.StartedAt,
                windowEnd,
                1.0,
                "Controlled worker state match.",
                "ControlledWorkerState");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private ProcessAttributionCandidate? ScoreObservation(ProcessObservation observation, FeatureVector features)
    {
        if (IsNeverAttribute(observation.ProcessName))
        {
            return null;
        }

        var score = 0.0;
        var reasons = new List<string>();
        var processName = observation.ProcessName ?? ExtractProcessName(observation.ImagePath) ?? "unknown";
        var startedBeforeWindow = observation.FirstSeenUtc <= features.window_end;
        var secondsBeforeWindow = (features.window_start - observation.FirstSeenUtc).TotalSeconds;

        if (startedBeforeWindow && secondsBeforeWindow is >= 0 and <= 10)
        {
            score += 0.3;
            reasons.Add("process started 0-10 seconds before the file activity window");
        }

        if (ContainsAny(processName, ["SafeWorker", "SafeSimulator"]))
        {
            score += 0.4;
            reasons.Add("process name matches SafeSimulator/SafeWorker");
        }

        if (LooksLikeProjectPath(observation.ImagePath))
        {
            score += 0.2;
            reasons.Add("process image is under the project/simulator path");
        }

        if (ContainsAny(observation.ParentImagePath, ["SafeSimulator"]))
        {
            score += 0.2;
            reasons.Add("parent process appears to be SafeSimulator");
        }

        if (IsLowConfidence(observation.ProcessName))
        {
            score = Math.Min(score, 0.2);
            reasons.Add("common shell/browser/editor process; confidence capped");
        }

        if (score <= 0)
        {
            return null;
        }

        score = Math.Clamp(score, 0, 1);
        return new ProcessAttributionCandidate(
            observation.ProcessId,
            processName,
            observation.ImagePath,
            observation.CommandLine,
            observation.ParentProcessId,
            observation.ParentImagePath,
            observation.FirstSeenUtc,
            observation.LastSeenUtc,
            score,
            string.Join("; ", reasons),
            observation.Source);
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var maxAge = TimeSpan.FromSeconds(Math.Max(10, _options.Attribution.ProcessCacheWindowSeconds));
        foreach (var key in _processCache
                     .Where(pair => now - pair.Value.LastSeenUtc > maxAge)
                     .Select(pair => pair.Key)
                     .ToList())
        {
            _processCache.Remove(key);
        }
    }

    private bool IsNeverAttribute(string? processName)
    {
        return _options.Attribution.NeverAttributeProcessNames.Any(name =>
            string.Equals(name, processName, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsLowConfidence(string? processName)
    {
        return _options.Attribution.LowConfidenceProcessNames.Any(name =>
            string.Equals(name, processName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeProjectPath(string? path)
    {
        return !string.IsNullOrWhiteSpace(path)
            && (path.Contains(@"\ransomware_defender\", StringComparison.OrdinalIgnoreCase)
                || path.Contains(@"\simulator\", StringComparison.OrdinalIgnoreCase)
                || path.Contains("RansomwareDefense.", StringComparison.OrdinalIgnoreCase));
    }

    private static bool ContainsAny(string? value, IReadOnlyList<string> needles)
    {
        return !string.IsNullOrWhiteSpace(value)
            && needles.Any(needle => value.Contains(needle, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ExtractProcessName(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        try
        {
            return Path.GetFileNameWithoutExtension(imagePath);
        }
        catch (ArgumentException)
        {
            return imagePath;
        }
    }

    private static string? FirstNonEmpty(string? candidate, string? fallback)
    {
        return string.IsNullOrWhiteSpace(candidate) ? fallback : candidate;
    }

    private sealed record ProcessObservation(
        int ProcessId,
        string? ProcessName,
        string? ImagePath,
        string? CommandLine,
        int? ParentProcessId,
        string? ParentImagePath,
        DateTimeOffset FirstSeenUtc,
        DateTimeOffset LastSeenUtc,
        string Source);

    private sealed record ControlledWorkerState(
        [property: JsonPropertyName("scenario")] string Scenario,
        [property: JsonPropertyName("worker_process_id")] int WorkerProcessId,
        [property: JsonPropertyName("worker_process_name")] string WorkerProcessName,
        [property: JsonPropertyName("worker_executable_path")] string WorkerExecutablePath,
        [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
        [property: JsonPropertyName("allowed_for_controlled_termination")] bool AllowedForControlledTermination);
}
