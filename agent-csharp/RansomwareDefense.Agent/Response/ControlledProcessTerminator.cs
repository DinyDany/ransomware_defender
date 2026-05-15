using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Response;

public sealed class ControlledProcessTerminator(
    IOptions<AgentOptions> options,
    ILogger<ControlledProcessTerminator> logger)
{
    private const string ControlledProfile = "ControlledTerminationDemo";
    private const string ControlledEncryptionProfile = "ControlledEncryptionDemo";
    private const string SafeWorkerProcessName = "RansomwareDefense.SafeWorker";
    private const string ControlledTargetDirectory = @"C:\RansomwareDefenseTest";
    private const string SafetyMarkerFileName = ".ransomware_defense_test_marker";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly AgentOptions _options = options.Value;

    public TerminationEvaluation Evaluate(string source, int? processId, string? image)
    {
        var target = ResolveTarget(source, processId, image);

        if (!IsControlledTerminationProfile())
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "Controlled termination is only available in the ControlledTerminationDemo or ControlledEncryptionDemo profile.");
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

        if (!IsAllowedTestProcessName(target.ProcessName))
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                $"Process name '{target.ProcessName}' is not an allowed test process.");
        }

        if (!LooksLikeSafeWorkerImage(target.ProcessPath))
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                "Process image does not identify the SafeWorker test binary.");
        }

        if (IsControlledEncryptionProfile() && !target.SafetyChecksPassed)
        {
            return TerminationEvaluation.Denied(
                target.ProcessId,
                target.ProcessName,
                target.ProcessPath,
                target.Reason ?? "Controlled encryption worker safety checks failed.");
        }

        return TerminationEvaluation.Allowed(
            target.ProcessId,
            target.ProcessName,
            target.ProcessPath,
            IsControlledEncryptionProfile()
                ? "Controlled encryption SafeWorker termination is allowed."
                : "Controlled SafeWorker test termination is allowed.");
    }

    public Task<TerminationAttemptResult> TryTerminateAsync(
        string source,
        int? processId,
        string? image,
        CancellationToken cancellationToken)
    {
        var evaluation = Evaluate(source, processId, image);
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
                var denied = TerminationEvaluation.Denied(
                    evaluation.TargetProcessId,
                    evaluation.TargetProcessName,
                    evaluation.TargetProcessPath,
                    "Target SafeWorker process is no longer running.");
                return Task.FromResult(TerminationAttemptResult.NotAttempted(denied));
            }

            if (!IsAllowedTestProcessName(process.ProcessName))
            {
                var denied = TerminationEvaluation.Denied(
                    evaluation.TargetProcessId,
                    process.ProcessName,
                    evaluation.TargetProcessPath,
                    $"Running process name '{process.ProcessName}' is not an allowed test process.");
                return Task.FromResult(TerminationAttemptResult.NotAttempted(denied));
            }

            process.Kill(entireProcessTree: false);
            process.WaitForExit(5000);
            logger.LogWarning(
                "Controlled SafeWorker test process terminated: {ProcessId} ({ProcessName})",
                process.Id,
                process.ProcessName);
            return Task.FromResult(TerminationAttemptResult.Attempted(
                evaluation,
                process.HasExited
                    ? "controlled_test_process_terminated"
                    : "controlled_test_process_termination_requested"));
        }
        catch (ArgumentException)
        {
            var denied = TerminationEvaluation.Denied(
                evaluation.TargetProcessId,
                evaluation.TargetProcessName,
                evaluation.TargetProcessPath,
                "Target SafeWorker process is not running.");
            return Task.FromResult(TerminationAttemptResult.NotAttempted(denied));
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
            return ResolveFromControlledWorkerState(_options.ControlledEncryptionWorkerStatePath, "controlled-real-encryption", requireEncryptionSafety: true);
        }

        if (ShouldUseControlledWorkerState(source, processId))
        {
            return ResolveFromControlledWorkerState(_options.ControlledWorkerStatePath, "controlled-termination-demo", requireEncryptionSafety: false);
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
        string expectedScenario,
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

            if (!string.Equals(
                    state.Scenario,
                    expectedScenario,
                    StringComparison.OrdinalIgnoreCase))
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
                TrimTrailingSeparator(Path.GetFullPath(ControlledTargetDirectory)),
                StringComparison.OrdinalIgnoreCase))
        {
            return "Controlled encryption worker target directory is not the configured test directory.";
        }

        var markerPath = Path.Combine(ControlledTargetDirectory, SafetyMarkerFileName);
        if (!File.Exists(markerPath))
        {
            return "Controlled encryption safety marker is missing.";
        }

        return null;
    }

    private bool IsControlledTerminationProfile()
    {
        return string.Equals(_options.Profile, ControlledProfile, StringComparison.OrdinalIgnoreCase)
            || IsControlledEncryptionProfile();
    }

    private bool IsControlledEncryptionProfile()
    {
        return string.Equals(_options.Profile, ControlledEncryptionProfile, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsAllowedTestProcessName(string processName)
    {
        return _options.Response.AllowedTestProcessNames.Any(allowed =>
            string.Equals(allowed, processName, StringComparison.OrdinalIgnoreCase));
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

    private static bool LooksLikeSafeWorkerImage(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return false;
        }

        return image.Contains(SafeWorkerProcessName, StringComparison.OrdinalIgnoreCase)
            && (image.Contains(@"\simulator\", StringComparison.OrdinalIgnoreCase)
                || image.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase)
                || image.EndsWith("RansomwareDefense.SafeWorker.exe", StringComparison.OrdinalIgnoreCase));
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
