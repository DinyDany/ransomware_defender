using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Response;

public sealed class ControlledProcessTerminator(
    IOptions<AgentOptions> options,
    ILogger<ControlledProcessTerminator> logger,
    ControllerSession? session = null,
    MonitoringRuntimeStatus? runtime = null)
{
    private const string ControlledProfile = "ControlledTerminationDemo";
    private const string ControlledEncryptionProfile = "ControlledEncryptionDemo";
    private const string IsolatedLabEnforcedProfile = "IsolatedLabEnforced";
    private const string SafeWorkerProcessName = "RansomwareDefense.SafeWorker";
    private const string SafeSimulatorProcessName = "RansomwareDefense.SafeSimulator";
    private const string AggregateDecisionSource = "SILRAD_PROCESS_WINDOW_AGGREGATION";
    private const string SafetyMarkerFileName = ".ransomware_defense_test_marker";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly AgentOptions _options = options.Value;

    public TerminationEvaluation Evaluate(string source, int? processId, string? image)
    {
        return Evaluate(source, processId, image, features: null);
    }

    public TerminationEvaluation Evaluate(
        string source,
        int? processId,
        string? image,
        IReadOnlyDictionary<string, object?>? features)
    {
        var target = ResolveTarget(source, processId, image);
        if (target.ProcessId == Environment.ProcessId)
            return TerminationEvaluation.Denied(target.ProcessId, target.ProcessName, target.ProcessPath,
                "The agent cannot terminate its own process.");
        if (string.Equals(source, SilradProcessEventDetector.Source, StringComparison.Ordinal)
            && target.ProcessId != processId)
            return TerminationEvaluation.Denied(processId, target.ProcessName, target.ProcessPath,
                "Process event decision must refer to the same process as the termination target.");

        if (!IsControlledTerminationProfile())
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "Controlled termination is only available in the ControlledTerminationDemo, ControlledEncryptionDemo, or IsolatedLabEnforced profile.");
        }

        if (_options.Response.DryRun || _options.DryRun)
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "DryRun prevents real process termination.");
        }

        if (!_options.Response.AllowControlledTestTermination)
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "Controlled test termination is disabled.");
        }

        if (!target.IsUsable)
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                target.Reason ?? "No valid SafeWorker target could be resolved.");
        }

        if (target.ProcessId is null or <= 0)
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "No valid target process id was provided.");
        }

        if (string.IsNullOrWhiteSpace(target.ProcessName))
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "No target process name could be derived.");
        }

        if (IsIsolatedLabEnforcedProfile())
        {
            var labFailure = ValidateIsolatedLabTermination(source, target, features);
            if (labFailure is not null)
            {
                return TerminationEvaluation.Denied(
                    target.ProcessId,
                    target.ProcessName,
                    target.ProcessPath,
                    labFailure);
            }
        }
        else if (!IsAllowedTestProcessName(target.ProcessName))
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                $"Process name '{target.ProcessName}' is not an allowed test process.");
        }

        if (IsIsolatedLabEnforcedProfile())
        {
            if (IsDeniedSystemPath(target.ProcessPath))
            {
                return TerminationEvaluation.Denied(
                    target.ProcessId,
                    target.ProcessName,
                    target.ProcessPath,
                    "Process image is under a protected Windows system directory.");
            }
        }
        else if (!LooksLikeAllowedControlledImage(target.ProcessName, target.ProcessPath, strictProjectPath: IsControlledEncryptionProfile()))
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "Process image does not identify an allowed controlled test binary.");
        }

        if (IsControlledEncryptionProfile())
        {
            if (!target.SafetyChecksPassed)
            {
                return TerminationEvaluation.Denied(
                    target.ProcessId,
                    target.ProcessName,
                    target.ProcessPath,
                    target.Reason ?? "Controlled encryption worker safety checks failed.");
            }

            var safetyFailure = ValidateControlledTargetDirectoryAndMarker();
            if (safetyFailure is not null)
            {
                return TerminationEvaluation.Denied(
                    target.ProcessId,
                    target.ProcessName,
                    target.ProcessPath,
                    safetyFailure);
            }
        }

        return TerminationEvaluation.Allowed(
            target.ProcessId,
            target.ProcessName,
            target.ProcessPath,
            IsControlledEncryptionProfile()
                ? "Controlled encryption SafeWorker termination is allowed."
                : IsIsolatedLabEnforcedProfile() ? "Isolated lab process termination is allowed."
                : "Controlled SafeWorker test termination is allowed.");
    }

    public Task<TerminationAttemptResult> TryTerminateAsync(
        string source,
        int? processId,
        string? image,
        CancellationToken cancellationToken)
    {
        return TryTerminateAsync(source, processId, image, features: null, cancellationToken);
    }

    public Task<TerminationAttemptResult> TryTerminateAsync(
        string source,
        int? processId,
        string? image,
        IReadOnlyDictionary<string, object?>? features,
        CancellationToken cancellationToken)
    {
        var evaluation = Evaluate(source, processId, image, features);
        if (!evaluation.TerminationAllowed)
        {
            logger.LogWarning(
                "Controlled termination denied for process {ProcessId} ({ProcessName}): {Reason}",
                evaluation.TargetProcessId,
                evaluation.TargetProcessName,
                evaluation.TerminationReason);
            return Task.FromResult(TerminationAttemptResult.NotAttempted(evaluation));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var process = Process.GetProcessById(evaluation.TargetProcessId!.Value);
            if (process.HasExited)
            {
                var exited = TerminationEvaluation.Allowed(
                    evaluation.TargetProcessId,
                    evaluation.TargetProcessName,
                    evaluation.TargetProcessPath,
                    "worker_already_exited");
                return Task.FromResult(TerminationAttemptResult.Attempted(exited, "worker_already_exited"));
            }

            if (IsNeverKillProcessName(process.ProcessName))
            {
                var denied = TerminationEvaluation.Denied(
                    evaluation.TargetProcessId,
                    process.ProcessName,
                    evaluation.TargetProcessPath,
                    $"Running process name '{process.ProcessName}' is on the never-kill denylist.");
                return Task.FromResult(TerminationAttemptResult.NotAttempted(denied));
            }

            if (!IsIsolatedLabEnforcedProfile() && !IsAllowedTestProcessName(process.ProcessName))
            {
                var denied = TerminationEvaluation.Denied(
                    evaluation.TargetProcessId,
                    process.ProcessName,
                    evaluation.TargetProcessPath,
                    $"Running process name '{process.ProcessName}' is not an allowed test process.");
                return Task.FromResult(TerminationAttemptResult.NotAttempted(denied));
            }

            if (string.Equals(source, SilradProcessEventDetector.Source, StringComparison.Ordinal))
            {
                if (session is not null)
                {
                    using var agent = Process.GetCurrentProcess();
                    if (!session.Enforce || runtime is not { SysmonListening: true, HasFailures: false }
                        || process.SessionId == 0 || process.SessionId != agent.SessionId)
                        return Task.FromResult(TerminationAttemptResult.NotAttempted(TerminationEvaluation.Denied(
                            processId, process.ProcessName, image, "Session or monitoring state does not permit a response.")));
                }
                var startValue = FeatureValue(features, "process_start_utc");
                var observedStart = startValue is DateTimeOffset offset ? offset
                    : DateTimeOffset.TryParse(Convert.ToString(startValue, System.Globalization.CultureInfo.InvariantCulture),
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                        ? parsed : (DateTimeOffset?)null;
                if (!MatchesProcessEventIdentity(processId, process.Id, image, process.MainModule?.FileName,
                    observedStart, new DateTimeOffset(process.StartTime.ToUniversalTime())))
                    return Task.FromResult(TerminationAttemptResult.NotAttempted(TerminationEvaluation.Denied(
                        processId, process.ProcessName, image, "Running process identity differs or its Sysmon process start event is missing.")));
            }

            var processName = process.ProcessName;
            cancellationToken.ThrowIfCancellationRequested();
            process.Kill(entireProcessTree: false);
            var exitConfirmed = process.WaitForExit(5000);
            logger.LogWarning(
                "Controlled lab process termination requested: {ProcessId} ({ProcessName}), exit confirmed: {Confirmed}",
                process.Id,
                processName,
                exitConfirmed);
            return Task.FromResult(TerminationAttemptResult.Attempted(
                evaluation,
                exitConfirmed
                    ? "controlled_test_process_terminated"
                    : "controlled_test_process_termination_requested"));
        }
        catch (ArgumentException)
        {
            var exited = TerminationEvaluation.Allowed(
                evaluation.TargetProcessId,
                evaluation.TargetProcessName,
                evaluation.TargetProcessPath,
                "worker_already_exited");
            return Task.FromResult(TerminationAttemptResult.Attempted(exited, "worker_already_exited"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(
                exception,
                "Controlled termination attempt failed for process {ProcessId} ({ProcessName}).",
                evaluation.TargetProcessId,
                evaluation.TargetProcessName);
            return Task.FromResult(TerminationAttemptResult.Attempted(
                evaluation,
                $"failed: {exception.Message}"));
        }
    }

    private TargetProcess ResolveTarget(string source, int? processId, string? image)
    {
        if (IsControlledEncryptionProfile())
        {
            if (IsAggregateDecisionSource(source) && processId is > 0 && !string.IsNullOrWhiteSpace(image))
            {
                var stateTarget = ResolveFromControlledWorkerState(
                    _options.ControlledEncryptionWorkerStatePath,
                    ["controlled-real-encryption", "advanced-ransomware-like"],
                    requireEncryptionSafety: true);
                if (stateTarget.IsUsable)
                {
                    return stateTarget;
                }

                return new TargetProcess(
                    processId,
                    ExtractProcessName(image),
                    image,
                    true,
                    true,
                    null);
            }

            return ResolveFromControlledWorkerState(
                _options.ControlledEncryptionWorkerStatePath,
                ["controlled-real-encryption", "advanced-ransomware-like"],
                requireEncryptionSafety: true);
        }

        if (IsIsolatedLabEnforcedProfile())
        {
            return new TargetProcess(
                processId,
                ExtractProcessName(image),
                image,
                processId is > 0 && !string.IsNullOrWhiteSpace(image),
                true,
                null);
        }

        if (ShouldUseControlledWorkerState(source, processId))
        {
            return ResolveFromControlledWorkerState(
                _options.ControlledWorkerStatePath,
                ["controlled-termination-demo"],
                requireEncryptionSafety: false);
        }

        return new TargetProcess(
            processId,
            ExtractProcessName(image),
            image,
            true,
            true,
            null);
    }

    private bool ShouldUseControlledWorkerState(string source, int? processId)
    {
        return processId is null or <= 0
            && string.Equals(source, "FILE_ACTIVITY_HEURISTIC", StringComparison.OrdinalIgnoreCase)
            && string.Equals(_options.Profile, ControlledProfile, StringComparison.OrdinalIgnoreCase)
            && _options.Response.AllowControlledTestTermination;
    }

    private TargetProcess ResolveFromControlledWorkerState(
        string configuredStatePath,
        IReadOnlyCollection<string> expectedScenarios,
        bool requireEncryptionSafety)
    {
        var statePath = Path.GetFullPath(configuredStatePath);
        if (!File.Exists(statePath))
        {
            return TargetProcess.Unusable(
                null,
                    "file_activity_window",
                    null,
                    false,
                    $"No valid target process id was provided and controlled worker state file was not found: {statePath}");
        }

        try
        {
            var json = File.ReadAllText(statePath);
            var state = JsonSerializer.Deserialize<ControlledWorkerState>(json, SerializerOptions);
            if (state is null)
            {
                return TargetProcess.Unusable(
                    null,
                    "file_activity_window",
                    null,
                    false,
                    "controlled_worker_state.json could not be parsed.");
            }

            if (!state.AllowedForControlledTermination)
            {
                return TargetProcess.Unusable(
                    state.WorkerProcessId,
                    state.WorkerProcessName,
                    state.WorkerExecutablePath,
                    false,
                    "Controlled worker state does not allow termination.");
            }

            if (!expectedScenarios.Any(expectedScenario => string.Equals(
                    state.Scenario,
                    expectedScenario,
                    StringComparison.OrdinalIgnoreCase)))
            {
                return TargetProcess.Unusable(
                    state.WorkerProcessId,
                    state.WorkerProcessName,
                    state.WorkerExecutablePath,
                    false,
                    "Controlled worker state belongs to a different scenario.");
            }

            if (requireEncryptionSafety)
            {
                var safetyFailure = ValidateControlledEncryptionState(state);
                if (safetyFailure is not null)
                {
                    return TargetProcess.Unusable(
                        state.WorkerProcessId,
                        state.WorkerProcessName,
                        state.WorkerExecutablePath,
                        false,
                        safetyFailure);
                }
            }

            return new TargetProcess(
                state.WorkerProcessId,
                state.WorkerProcessName,
                state.WorkerExecutablePath,
                true,
                true,
                null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return TargetProcess.Unusable(
                null,
                "file_activity_window",
                null,
                false,
                $"controlled_worker_state.json could not be read: {exception.Message}");
        }
    }

    private string? ValidateControlledEncryptionState(ControlledWorkerState state)
    {
        if (!state.SafetyMarkerVerified)
        {
            return "Controlled encryption worker state did not verify the safety marker.";
        }

        if (string.IsNullOrWhiteSpace(state.TargetDirectory))
        {
            return "Controlled encryption worker state did not include a target directory.";
        }

        var targetFailure = ValidateControlledTargetDirectoryAndMarker();
        if (targetFailure is not null)
            return targetFailure;

        string stateTargetDirectory;
        try
        {
            stateTargetDirectory = Path.GetFullPath(state.TargetDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Controlled encryption worker target directory is invalid.";
        }

        if (!string.Equals(
                TrimTrailingSeparator(stateTargetDirectory),
                TrimTrailingSeparator(Path.GetFullPath(_options.TargetDirectory)),
                StringComparison.OrdinalIgnoreCase))
        {
            return "Controlled encryption worker target directory is not the configured test directory.";
        }

        return null;
    }

    private string? ValidateControlledTargetDirectoryAndMarker()
    {
        string markerPath;
        try
        {
            var configuredTargetDirectory = Path.GetFullPath(_options.TargetDirectory);
            var allowedDirectory = RansomwareDefense.Measurements.MeasurementTestDirectory.GetPath();
            if (!string.Equals(
                    TrimTrailingSeparator(configuredTargetDirectory),
                    TrimTrailingSeparator(Path.GetFullPath(allowedDirectory)),
                    StringComparison.OrdinalIgnoreCase))
                return "Configured target directory is not the controlled test directory.";

            markerPath = Path.Combine(allowedDirectory, SafetyMarkerFileName);
            RansomwareDefense.Measurements.MeasurementTestDirectory.RejectReparsePoints(markerPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException
            or UnauthorizedAccessException or InvalidOperationException)
        {
            return "Configured target directory is invalid.";
        }

        return File.Exists(markerPath)
            ? null
            : "Controlled encryption safety marker is missing.";
    }

    private bool IsControlledTerminationProfile()
    {
        return string.Equals(_options.Profile, ControlledProfile, StringComparison.OrdinalIgnoreCase)
            || IsControlledEncryptionProfile()
            || IsIsolatedLabEnforcedProfile();
    }

    private bool IsControlledEncryptionProfile()
    {
        return string.Equals(_options.Profile, ControlledEncryptionProfile, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsIsolatedLabEnforcedProfile()
    {
        return string.Equals(_options.Profile, IsolatedLabEnforcedProfile, StringComparison.OrdinalIgnoreCase)
            || string.Equals(_options.Profile, "SilradProcessEventsEnforced", StringComparison.OrdinalIgnoreCase);
    }

    private string? ValidateIsolatedLabTermination(
        string source,
        TargetProcess target,
        IReadOnlyDictionary<string, object?>? features)
    {
        var processEventDecision = string.Equals(source, SilradProcessEventDetector.Source, StringComparison.Ordinal);
        if (!IsAggregateDecisionSource(source) && !processEventDecision)
        {
            return "IsolatedLabEnforced only permits SILRAD process/window aggregate block response actions.";
        }

        if (!string.Equals(_options.MonitoringScope.Mode, "FullMachineLab", StringComparison.OrdinalIgnoreCase)
            || !_options.MonitoringScope.LabOnly)
        {
            return "MonitoringScope must be FullMachineLab with LabOnly=true for isolated lab enforcement.";
        }

        if (!_options.Response.EnableResponseEngine)
        {
            return "Response engine is disabled.";
        }

        if (!processEventDecision && !_options.SilradModel.Aggregation.EnforcementEnabled)
        {
            return "SILRAD process/window aggregate enforcement is disabled.";
        }

        if (IsNeverKillProcessName(target.ProcessName))
        {
            return $"Process name '{target.ProcessName}' is on the never-kill denylist.";
        }

        if (IsDeniedSystemPath(target.ProcessPath))
        {
            return "Process image is under a protected Windows system directory.";
        }

        if (processEventDecision)
        {
            if (!_options.Model.IsProcessEventModel || _options.SilradModel.DecisionMode != "MlEnforced")
                return "Process event enforcement requires the matching representation and MlEnforced mode.";
            if (Convert.ToString(FeatureValue(features, "schema_hash")) != ProcessEventSchema.For(_options.Model).Hash)
                return "Process event feature schema mismatch.";
            var probability = FeatureDouble(features, "ransomware_probability");
            var threshold = FeatureDouble(features, "block_threshold");
            if (!double.IsFinite(probability) || !double.IsFinite(threshold) || threshold <= 0 || threshold > 1
                || probability < threshold || probability > 1)
                return "Process event model block threshold was not reached.";
            if (FeatureDouble(features, "event_count") < ProcessEventSchema.For(_options.Model).MinEvents)
                return "Not enough process events for an ML response.";
            return null;
        }

        var fileEventCount = FeatureInt(features, "file_create_count")
            + FeatureInt(features, "file_delete_count")
            + FeatureInt(features, "file_delete_detected_count");
        var eventCodeMixCount = FeatureInt(features, "event_code_mix_count");
        var uniqueTargetObjectCount = FeatureInt(features, "unique_target_object_count");
        var aggregateScore = FeatureDouble(features, "silrad_aggregate_score");
        var minFileEvents = Math.Max(1, _options.SilradModel.Aggregation.MinFileEventsForEarlyBlock);

        if (fileEventCount < minFileEvents)
        {
            return $"Aggregate window file event count {fileEventCount} is below lab enforcement threshold {minFileEvents}.";
        }

        if (eventCodeMixCount < 2)
        {
            return $"Aggregate window event_code_mix_count {eventCodeMixCount} is below lab enforcement threshold 2.";
        }

        const int uniqueTargetThreshold = 8;
        if (uniqueTargetObjectCount < uniqueTargetThreshold)
        {
            return $"Aggregate window unique_target_object_count {uniqueTargetObjectCount} is below lab enforcement threshold {uniqueTargetThreshold}.";
        }

        if (aggregateScore < _options.SilradModel.Aggregation.BlockScoreThreshold)
        {
            return $"Aggregate score {aggregateScore:0.###} is below block threshold {_options.SilradModel.Aggregation.BlockScoreThreshold:0.###}.";
        }

        return null;
    }

    private bool IsAllowedTestProcessName(string processName)
    {
        return _options.Response.AllowedTestProcessNames
            .Concat(_options.SilradModel.Aggregation.AllowedProcessNames)
            .Any(allowed => string.Equals(allowed, processName, StringComparison.OrdinalIgnoreCase));
    }

    public static bool MatchesProcessEventIdentity(int? observedId, int runningId, string? observedPath,
        string? runningPath, DateTimeOffset? observedStart, DateTimeOffset runningStart)
    {
        if (observedId != runningId || observedStart is null || string.IsNullOrWhiteSpace(observedPath)
            || string.IsNullOrWhiteSpace(runningPath) || (observedStart.Value - runningStart).Duration() > TimeSpan.FromSeconds(1))
            return false;
        return string.Equals(Path.GetFullPath(observedPath), Path.GetFullPath(runningPath), StringComparison.OrdinalIgnoreCase);
    }

    private bool IsNeverKillProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return true;
        }

        var normalized = NormalizeProcessName(processName);
        return _options.Response.NeverKillProcessNames.Any(denied =>
            string.Equals(NormalizeProcessName(denied), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeProcessName(string processName)
    {
        var fileName = processName;
        try
        {
            fileName = Path.GetFileName(processName);
        }
        catch (ArgumentException)
        {
        }

        return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;
    }

    private static string? ExtractProcessName(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        try
        {
            return Path.GetFileNameWithoutExtension(image);
        }
        catch (ArgumentException)
        {
            return image.Contains(SafeWorkerProcessName, StringComparison.OrdinalIgnoreCase)
                ? SafeWorkerProcessName
                : null;
        }
    }

    private static bool IsAggregateDecisionSource(string source)
    {
        return string.Equals(source, AggregateDecisionSource, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDeniedSystemPath(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return true;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(image);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windowsDirectory))
        {
            windowsDirectory = @"C:\Windows";
        }

        var system32 = Path.Combine(windowsDirectory, "System32") + Path.DirectorySeparatorChar;
        var sysWow64 = Path.Combine(windowsDirectory, "SysWOW64") + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(system32, StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(sysWow64, StringComparison.OrdinalIgnoreCase);
    }

    private static int FeatureInt(IReadOnlyDictionary<string, object?>? features, string name)
    {
        var value = FeatureValue(features, name);
        return int.TryParse(
            Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            out var parsed)
            ? parsed
            : 0;
    }

    private static double FeatureDouble(IReadOnlyDictionary<string, object?>? features, string name)
    {
        var value = FeatureValue(features, name);
        return double.TryParse(
            Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed)
            ? parsed
            : 0;
    }

    private static object? FeatureValue(IReadOnlyDictionary<string, object?>? features, string name)
    {
        if (features is null)
        {
            return null;
        }

        return features.TryGetValue(name, out var value) ? value : null;
    }

    private static bool LooksLikeAllowedControlledImage(string? processName, string? image, bool strictProjectPath)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return false;
        }

        var expectedFileName = string.Equals(processName, SafeSimulatorProcessName, StringComparison.OrdinalIgnoreCase)
            ? "RansomwareDefense.SafeSimulator.exe"
            : "RansomwareDefense.SafeWorker.exe";
        var expectedSegment = string.Equals(processName, SafeSimulatorProcessName, StringComparison.OrdinalIgnoreCase)
            ? @"\simulator\RansomwareDefense.SafeSimulator\"
            : @"\simulator\RansomwareDefense.SafeWorker\";

        if (!image.EndsWith(expectedFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (strictProjectPath)
        {
            return image.Contains(expectedSegment, StringComparison.OrdinalIgnoreCase)
                && image.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase);
        }

        return image.Contains(@"\simulator\", StringComparison.OrdinalIgnoreCase)
            || image.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase);
    }

    private static string TrimTrailingSeparator(string path)
    {
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private sealed record TargetProcess(
        int? ProcessId,
        string? ProcessName,
        string? ProcessPath,
        bool IsUsable,
        bool SafetyChecksPassed,
        string? Reason)
    {
        public static TargetProcess Unusable(
            int? processId,
            string? processName,
            string? processPath,
            bool safetyChecksPassed,
            string reason)
        {
            return new TargetProcess(processId, processName, processPath, false, safetyChecksPassed, reason);
        }
    }

    private sealed record ControlledWorkerState(
        [property: JsonPropertyName("scenario")] string Scenario,
        [property: JsonPropertyName("worker_process_id")] int WorkerProcessId,
        [property: JsonPropertyName("worker_process_name")] string WorkerProcessName,
        [property: JsonPropertyName("worker_executable_path")] string WorkerExecutablePath,
        [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
        [property: JsonPropertyName("allowed_for_controlled_termination")] bool AllowedForControlledTermination,
        [property: JsonPropertyName("target_directory")] string? TargetDirectory = null,
        [property: JsonPropertyName("measurement_id")] string? MeasurementId = null,
        [property: JsonPropertyName("safety_marker_verified")] bool SafetyMarkerVerified = false);
}

public sealed record TerminationEvaluation(
    bool TerminationAllowed,
    string TerminationReason,
    int? TargetProcessId,
    string? TargetProcessName,
    string? TargetProcessPath)
{
    public static TerminationEvaluation Allowed(
        int? processId,
        string? processName,
        string? processPath,
        string reason)
    {
        return new TerminationEvaluation(true, reason, processId, processName, processPath);
    }

    public static TerminationEvaluation Denied(
        int? processId,
        string? processName,
        string? processPath,
        string reason)
    {
        return new TerminationEvaluation(false, reason, processId, processName, processPath);
    }
}

public sealed record TerminationAttemptResult(
    bool AttemptedRealAction,
    string RealActionResult,
    bool TerminationAllowed,
    string TerminationReason,
    int? TargetProcessId,
    string? TargetProcessName,
    string? TargetProcessPath)
{
    public static TerminationAttemptResult NotAttempted(TerminationEvaluation evaluation)
    {
        return new TerminationAttemptResult(
            false,
            "not_attempted",
            evaluation.TerminationAllowed,
            evaluation.TerminationReason,
            evaluation.TargetProcessId,
            evaluation.TargetProcessName,
            evaluation.TargetProcessPath);
    }

    public static TerminationAttemptResult Attempted(TerminationEvaluation evaluation, string result)
    {
        return new TerminationAttemptResult(
            true,
            result,
            evaluation.TerminationAllowed,
            evaluation.TerminationReason,
            evaluation.TargetProcessId,
            evaluation.TargetProcessName,
            evaluation.TargetProcessPath);
    }
}
