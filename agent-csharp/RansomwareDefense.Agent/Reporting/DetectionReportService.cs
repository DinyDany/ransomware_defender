using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Alerts;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Response;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Reporting;

public sealed class DetectionReportService(
    IOptions<AgentOptions> options,
    ILogger<DetectionReportService> logger,
    JsonEventLogger? eventLogger = null,
    MonitoringRuntimeStatus? runtimeStatus = null) : BackgroundService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly AgentOptions _options = options.Value;
    private readonly SemaphoreSlim _reportGate = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await WriteReportAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path. StopAsync writes one final report.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await WriteReportAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    public async Task<DetectionReport> BuildReportAsync(CancellationToken cancellationToken = default)
    {
        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var logPath = Path.GetFullPath(_options.JsonLogPath);
        var decisions = File.Exists(logPath)
            ? FilterDecisionsToMeasurement(await ReadDecisionsAsync(logPath, cancellationToken), metadata)
            : [];
        var alerts = await ReadAlertsAsync(metadata, cancellationToken);
        return DetectionReport.FromDecisions(decisions, alerts, metadata);
    }

    public async Task WriteReportAsync(CancellationToken cancellationToken = default)
    {
        await _reportGate.WaitAsync(cancellationToken);
        try
        {
            if (eventLogger is not null) await eventLogger.FlushAsync(cancellationToken);
            var report = await BuildReportAsync(cancellationToken);
            var testReport = await BuildTestEvaluationReportAsync(cancellationToken);
            var alertReport = await BuildAlertReportAsync(cancellationToken);
            var responseReport = await BuildResponseReportAsync(cancellationToken);
            var comparisonReport = await BuildFileActivityModelComparisonReportAsync(cancellationToken);
            var silradReport = await BuildSilradMlDecisionReportAsync(cancellationToken);
            var sysmonCoverageReport = await BuildSysmonEventCoverageReportAsync(cancellationToken);
            var detectionJson = JsonSerializer.Serialize(report, SerializerOptions);
            var testJson = JsonSerializer.Serialize(testReport, SerializerOptions);
            var alertJson = JsonSerializer.Serialize(alertReport, SerializerOptions);
            var responseJson = JsonSerializer.Serialize(responseReport, SerializerOptions);
            var comparisonJson = JsonSerializer.Serialize(comparisonReport, SerializerOptions);
            var silradJson = JsonSerializer.Serialize(silradReport, SerializerOptions);
            var sysmonCoverageJson = JsonSerializer.Serialize(sysmonCoverageReport, SerializerOptions);
            await WriteReportFileAsync(_options.DetectionReportPath, detectionJson, cancellationToken);
            await WriteReportFileAsync(_options.TestEvaluationReportPath, testJson, cancellationToken);
            await WriteReportFileAsync(_options.AlertReportPath, alertJson, cancellationToken);
            await WriteReportFileAsync(_options.ResponseReportPath, responseJson, cancellationToken);
            await WriteReportFileAsync(_options.FileActivityModelComparisonReportPath, comparisonJson, cancellationToken);
            await WriteReportFileAsync(_options.SilradMlDecisionReportPath, silradJson, cancellationToken);
            await WriteReportFileAsync(_options.SysmonEventCoverageReportPath, sysmonCoverageJson, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            runtimeStatus?.Fail("Measurement report generation failed: " + exception.Message);
            logger.LogWarning(exception, "Failed to write detection report.");
        }
        finally { _reportGate.Release(); }
    }

    public async Task<AlertReport> BuildAlertReportAsync(CancellationToken cancellationToken = default)
    {
        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var alerts = await ReadAlertsAsync(metadata, cancellationToken);
        return AlertReport.FromAlerts(alerts, metadata);
    }

    public async Task<ResponseReport> BuildResponseReportAsync(CancellationToken cancellationToken = default)
    {
        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var actions = await ReadResponseActionsAsync(metadata, cancellationToken);
        return ResponseReport.FromActions(actions, metadata);
    }

    public async Task<FileActivityModelComparisonReport> BuildFileActivityModelComparisonReportAsync(
        CancellationToken cancellationToken = default)
    {
        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var logPath = Path.GetFullPath(_options.JsonLogPath);
        var decisions = File.Exists(logPath)
            ? FilterDecisionsToMeasurement(await ReadDecisionsAsync(logPath, cancellationToken), metadata)
            : [];
        var scenarioRuns = File.Exists(logPath)
            ? await ReadScopedRunsAsync(logPath, metadata, cancellationToken)
            : [];
        return FileActivityModelComparisonReport.FromDecisions(ApplyScenarioMetadata(decisions, scenarioRuns));
    }

    public async Task<SilradMlDecisionReport> BuildSilradMlDecisionReportAsync(
        CancellationToken cancellationToken = default)
    {
        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var logPath = Path.GetFullPath(_options.JsonLogPath);
        var decisions = File.Exists(logPath)
            ? await ReadDecisionsAsync(logPath, cancellationToken)
            : [];
        return SilradMlDecisionReport.FromDecisions(decisions, metadata, _options);
    }

    public async Task<SysmonEventCoverageReport> BuildSysmonEventCoverageReportAsync(
        CancellationToken cancellationToken = default)
    {
        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var logPath = Path.GetFullPath(_options.JsonLogPath);
        var sysmonEvents = File.Exists(logPath)
            ? FilterSysmonEventsToMeasurement(await ReadSysmonEventsAsync(logPath, cancellationToken), metadata)
            : [];
        var decisions = File.Exists(logPath)
            ? FilterDecisionsToMeasurement(await ReadDecisionsAsync(logPath, cancellationToken), metadata)
            : [];
        return SysmonEventCoverageReport.FromEvents(sysmonEvents, decisions, metadata, _options);
    }

    public async Task<TestEvaluationReport> BuildTestEvaluationReportAsync(
        CancellationToken cancellationToken = default)
    {
        var logPath = Path.GetFullPath(_options.JsonLogPath);
        if (!File.Exists(logPath))
        {
            return TestEvaluationReport.Empty();
        }

        var metadata = await ReadMeasurementMetadataAsync(cancellationToken);
        var decisions = FilterDecisionsToMeasurement(await ReadDecisionsAsync(logPath, cancellationToken), metadata);
        var scenarioRuns = await ReadScopedRunsAsync(logPath, metadata, cancellationToken);
        var responseActions = await ReadResponseActionsAsync(metadata, cancellationToken);
        return TestEvaluationReport.FromRuns(scenarioRuns, decisions, responseActions, metadata);
    }

    private async Task<MeasurementMetadata> ReadMeasurementMetadataAsync(CancellationToken cancellationToken)
    {
        var logPath = Path.GetFullPath(_options.JsonLogPath);
        var logsDirectory = Path.GetDirectoryName(logPath) ?? Directory.GetCurrentDirectory();
        var metadata = await MeasurementMetadata.TryReadAsync(
            Path.Combine(logsDirectory, "run_metadata.json"),
            cancellationToken)
            ?? await MeasurementMetadata.TryReadAsync(
                Path.Combine(logsDirectory, "current_measurement_context.json"),
                cancellationToken);

        return metadata ?? MeasurementMetadata.Fallback(
            _options.Profile,
            _options.DryRun,
            logsDirectory);
    }

    private static async Task WriteReportFileAsync(
        string path,
        string json,
        CancellationToken cancellationToken)
    {
        var reportPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(reportPath, json + Environment.NewLine, cancellationToken);
    }

    private static async Task<List<DecisionEntry>> ReadDecisionsAsync(
        string logPath,
        CancellationToken cancellationToken)
    {
        var decisions = new List<DecisionEntry>();
        await using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (TryParseDecision(line, out var decision))
            {
                decisions.Add(decision);
            }
        }

        // A prediction and its response are two records of one ML evaluation.
        // Prefer complete prediction records when they exist for that source.
        var predictionSources = decisions.Where(row => row.IsSilradPredictionEvent && !string.IsNullOrWhiteSpace(row.Source)).Select(row => row.Source).ToHashSet();
        return decisions.Where(row => row.IsSilradPredictionEvent || !predictionSources.Contains(row.Source)).ToList();
    }

    private static async Task<List<SysmonEventEntry>> ReadSysmonEventsAsync(
        string logPath,
        CancellationToken cancellationToken)
    {
        var events = new List<SysmonEventEntry>();
        await using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (TryParseSysmonEvent(line, out var sysmonEvent))
            {
                events.Add(sysmonEvent);
            }
        }

        return events;
    }

    private async Task<List<AlertRecord>> ReadAlertsAsync(
        MeasurementMetadata metadata,
        CancellationToken cancellationToken)
    {
        var logPath = Path.GetFullPath(_options.AlertsLogPath);
        if (!File.Exists(logPath))
        {
            return [];
        }

        var alerts = new List<AlertRecord>();
        await using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                if (!JsonLineBelongsToMeasurement(line, metadata, payloadPropertyName: null))
                {
                    continue;
                }

                var alert = JsonSerializer.Deserialize<AlertRecord>(line, SerializerOptions);
                if (alert is not null)
                {
                    alerts.Add(alert);
                }
            }
            catch (JsonException)
            {
                // Ignore malformed partial lines while the agent is running.
            }
        }

        return alerts;
    }

    private async Task<List<ResponseActionRecord>> ReadResponseActionsAsync(
        MeasurementMetadata metadata,
        CancellationToken cancellationToken)
    {
        var logPath = Path.GetFullPath(_options.ResponseActionsLogPath);
        if (!File.Exists(logPath))
        {
            return [];
        }

        var actions = new List<ResponseActionRecord>();
        List<ScenarioRunEntry>? legacyRuns = null;
        await using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var action = JsonSerializer.Deserialize<ResponseActionRecord>(line, SerializerOptions);
                if (action is null) continue;
                if (JsonLineBelongsToMeasurement(line, metadata, payloadPropertyName: null))
                {
                    actions.Add(action);
                }
                else if (action.MeasurementId is { } oldId && metadata.ScenarioRunIds?.Contains(oldId) == true
                    && action.RealActionResult == "controlled_test_process_terminated"
                    && action.AttemptedRealAction && !action.DryRun && action.TerminationAllowed
                    && File.Exists(_options.JsonLogPath))
                {
                    // Legacy simulator releases overwrote the parent ID during this one scenario.
                    legacyRuns ??= FilterScenarioRunsToMeasurement(
                        await ReadScenarioRunsAsync(Path.GetFullPath(_options.JsonLogPath), cancellationToken), metadata);
                    if (legacyRuns.Any(run => run.RunId == oldId && run.MeasurementId == metadata.MeasurementId
                        && run.Scenario == "controlled-termination-demo" && run.WorkerWasTerminated == true
                        && run.Matches(action)))
                        actions.Add(action with { MeasurementId = metadata.MeasurementId });
                }
            }
            catch (JsonException)
            {
                // Ignore malformed partial lines while the agent is running.
            }
        }

        return actions;
    }

    private static async Task<List<ScenarioRunEntry>> ReadScopedRunsAsync(
        string logPath, MeasurementMetadata metadata, CancellationToken cancellationToken)
    {
        var runs = FilterScenarioRunsToMeasurement(await ReadScenarioRunsAsync(logPath, cancellationToken), metadata);
        if (runs.Count == 0) return runs;
        var starts = FilterSysmonEventsToMeasurement(await ReadSysmonEventsAsync(logPath, cancellationToken), metadata)
            .Where(item => item.EventCode == 1 && item.ProcessId > 0 && item.Timestamp.HasValue)
            .ToList();
        return runs.Select(run =>
        {
            // Process creation precedes the simulator's scenario marker. Old archives have no simulator PID.
            var nearby = starts.Where(item => item.Timestamp >= run.StartedAt.AddSeconds(-3)
                && item.Timestamp <= run.FinishedAt.AddSeconds(3)).ToList();
            var simulator = nearby.Where(item => ScenarioRunEntry.IsImage(item.Image, "RansomwareDefense.SafeSimulator")
                && (run.SimulatorProcessId.HasValue ? item.ProcessId == run.SimulatorProcessId
                    : item.CommandLine?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Any(arg => arg.Trim('"') == run.Scenario) == true)).ToList();
            var worker = nearby.Where(item => (run.WorkerProcessId.HasValue ? item.ProcessId == run.WorkerProcessId
                    : item.CommandLine?.Contains(run.RunId, StringComparison.Ordinal) == true)
                && ScenarioRunEntry.IsImage(item.Image, "RansomwareDefense.SafeWorker")).ToList();
            return run with
            {
                SimulatorProcessId = run.SimulatorProcessId ?? (simulator.Count == 1 ? simulator[0].ProcessId : null),
                SimulatorGuid = simulator.Count == 1 ? simulator[0].ProcessGuid : null,
                WorkerProcessId = run.WorkerProcessId ?? (worker.Count == 1 ? worker[0].ProcessId : null),
                WorkerGuid = worker.Count == 1 ? worker[0].ProcessGuid : null
            };
        }).ToList();
    }

    private static async Task<List<ScenarioRunEntry>> ReadScenarioRunsAsync(
        string logPath,
        CancellationToken cancellationToken)
    {
        var starts = new Dictionary<string, ScenarioStartEntry>(StringComparer.OrdinalIgnoreCase);
        var ends = new List<ScenarioEndEntry>();
        var logDirectory = Path.GetDirectoryName(Path.GetFullPath(logPath));

        var scenarioLog = Path.Combine(logDirectory!, "simulator_events.jsonl");
        if (File.Exists(scenarioLog)) logPath = scenarioLog;

        await using var stream = new FileStream(
            logPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (TryParseScenarioStart(line, out var start))
            {
                starts[start.RunId] = start;
                continue;
            }

            if (TryParseScenarioEnd(line, out var end))
            {
                ends.Add(end);
            }
        }

        return ends
            .Where(end => starts.TryGetValue(end.RunId, out var start)
                && start.Scenario == end.Scenario && start.StartedAt <= end.FinishedAt)
            .Select(end =>
            {
                var start = starts[end.RunId];
                var summary = ReadScenarioSummary(end.SummaryPath, logDirectory, start.RunId);
                var ids = new[] { start.MeasurementId, end.MeasurementId, summary.MeasurementId }
                    .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (ids.Length > 1) return null;
                return new ScenarioRunEntry(
                    start.Scenario,
                    start.RunId,
                    start.StartedAt,
                    end.FinishedAt,
                    start.TargetDirectory,
                    end.SummaryPath,
                    NormalizeSourceRunFile(end.SummaryPath, logDirectory),
                    summary.WorkerProcessId,
                    summary.WorkerProcessName,
                    summary.WorkerWasTerminated,
                    ids.FirstOrDefault(), start.SimulatorProcessId);
            })
            .OfType<ScenarioRunEntry>()
            .OrderBy(run => run.StartedAt)
            .ToList();
    }

    private static string? NormalizeSourceRunFile(string? summaryPath, string? logDirectory)
    {
        if (string.IsNullOrWhiteSpace(summaryPath))
        {
            return null;
        }

        var normalized = summaryPath.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
        {
            return normalized;
        }

        if (normalized.StartsWith("logs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }

        if (!string.IsNullOrWhiteSpace(logDirectory))
        {
            var logsName = new DirectoryInfo(logDirectory).Name;
            if (string.Equals(logsName, "logs", StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine("logs", normalized);
            }
        }

        return normalized;
    }

    private static ScenarioSummaryInfo ReadScenarioSummary(string? summaryPath, string? logDirectory, string runId)
    {
        if (string.IsNullOrWhiteSpace(summaryPath))
        {
            return ScenarioSummaryInfo.Empty;
        }

        var candidates = new List<string> { summaryPath };
        if (logDirectory is not null)
            candidates.Insert(0, Path.Combine(logDirectory, "simulator_runs", Path.GetFileName(summaryPath)));
        if (!Path.IsPathRooted(summaryPath))
        {
            candidates.Add(Path.GetFullPath(summaryPath));
            if (!string.IsNullOrWhiteSpace(logDirectory))
            {
                candidates.Add(Path.GetFullPath(Path.Combine(logDirectory, "..", summaryPath)));
            }
        }

        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
        {
            return ScenarioSummaryInfo.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (TryGetString(root, "run_id", out var summaryRunId) && summaryRunId != runId)
                return ScenarioSummaryInfo.Empty;
            TryGetInt(root, "worker_process_id", out var workerProcessId);
            TryGetString(root, "worker_process_name", out var workerProcessName);
            TryGetBool(root, "worker_was_terminated", out var workerWasTerminated);
            TryGetString(root, "measurement_id", out var measurementId);
            return new ScenarioSummaryInfo(workerProcessId, workerProcessName, workerWasTerminated, measurementId);
        }
        catch (JsonException)
        {
            return ScenarioSummaryInfo.Empty;
        }
    }

    private static IReadOnlyList<DecisionEntry> ApplyScenarioMetadata(
        IReadOnlyList<DecisionEntry> decisions,
        IReadOnlyList<ScenarioRunEntry> scenarioRuns)
    {
        if (scenarioRuns.Count == 0)
        {
            return decisions;
        }

        return decisions
            .Select(decision =>
            {
                if (!decision.Timestamp.HasValue)
                {
                    return decision;
                }

                var run = scenarioRuns
                    .Where(candidate => candidate.Matches(decision))
                    .OrderByDescending(candidate => candidate.StartedAt)
                    .FirstOrDefault();

                return run is null
                    ? decision
                    : decision with
                    {
                        Scenario = run.Scenario,
                        ScenarioType = ScenarioTypeFor(run.Scenario),
                        Label = LabelFor(run.Scenario),
                        ExpectedResult = ExpectedResultForScenario(run.Scenario),
                        RunId = run.RunId
                    };
            })
            .ToList();
    }

    private static List<DecisionEntry> FilterDecisionsToMeasurement(
        IReadOnlyList<DecisionEntry> decisions,
        MeasurementMetadata metadata)
    {
        return decisions
            .Where(decision => BelongsToMeasurement(decision.MeasurementId, decision.Timestamp, metadata))
            .ToList();
    }

    private static List<SysmonEventEntry> FilterSysmonEventsToMeasurement(
        IReadOnlyList<SysmonEventEntry> events,
        MeasurementMetadata metadata)
    {
        return events
            .Where(sysmonEvent => BelongsToMeasurement(sysmonEvent.MeasurementId, sysmonEvent.Timestamp, metadata))
            .ToList();
    }

    private static List<ScenarioRunEntry> FilterScenarioRunsToMeasurement(
        IReadOnlyList<ScenarioRunEntry> runs,
        MeasurementMetadata metadata)
    {
        return runs
            .Where(run => (metadata.ScenarioRunIds is not { Count: > 0 } || metadata.ScenarioRunIds.Contains(run.RunId))
                && BelongsToMeasurement(run.MeasurementId, run.StartedAt, metadata)
                && BelongsToMeasurement(run.MeasurementId, run.FinishedAt, metadata))
            .ToList();
    }

    private static bool JsonLineBelongsToMeasurement(
        string line,
        MeasurementMetadata metadata,
        string? payloadPropertyName)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var payload = root;
            if (!string.IsNullOrWhiteSpace(payloadPropertyName)
                && root.TryGetProperty(payloadPropertyName, out var payloadElement))
            {
                payload = payloadElement;
            }
            else if (root.TryGetProperty("payload", out var defaultPayload))
            {
                payload = defaultPayload;
            }

            TryGetMeasurementId(root, payload, out var measurementId);
            DateTimeOffset? timestamp = null;
            if (TryGetTimestamp(root, out var rootTimestamp))
            {
                timestamp = rootTimestamp;
            }
            else if (TryGetDateTimeOffset(payload, "timestamp", out var payloadTimestamp))
            {
                timestamp = payloadTimestamp;
            }

            return BelongsToMeasurement(measurementId, timestamp, metadata);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool BelongsToMeasurement(
        string? itemMeasurementId,
        DateTimeOffset? timestamp,
        MeasurementMetadata metadata)
    {
        if (!string.IsNullOrWhiteSpace(itemMeasurementId))
        {
            return string.Equals(
                itemMeasurementId,
                metadata.MeasurementId,
                StringComparison.OrdinalIgnoreCase);
        }

        if (!timestamp.HasValue || !metadata.StartedAt.HasValue)
        {
            return true;
        }

        var lowerBound = metadata.StartedAt.Value.ToUniversalTime();
        var upperBound = (metadata.FinishedAt ?? DateTimeOffset.UtcNow).ToUniversalTime()
            .AddSeconds(30);
        var value = timestamp.Value.ToUniversalTime();
        return value >= lowerBound && value <= upperBound;
    }

    private static bool TryParseDecision(string line, out DecisionEntry decision)
    {
        decision = default;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!TryGetString(root, "eventType", out var eventType)
                || (!string.Equals(eventType, "response_decision", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(eventType, "SILRAD_ML_DECISION", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(eventType, "SILRAD_PROCESS_EVENT_DECISION", StringComparison.OrdinalIgnoreCase))
                || !root.TryGetProperty("payload", out var payload))
            {
                return false;
            }
            var isSilradPredictionEvent = string.Equals(eventType, "SILRAD_ML_DECISION", StringComparison.OrdinalIgnoreCase);
            var isProcessEventPrediction = string.Equals(eventType, "SILRAD_PROCESS_EVENT_DECISION", StringComparison.OrdinalIgnoreCase);
            if (isProcessEventPrediction && (!payload.TryGetProperty("model_available", out var available) || !available.GetBoolean()))
                return false;

            TryGetString(payload, isProcessEventPrediction ? "final_decision" : "decision", out var decisionText);
            if (string.IsNullOrWhiteSpace(decisionText))
            {
                TryGetString(payload, "ml_decision", out decisionText);
            }
            TryGetString(payload, "source", out var source);
            TryGetString(payload, "decision_source", out var decisionSource);
            TryGetString(payload, "final_decision_source", out var finalDecisionSource);
            TryGetString(payload, "final_decision", out var finalDecision);
            TryGetString(payload, "image", out var image);
            TryGetString(payload, "commandLine", out var commandLine);
            if (string.IsNullOrWhiteSpace(commandLine))
            {
                TryGetString(payload, "command_line", out commandLine);
            }
            TryGetString(payload, "parentImage", out var parentImage);
            if (string.IsNullOrWhiteSpace(parentImage))
            {
                TryGetString(payload, "parent_image", out parentImage);
            }
            TryGetString(payload, "parentCommandLine", out var parentCommandLine);
            if (string.IsNullOrWhiteSpace(parentCommandLine))
            {
                TryGetString(payload, "parent_command_line", out parentCommandLine);
            }
            TryGetString(payload, "targetObject", out var targetObject);
            if (string.IsNullOrWhiteSpace(targetObject))
            {
                TryGetString(payload, "target_object", out targetObject);
            }
            TryGetString(payload, "targetImage", out var targetImage);
            if (string.IsNullOrWhiteSpace(targetImage))
            {
                TryGetString(payload, "target_image", out targetImage);
            }
            TryGetString(payload, "process_name", out var processName);
            TryGetString(payload, "parent_process_name", out var parentProcessName);
            TryGetString(payload, "reason", out var reason);
            TryGetString(payload, "action", out var action);
            TryGetString(payload, "eventType", out var sysmonEventType);
            if (string.IsNullOrWhiteSpace(sysmonEventType))
            {
                TryGetString(payload, "event_type", out sysmonEventType);
            }
            TryGetString(payload, "processGuid", out var processGuid);
            if (string.IsNullOrWhiteSpace(processGuid))
            {
                TryGetString(payload, "process_guid", out processGuid);
            }
            TryGetInt(payload, "processId", out var processId);
            if (!processId.HasValue)
            {
                TryGetInt(payload, "process_id", out processId);
            }
            TryGetInt(payload, "eventCode", out var eventCode);
            if (!eventCode.HasValue)
            {
                TryGetInt(payload, "event_code", out eventCode);
            }
            TryGetDouble(payload, "ransomware_probability", out var probability);
            TryGetDouble(payload, "ml_probability", out var mlProbability);
            TryGetDouble(payload, "risk_score", out var riskScore);
            TryGetDouble(payload, "threshold", out var threshold);
            TryGetDouble(payload, "warn_threshold", out var warnThreshold);
            TryGetDouble(payload, "block_threshold", out var blockThreshold);
            TryGetString(payload, "ml_decision_source", out var mlDecisionSource);
            TryGetString(payload, "ml_reason", out var mlReason);
            TryGetString(payload, "model_name", out var modelName);
            TryGetString(payload, "model_type", out var modelType);
            TryGetString(payload, "model_scorer", out var modelScorer);
            TryGetString(payload, "rest_endpoint", out var restEndpoint);
            TryGetInt(payload, "feature_count", out var featureCount);
            TryGetInt(payload, "expected_feature_count", out var expectedFeatureCount);
            TryGetInt(payload, "non_zero_feature_count", out var nonZeroFeatureCount);
            TryGetStringList(payload, "missing_features", out var missingFeatures);
            if (missingFeatures is null)
            {
                TryGetStringList(payload, "missing_feature_columns", out missingFeatures);
            }
            TryGetStringList(payload, "extra_features", out var extraFeatures);
            if (extraFeatures is null)
            {
                TryGetStringList(payload, "extra_feature_columns", out extraFeatures);
            }
            TryGetStringList(payload, "expected_feature_columns", out var expectedFeatureColumns);
            TryGetStringList(payload, "received_feature_columns", out var receivedFeatureColumns);
            TryGetBool(payload, "all_expected_features_present", out var allExpectedFeaturesPresent);
            TryGetBool(payload, "silrad_model_loaded", out var silradModelLoaded);
            TryGetBool(payload, "silrad_using_mock_model", out var silradUsingMockModel);
            if (!silradUsingMockModel.HasValue)
            {
                TryGetBool(payload, "using_mock_model", out silradUsingMockModel);
            }
            TryGetString(payload, "heuristic_baseline_decision", out var heuristicBaselineDecision);
            TryGetString(payload, "heuristic_reason", out var heuristicReason);
            TryGetBool(payload, "ml_vs_heuristic_agreement", out var mlVsHeuristicAgreement);
            TryGetBool(payload, "file_activity_model_available", out var fileActivityModelAvailable);
            TryGetDouble(payload, "file_activity_model_probability", out var fileActivityModelProbability);
            TryGetString(payload, "file_activity_model_decision", out var fileActivityModelDecision);
            TryGetDouble(payload, "file_activity_model_threshold", out var fileActivityModelThreshold);
            TryGetBool(payload, "file_activity_model_reporting_only", out var fileActivityModelReportingOnly);
            TryGetString(payload, "file_activity_model_endpoint", out var fileActivityModelEndpoint);
            TryGetString(payload, "file_activity_model_error", out var fileActivityModelError);
            TryGetString(payload, "heuristic_decision", out var heuristicDecision);
            TryGetString(payload, "heuristic_original_decision", out var heuristicOriginalDecision);
            TryGetString(payload, "heuristic_final_decision", out var heuristicFinalDecision);
            TryGetString(payload, "ml_decision", out var mlDecision);
            TryGetBool(payload, "decision_agreement", out var decisionAgreement);
            TryGetString(payload, "decision_disagreement_type", out var decisionDisagreementType);
            TryGetBool(payload, "downgrade_applied", out var downgradeApplied);
            TryGetString(payload, "downgrade_reason", out var downgradeReason);
            TryGetString(payload, "heuristic_category", out var heuristicCategory);
            TryGetString(payload, "run_id", out var runId);
            TryGetMeasurementId(root, payload, out var measurementId);
            TryGetTimestamp(root, out var timestamp);
            var features = ExtractFeatures(payload, source);
            var attribution = ExtractAttribution(payload);

            if (string.IsNullOrWhiteSpace(image) && IsFileActivitySource(source))
            {
                image = "file_activity_window";
            }

            decision = new DecisionEntry(
                string.IsNullOrWhiteSpace(decisionText) ? "unknown" : decisionText,
                timestamp,
                source,
                probability,
                riskScore,
                threshold,
                reason,
                action,
                image,
                commandLine,
                parentImage,
                parentCommandLine,
                targetObject,
                targetImage,
                processName,
                parentProcessName,
                processId,
                processGuid,
                eventCode,
                sysmonEventType,
                features,
                attribution,
                fileActivityModelAvailable,
                fileActivityModelProbability,
                fileActivityModelDecision,
                fileActivityModelThreshold,
                fileActivityModelReportingOnly,
                fileActivityModelEndpoint,
                fileActivityModelError,
                heuristicDecision,
                heuristicOriginalDecision,
                heuristicFinalDecision,
                mlDecision,
                decisionAgreement,
                decisionDisagreementType,
                downgradeApplied,
                downgradeReason,
                heuristicCategory,
                decisionSource,
                finalDecisionSource,
                finalDecision,
                mlProbability,
                mlDecisionSource,
                mlReason,
                modelName,
                modelType,
                modelScorer,
                restEndpoint,
                featureCount,
                expectedFeatureCount,
                nonZeroFeatureCount,
                missingFeatures,
                extraFeatures,
                expectedFeatureColumns,
                receivedFeatureColumns,
                allExpectedFeaturesPresent,
                silradModelLoaded,
                silradUsingMockModel,
                warnThreshold,
                blockThreshold,
                heuristicBaselineDecision,
                heuristicReason,
                mlVsHeuristicAgreement,
                null,
                null,
                null,
                null,
                runId,
                measurementId,
                isSilradPredictionEvent || isProcessEventPrediction);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseSysmonEvent(string line, out SysmonEventEntry sysmonEvent)
    {
        sysmonEvent = default;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!TryGetString(root, "eventType", out var eventType)
                || !string.Equals(eventType, "sysmon_event", StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("payload", out var payload)
                || !payload.TryGetProperty("sysmon", out var sysmon))
            {
                return false;
            }

            TryGetTimestamp(root, out var timestamp);
            TryGetMeasurementId(root, payload, out var measurementId);
            TryGetInt(sysmon, "eventCode", out var eventCode);
            TryGetString(sysmon, "eventType", out var sysmonEventType);
            TryGetString(sysmon, "image", out var image);
            TryGetString(sysmon, "commandLine", out var commandLine);
            TryGetString(sysmon, "parentImage", out var parentImage);
            TryGetString(sysmon, "parentCommandLine", out var parentCommandLine);
            TryGetInt(sysmon, "processId", out var processId);
            TryGetString(sysmon, "processGuid", out var processGuid);
            TryGetString(sysmon, "targetObject", out var targetObject);
            TryGetString(sysmon, "targetImage", out var targetImage);
            TryGetString(sysmon, "task", out var task);
            TryGetInt(payload, "feature_count", out var featureCount);

            sysmonEvent = new SysmonEventEntry(
                timestamp,
                eventCode,
                sysmonEventType,
                image,
                commandLine,
                parentImage,
                parentCommandLine,
                processId,
                processGuid,
                targetObject,
                targetImage,
                task,
                featureCount,
                measurementId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseScenarioStart(string line, out ScenarioStartEntry start)
    {
        start = default;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!TryGetString(root, "eventType", out var eventType)
                || !string.Equals(eventType, "simulator_scenario_start", StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("payload", out var payload))
            {
                return false;
            }

            if (!TryGetString(payload, "scenario", out var scenario)
                || !TryGetString(payload, "run_id", out var runId)
                || !TryGetDateTimeOffset(payload, "started_at", out var startedAt))
            {
                return false;
            }

            TryGetString(payload, "target_directory", out var targetDirectory);
            TryGetInt(payload, "simulator_process_id", out var simulatorPid);
            TryGetMeasurementId(root, payload, out var measurementId);
            start = new ScenarioStartEntry(
                scenario!,
                runId!,
                startedAt!.Value,
                targetDirectory,
                measurementId, simulatorPid);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseScenarioEnd(string line, out ScenarioEndEntry end)
    {
        end = default;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!TryGetString(root, "eventType", out var eventType)
                || !string.Equals(eventType, "simulator_scenario_end", StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("payload", out var payload))
            {
                return false;
            }

            if (!TryGetString(payload, "scenario", out var scenario)
                || !TryGetString(payload, "run_id", out var runId)
                || !TryGetDateTimeOffset(payload, "finished_at", out var finishedAt))
            {
                return false;
            }

            TryGetString(payload, "summary_path", out var summaryPath);
            TryGetMeasurementId(root, payload, out var measurementId);
            end = new ScenarioEndEntry(
                scenario!,
                runId!,
                finishedAt!.Value,
                summaryPath,
                measurementId);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        value = property.GetString();
        return true;
    }

    private static bool TryGetMeasurementId(JsonElement root, JsonElement payload, out string? measurementId)
    {
        if (TryGetString(payload, "measurement_id", out measurementId)
            && !string.IsNullOrWhiteSpace(measurementId))
        {
            return true;
        }

        return TryGetString(root, "measurement_id", out measurementId)
            && !string.IsNullOrWhiteSpace(measurementId);
    }

    private static bool TryGetDouble(JsonElement element, string propertyName, out double? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number))
        {
            value = number;
            return true;
        }

        if (property.ValueKind == JsonValueKind.String
            && double.TryParse(property.GetString(), out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static bool TryGetInt(JsonElement element, string propertyName, out int? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number))
        {
            value = number;
            return true;
        }

        if (property.ValueKind == JsonValueKind.String
            && int.TryParse(property.GetString(), out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static bool TryGetBool(JsonElement element, string propertyName, out bool? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (property.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = property.GetBoolean();
            return true;
        }

        if (property.ValueKind == JsonValueKind.String
            && bool.TryParse(property.GetString(), out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static bool TryGetStringList(JsonElement element, string propertyName, out IReadOnlyList<string>? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        value = property
            .EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .ToList();
        return true;
    }

    private static bool TryGetTimestamp(JsonElement element, out DateTimeOffset? value)
    {
        value = null;
        if (!TryGetString(element, "timestamp", out var timestamp)
            || !DateTimeOffset.TryParse(timestamp, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryGetDateTimeOffset(JsonElement element, string propertyName, out DateTimeOffset? value)
    {
        value = null;
        if (!TryGetString(element, propertyName, out var timestamp)
            || !DateTimeOffset.TryParse(timestamp, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static IReadOnlyDictionary<string, object?>? ExtractFeatures(JsonElement payload, string? source)
    {
        if (!payload.TryGetProperty("features", out var features)
            || features.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var converted = ConvertObject(features);
        if (!IsFileActivitySource(source))
        {
            return converted;
        }
        return converted;
    }

    private static ProcessAttributionResult? ExtractAttribution(JsonElement payload)
    {
        if (!payload.TryGetProperty("attribution", out var attribution)
            || attribution.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        try
        {
            return attribution.Deserialize<ProcessAttributionResult>(SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, object?> ConvertObject(JsonElement element)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            values[property.Name] = ConvertValue(property.Value);
        }

        return values;
    }

    private static object? ConvertValue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => ConvertObject(element),
            JsonValueKind.Array => element.EnumerateArray().Select(ConvertValue).ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number when element.TryGetDouble(out var number) => number,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.ToString()
        };
    }

    private static bool IsFileActivitySource(string? source)
    {
        return !string.IsNullOrWhiteSpace(source)
            && (source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "CONTROLLED_ENCRYPTION_FAST_BLOCK", StringComparison.OrdinalIgnoreCase));
    }

    private static string ScenarioTypeFor(string? scenario)
    {
        if (string.IsNullOrWhiteSpace(scenario))
        {
            return "unknown";
        }

        if (scenario.StartsWith("benign-", StringComparison.OrdinalIgnoreCase))
        {
            return "benign";
        }

        if (scenario.StartsWith("suspicious-", StringComparison.OrdinalIgnoreCase))
        {
            return "suspicious";
        }

        if (string.Equals(scenario, "controlled-real-encryption", StringComparison.OrdinalIgnoreCase))
        {
            return "suspicious";
        }

        return string.Equals(scenario, "controlled-termination-demo", StringComparison.OrdinalIgnoreCase)
            ? "controlled_demo"
            : "unknown";
    }

    private static int? LabelFor(string? scenario)
    {
        return ScenarioTypeFor(scenario) switch
        {
            "benign" => 0,
            "suspicious" => 1,
            _ => null
        };
    }

    private static string ExpectedResultForScenario(string? scenario)
    {
        return scenario switch
        {
            "benign-small" => "allow",
            "benign-editor" => "allow",
            "benign-document-editing" => "allow",
            "benign-backup" => "allow_or_warn",
            "benign-photo-import" => "allow_or_warn",
            "benign-project-build" => "allow_or_warn",
            "benign-package-restore" => "allow_or_warn",
            "benign-log-rotation" => "allow_or_warn",
            "benign-backup-large" => "allow_or_warn",
            "suspicious-mass-write" => "warn_or_block",
            "suspicious-rename" => "warn_or_block",
            "controlled-real-encryption" => "warn_or_block",
            "controlled-termination-demo" => "controlled_termination",
            "advanced-ransomware-like" => "process_window_warn_or_block",
            "controlled-ransomware-like-advanced" => "process_window_warn_or_block",
            _ => "unknown"
        };
    }
}

public readonly record struct DecisionEntry(
    string Decision,
    DateTimeOffset? Timestamp,
    string? Source,
    double? Probability,
    double? RiskScore,
    double? Threshold,
    string? Reason,
    string? Action,
    string? Image,
    string? CommandLine,
    string? ParentImage,
    string? ParentCommandLine,
    string? TargetObject,
    string? TargetImage,
    string? ProcessName,
    string? ParentProcessName,
    int? ProcessId,
    string? ProcessGuid,
    int? EventCode,
    string? EventType,
    IReadOnlyDictionary<string, object?>? Features,
    ProcessAttributionResult? Attribution,
    bool? FileActivityModelAvailable,
    double? FileActivityModelProbability,
    string? FileActivityModelDecision,
    double? FileActivityModelThreshold,
    bool? FileActivityModelReportingOnly,
    string? FileActivityModelEndpoint,
    string? FileActivityModelError,
    string? HeuristicDecision,
    string? HeuristicOriginalDecision,
    string? HeuristicFinalDecision,
    string? MlDecision,
    bool? DecisionAgreement,
    string? DecisionDisagreementType,
    bool? DowngradeApplied,
    string? DowngradeReason,
    string? HeuristicCategory,
    string? DecisionSource,
    string? FinalDecisionSource,
    string? FinalDecision,
    double? MlProbability,
    string? MlDecisionSource,
    string? MlReason,
    string? ModelName,
    string? ModelType,
    string? ModelScorer,
    string? RestEndpoint,
    int? FeatureCount,
    int? ExpectedFeatureCount,
    int? NonZeroFeatureCount,
    IReadOnlyList<string>? MissingFeatures,
    IReadOnlyList<string>? ExtraFeatures,
    IReadOnlyList<string>? ExpectedFeatureColumns,
    IReadOnlyList<string>? ReceivedFeatureColumns,
    bool? AllExpectedFeaturesPresent,
    bool? SilradModelLoaded,
    bool? SilradUsingMockModel,
    double? WarnThreshold,
    double? BlockThreshold,
    string? HeuristicBaselineDecision,
    string? HeuristicReason,
    bool? MlVsHeuristicAgreement,
    string? Scenario,
    string? ScenarioType,
    int? Label,
    string? ExpectedResult,
    string? RunId,
    string? MeasurementId,
    bool IsSilradPredictionEvent = false);

public readonly record struct SysmonEventEntry(
    DateTimeOffset? Timestamp,
    int? EventCode,
    string? EventType,
    string? Image,
    string? CommandLine,
    string? ParentImage,
    string? ParentCommandLine,
    int? ProcessId,
    string? ProcessGuid,
    string? TargetObject,
    string? TargetImage,
    string? Task,
    int? FeatureCount,
    string? MeasurementId);

public sealed record DetectionReport(
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("measurement_name")] string MeasurementName,
    [property: JsonPropertyName("measurement_type")] string MeasurementType,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("total_decisions")] int TotalDecisions,
    [property: JsonPropertyName("allow_count")] int AllowCount,
    [property: JsonPropertyName("warn_count")] int WarnCount,
    [property: JsonPropertyName("block_count")] int BlockCount,
    [property: JsonPropertyName("average_probability")] double AverageProbability,
    [property: JsonPropertyName("max_probability")] double MaxProbability,
    [property: JsonPropertyName("top_suspicious_processes")] IReadOnlyList<SuspiciousProcessSummary> TopSuspiciousProcesses,
    [property: JsonPropertyName("blocked_events")] IReadOnlyList<DetailedDecisionEvent> BlockedEvents,
    [property: JsonPropertyName("warn_events")] IReadOnlyList<DetailedDecisionEvent> WarnEvents,
    [property: JsonPropertyName("alert_count")] int AlertCount,
    [property: JsonPropertyName("high_alert_count")] int HighAlertCount,
    [property: JsonPropertyName("medium_alert_count")] int MediumAlertCount,
    [property: JsonPropertyName("notification_count")] int NotificationCount,
    [property: JsonPropertyName("suppressed_notification_count")] int SuppressedNotificationCount,
    [property: JsonPropertyName("latest_alerts")] IReadOnlyList<AlertRecord> LatestAlerts)
{
    public static DetectionReport Empty()
    {
        return new DetectionReport(
            DateTimeOffset.UtcNow,
            $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_unknown_metadata_fallback",
            "unknown metadata fallback",
            "Metadata fallback",
            "unknown",
            true,
            0,
            0,
            0,
            0,
            0,
            0,
            [],
            [],
            [],
            0,
            0,
            0,
            0,
            0,
            []);
    }

    public static DetectionReport FromDecisions(
        IReadOnlyList<DecisionEntry> decisions,
        IReadOnlyList<AlertRecord> alerts,
        MeasurementMetadata metadata)
    {
        var probabilities = decisions
            .Where(decision => decision.Probability.HasValue)
            .Select(decision => decision.Probability!.Value)
            .ToList();

        var topProcesses = decisions
            .Select(decision => new
            {
                Decision = decision,
                Image = decision.Attribution?.HasCandidate == true
                    ? decision.Attribution.BestCandidate?.ImagePath ?? decision.Attribution.BestCandidate?.ProcessName
                    : decision.Image,
                ProcessId = decision.Attribution?.HasCandidate == true
                    ? decision.Attribution.BestCandidate?.ProcessId
                    : decision.ProcessId
            })
            .Where(item => !string.IsNullOrWhiteSpace(item.Image))
            .GroupBy(item => new { Image = item.Image!, item.ProcessId })
            .Select(group => new SuspiciousProcessSummary(
                group.Key.Image,
                group.Key.ProcessId,
                group.Count(),
                group.Count(item => IsDecision(item.Decision, "block")),
                group.Max(item => item.Decision.Probability ?? 0),
                LastDecision(group.Select(item => item.Decision)).Decision,
                LastDecision(group.Select(item => item.Decision)).Timestamp))
            .OrderByDescending(process => process.MaxProbability)
            .ThenByDescending(process => process.BlockCount)
            .ThenByDescending(process => process.DecisionCount)
            .Take(5)
            .ToList();

        var blockedEvents = decisions
            .Where(decision => IsDecision(decision, "block"))
            .Select(DetailedDecisionEvent.FromDecision)
            .ToList();
        var warnEvents = decisions
            .Where(decision => IsDecision(decision, "warn"))
            .Select(DetailedDecisionEvent.FromDecision)
            .ToList();

        return new DetectionReport(
            DateTimeOffset.UtcNow,
            metadata.MeasurementId,
            metadata.MeasurementName,
            metadata.MeasurementType,
            metadata.ActiveProfile,
            metadata.DryRun,
            decisions.Count,
            decisions.Count(decision => IsDecision(decision, "allow")),
            decisions.Count(decision => IsDecision(decision, "warn")),
            decisions.Count(decision => IsDecision(decision, "block")),
            probabilities.Count == 0 ? 0 : probabilities.Average(),
            probabilities.Count == 0 ? 0 : probabilities.Max(),
            topProcesses,
            blockedEvents,
            warnEvents,
            alerts.Count,
            alerts.Count(alert => IsSeverity(alert, "high")),
            alerts.Count(alert => IsSeverity(alert, "medium")),
            alerts.Count(alert => alert.NotificationShown),
            alerts.Count(alert => alert.NotificationSuppressed),
            alerts
                .OrderByDescending(alert => alert.Timestamp)
                .Take(10)
                .ToList());
    }

    private static bool IsDecision(DecisionEntry decision, string expected)
    {
        return string.Equals(decision.Decision, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSeverity(AlertRecord alert, string expected)
    {
        return string.Equals(alert.Severity, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static DecisionEntry LastDecision(IEnumerable<DecisionEntry> decisions)
    {
        return decisions
            .OrderByDescending(decision => decision.Timestamp ?? DateTimeOffset.MinValue)
            .First();
    }
}

public sealed record MeasurementMetadata(
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("measurement_name")] string MeasurementName,
    [property: JsonPropertyName("measurement_type")] string MeasurementType,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("source_directory")] string? SourceDirectory = null,
    [property: JsonPropertyName("started_at")] DateTimeOffset? StartedAt = null,
    [property: JsonPropertyName("finished_at")] DateTimeOffset? FinishedAt = null,
    [property: JsonPropertyName("scenario_run_ids")] IReadOnlyList<string>? ScenarioRunIds = null)
{
    public static async Task<MeasurementMetadata?> TryReadAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            TryGetString(root, "measurement_id", out var measurementId);
            TryGetString(root, "measurement_name", out var measurementName);
            TryGetString(root, "measurement_type", out var measurementType);
            TryGetString(root, "active_profile", out var activeProfile);
            TryGetString(root, "source_directory", out var sourceDirectory);
            TryGetBool(root, "dry_run", out var dryRun);
            TryGetDateTimeOffset(root, "started_at", out var startedAt);
            TryGetDateTimeOffset(root, "finished_at", out var finishedAt);

            if (string.IsNullOrWhiteSpace(measurementId))
            {
                return null;
            }

            return new MeasurementMetadata(
                measurementId,
                string.IsNullOrWhiteSpace(measurementName) ? measurementId : measurementName,
                string.IsNullOrWhiteSpace(measurementType) ? "Unknown/mixed measurement" : measurementType,
                string.IsNullOrWhiteSpace(activeProfile) ? "unknown" : activeProfile,
                dryRun ?? true,
                sourceDirectory,
                startedAt,
                finishedAt,
                root.TryGetProperty("scenario_run_ids", out var ids) && ids.ValueKind == JsonValueKind.Array
                    ? ids.Deserialize<string[]>() : null);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static MeasurementMetadata Fallback(string activeProfile, bool dryRun, string sourceDirectory)
    {
        var profile = string.IsNullOrWhiteSpace(activeProfile) ? "unknown" : activeProfile;
        var safeProfile = new string(profile.Select(character =>
            char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : '_').ToArray());
        var measurementId = $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{safeProfile}_metadata_fallback";
        return new MeasurementMetadata(
            measurementId,
            $"{profile} metadata fallback",
            "Metadata fallback",
            profile,
            dryRun,
            sourceDirectory,
            null,
            null);
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();
            return !string.IsNullOrWhiteSpace(value);
        }

        return false;
    }

    private static bool TryGetBool(JsonElement element, string propertyName, out bool? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.True || property.ValueKind == JsonValueKind.False)
        {
            value = property.GetBoolean();
            return true;
        }

        return false;
    }

    private static bool TryGetDateTimeOffset(JsonElement element, string propertyName, out DateTimeOffset? value)
    {
        value = null;
        if (!TryGetString(element, propertyName, out var timestamp)
            || !DateTimeOffset.TryParse(timestamp, out var parsed))
        {
            return false;
        }

        value = parsed.ToUniversalTime();
        return true;
    }
}

public sealed record AlertReport(
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("measurement_name")] string MeasurementName,
    [property: JsonPropertyName("measurement_type")] string MeasurementType,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("alert_count")] int AlertCount,
    [property: JsonPropertyName("medium_alert_count")] int MediumAlertCount,
    [property: JsonPropertyName("high_alert_count")] int HighAlertCount,
    [property: JsonPropertyName("notification_count")] int NotificationCount,
    [property: JsonPropertyName("suppressed_notification_count")] int SuppressedNotificationCount,
    [property: JsonPropertyName("attributed_alerts_count")] int AttributedAlertsCount,
    [property: JsonPropertyName("unattributed_alerts_count")] int UnattributedAlertsCount,
    [property: JsonPropertyName("latest_alerts")] IReadOnlyList<AlertRecord> LatestAlerts,
    [property: JsonPropertyName("latest_attributed_events")] IReadOnlyList<AttributionEventSummary> LatestAttributedEvents,
    [property: JsonPropertyName("top_alert_sources")] IReadOnlyList<AlertSourceSummary> TopAlertSources)
{
    public static AlertReport FromAlerts(IReadOnlyList<AlertRecord> alerts, MeasurementMetadata metadata)
    {
        return new AlertReport(
            DateTimeOffset.UtcNow,
            metadata.MeasurementId,
            metadata.MeasurementName,
            metadata.MeasurementType,
            metadata.ActiveProfile,
            metadata.DryRun,
            alerts.Count,
            alerts.Count(alert => IsSeverity(alert, "medium")),
            alerts.Count(alert => IsSeverity(alert, "high")),
            alerts.Count(alert => alert.NotificationShown),
            alerts.Count(alert => alert.NotificationSuppressed),
            alerts.Count(alert => alert.Attribution?.HasCandidate == true),
            alerts.Count(alert => alert.Attribution is null || !alert.Attribution.HasCandidate),
            alerts.OrderByDescending(alert => alert.Timestamp).Take(10).ToList(),
            alerts
                .Where(alert => alert.Attribution?.HasCandidate == true)
                .OrderByDescending(alert => alert.Timestamp)
                .Take(10)
                .Select(alert => new AttributionEventSummary(
                    alert.Timestamp,
                    alert.Decision,
                    alert.Attribution!.BestCandidate?.ProcessName,
                    alert.Attribution.BestCandidate?.ProcessId,
                    alert.Attribution.AttributionConfidence,
                    alert.Attribution.BestCandidate?.AttributionReason ?? alert.Attribution.Notes))
                .ToList(),
            alerts
                .GroupBy(alert => alert.Source)
                .Select(group => new AlertSourceSummary(
                    group.Key,
                    group.Count(),
                    group.Count(alert => IsSeverity(alert, "medium")),
                    group.Count(alert => IsSeverity(alert, "high"))))
                .OrderByDescending(source => source.AlertCount)
                .ThenByDescending(source => source.HighAlertCount)
                .Take(10)
                .ToList());
    }

    private static bool IsSeverity(AlertRecord alert, string expected)
    {
        return string.Equals(alert.Severity, expected, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record AlertSourceSummary(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("alert_count")] int AlertCount,
    [property: JsonPropertyName("medium_alert_count")] int MediumAlertCount,
    [property: JsonPropertyName("high_alert_count")] int HighAlertCount);

public sealed record AttributionEventSummary(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("decision")] string Decision,
    [property: JsonPropertyName("process_name")] string? ProcessName,
    [property: JsonPropertyName("process_id")] int? ProcessId,
    [property: JsonPropertyName("confidence")] double Confidence,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record ResponseReport(
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("measurement_name")] string MeasurementName,
    [property: JsonPropertyName("measurement_type")] string MeasurementType,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("total_response_actions")] int TotalResponseActions,
    [property: JsonPropertyName("dry_run_actions")] int DryRunActions,
    [property: JsonPropertyName("real_actions")] int RealActions,
    [property: JsonPropertyName("attempted_real_actions")] int AttemptedRealActions,
    [property: JsonPropertyName("successful_test_terminations")] int SuccessfulTestTerminations,
    [property: JsonPropertyName("successful_controlled_encryption_terminations")] int SuccessfulControlledEncryptionTerminations,
    [property: JsonPropertyName("denied_terminations")] int DeniedTerminations,
    [property: JsonPropertyName("latest_actions")] IReadOnlyList<ResponseActionRecord> LatestActions,
    [property: JsonPropertyName("actions_by_source")] IReadOnlyList<ResponseActionSourceSummary> ActionsBySource)
{
    public static ResponseReport FromActions(IReadOnlyList<ResponseActionRecord> actions, MeasurementMetadata metadata)
    {
        return new ResponseReport(
            DateTimeOffset.UtcNow,
            metadata.MeasurementId,
            metadata.MeasurementName,
            metadata.MeasurementType,
            metadata.ActiveProfile,
            metadata.DryRun,
            actions.Count,
            actions.Count(action => action.DryRun),
            actions.Count(action => !action.DryRun),
            actions.Count(action => action.AttemptedRealAction),
            actions.Count(action =>
                string.Equals(action.RealActionResult, "terminated", StringComparison.OrdinalIgnoreCase)
                || string.Equals(action.RealActionResult, "controlled_test_process_terminated", StringComparison.OrdinalIgnoreCase)),
            actions.Count(action =>
                string.Equals(action.RealActionResult, "controlled_test_process_terminated", StringComparison.OrdinalIgnoreCase)
                && string.Equals(action.TargetProcessName, "RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase)
                && action.TerminationReason.Contains("Controlled encryption", StringComparison.OrdinalIgnoreCase)
                && action.TargetProcessPath?.Contains(
                    @"\simulator\RansomwareDefense.SafeWorker\",
                    StringComparison.OrdinalIgnoreCase) == true),
            actions.Count(action => !action.TerminationAllowed),
            actions.OrderByDescending(action => action.Timestamp).Take(10).ToList(),
            actions
                .GroupBy(action => action.Source)
                .Select(group => new ResponseActionSourceSummary(
                    group.Key,
                    group.Count(),
                    group.Count(action => action.DryRun),
                    group.Count(action => !action.DryRun)))
                .OrderByDescending(source => source.ActionCount)
                .Take(10)
                .ToList());
    }
}

public sealed record ResponseActionSourceSummary(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("action_count")] int ActionCount,
    [property: JsonPropertyName("dry_run_actions")] int DryRunActions,
    [property: JsonPropertyName("real_actions")] int RealActions);

public sealed record SysmonEventCoverageReport(
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("total_sysmon_events_seen")] int TotalSysmonEventsSeen,
    [property: JsonPropertyName("total_sysmon_events_scored_by_silrad")] int TotalSysmonEventsScoredBySilrad,
    [property: JsonPropertyName("event_code_counts")] IReadOnlyDictionary<string, int> EventCodeCounts,
    [property: JsonPropertyName("observed_event_code_counts")] IReadOnlyDictionary<string, int> ObservedEventCodeCounts,
    [property: JsonPropertyName("safeworker_event_code_counts")] IReadOnlyDictionary<string, int> SafeworkerEventCodeCounts,
    [property: JsonPropertyName("test_directory_event_count")] int TestDirectoryEventCount,
    [property: JsonPropertyName("target_object_event_count")] int TargetObjectEventCount,
    [property: JsonPropertyName("process_create_event_count")] int ProcessCreateEventCount,
    [property: JsonPropertyName("file_create_event_count")] int FileCreateEventCount,
    [property: JsonPropertyName("file_delete_event_count")] int FileDeleteEventCount,
    [property: JsonPropertyName("registry_event_count")] int RegistryEventCount,
    [property: JsonPropertyName("configured_scored_event_codes")] IReadOnlyList<int> ConfiguredScoredEventCodes,
    [property: JsonPropertyName("missing_expected_event_codes")] IReadOnlyList<int> MissingExpectedEventCodes,
    [property: JsonPropertyName("file_related_event_count")] int FileRelatedEventCount,
    [property: JsonPropertyName("registry_related_event_count")] int RegistryRelatedEventCount,
    [property: JsonPropertyName("process_access_event_count")] int ProcessAccessEventCount,
    [property: JsonPropertyName("image_load_event_count")] int ImageLoadEventCount,
    [property: JsonPropertyName("dns_event_count")] int DnsEventCount,
    [property: JsonPropertyName("file_event_coverage_warning")] bool FileEventCoverageWarning,
    [property: JsonPropertyName("warning_text")] string? WarningText,
    [property: JsonPropertyName("scored_event_code_counts")] IReadOnlyDictionary<string, int> ScoredEventCodeCounts,
    [property: JsonPropertyName("unscored_event_code_counts")] IReadOnlyDictionary<string, int> UnscoredEventCodeCounts,
    [property: JsonPropertyName("sample_safeworker_events")] IReadOnlyList<SysmonEventSample> SampleSafeworkerEvents,
    [property: JsonPropertyName("sample_test_directory_events")] IReadOnlyList<SysmonEventSample> SampleTestDirectoryEvents)
{
    public static SysmonEventCoverageReport FromEvents(
        IReadOnlyList<SysmonEventEntry> events,
        IReadOnlyList<DecisionEntry> decisions,
        MeasurementMetadata metadata,
        AgentOptions options)
    {
        var scored = decisions
            .Where(decision => string.Equals(decision.Source, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
                || string.Equals(decision.MlDecisionSource, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
                || string.Equals(decision.Source, "MOCK_SCORER", StringComparison.OrdinalIgnoreCase)
                || string.Equals(decision.MlDecisionSource, "MOCK_SCORER", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var scoredCodes = scored
            .Where(decision => decision.EventCode.HasValue)
            .Select(decision => decision.EventCode!.Value)
            .ToHashSet();
        var unscoredEvents = events
            .Where(sysmonEvent => sysmonEvent.EventCode.HasValue && !scoredCodes.Contains(sysmonEvent.EventCode.Value))
            .ToList();
        var configuredCodes = ResolveConfiguredScoredEventCodes(options);
        var observedCodes = events
            .Where(sysmonEvent => sysmonEvent.EventCode.HasValue)
            .Select(sysmonEvent => sysmonEvent.EventCode!.Value)
            .ToHashSet();
        var missingExpectedCodes = configuredCodes
            .Where(code => !observedCodes.Contains(code))
            .ToList();
        var fileRelatedEventCount = events.Count(sysmonEvent => IsFileRelatedEventCode(sysmonEvent.EventCode));
        var fileEventCoverageWarning = configuredCodes.Any(code => code is 11 or 23)
            && !observedCodes.Contains(11)
            && !observedCodes.Contains(23);
        var warningText = fileEventCoverageWarning
            ? "No Sysmon file create/delete events were observed during the measurement. Check Sysmon configuration."
            : null;
        var eventCodeCounts = CountByCode(events.Select(sysmonEvent => sysmonEvent.EventCode));

        return new SysmonEventCoverageReport(
            metadata.MeasurementId,
            DateTimeOffset.UtcNow,
            metadata.ActiveProfile,
            events.Count,
            scored.Count,
            eventCodeCounts,
            eventCodeCounts,
            CountByCode(events.Where(IsSafeworkerEvent).Select(sysmonEvent => sysmonEvent.EventCode)),
            events.Count(item => IsTestDirectoryEvent(item, options.TargetDirectory)),
            events.Count(sysmonEvent => !string.IsNullOrWhiteSpace(sysmonEvent.TargetObject)),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 1),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 11),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 23 || sysmonEvent.EventCode == 26),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 12 || sysmonEvent.EventCode == 13 || sysmonEvent.EventCode == 14),
            configuredCodes,
            missingExpectedCodes,
            fileRelatedEventCount,
            events.Count(sysmonEvent => IsRegistryRelatedEventCode(sysmonEvent.EventCode)),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 10),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 7),
            events.Count(sysmonEvent => sysmonEvent.EventCode == 22),
            fileEventCoverageWarning,
            warningText,
            CountByCode(scored.Select(decision => decision.EventCode)),
            CountByCode(unscoredEvents.Select(sysmonEvent => sysmonEvent.EventCode)),
            events
                .Where(IsSafeworkerEvent)
                .OrderByDescending(sysmonEvent => sysmonEvent.Timestamp ?? DateTimeOffset.MinValue)
                .Take(10)
                .Select(SysmonEventSample.FromEvent)
                .ToList(),
            events
                .Where(item => IsTestDirectoryEvent(item, options.TargetDirectory))
                .OrderByDescending(sysmonEvent => sysmonEvent.Timestamp ?? DateTimeOffset.MinValue)
                .Take(10)
                .Select(SysmonEventSample.FromEvent)
                .ToList());
    }

    private static IReadOnlyList<int> ResolveConfiguredScoredEventCodes(AgentOptions options)
    {
        IEnumerable<int> codes = options.SilradModel.ScoredEventCodes.Count > 0
            ? options.SilradModel.ScoredEventCodes
            : SilradModelOptions.DefaultScoredEventCodes;
        return codes
            .Where(code => code > 0)
            .Distinct()
            .OrderBy(code => code)
            .ToList();
    }

    private static bool IsFileRelatedEventCode(int? eventCode)
    {
        return eventCode is 2 or 11 or 15 or 23 or 25 or 26;
    }

    private static bool IsRegistryRelatedEventCode(int? eventCode)
    {
        return eventCode is 12 or 13 or 14;
    }

    private static IReadOnlyDictionary<string, int> CountByCode(IEnumerable<int?> codes)
    {
        return codes
            .Where(code => code.HasValue)
            .GroupBy(code => code!.Value)
            .OrderBy(group => group.Key)
            .ToDictionary(group => group.Key.ToString(CultureInfo.InvariantCulture), group => group.Count(), StringComparer.Ordinal);
    }

    private static bool IsSafeworkerEvent(SysmonEventEntry sysmonEvent)
    {
        return ContainsSafeworker(sysmonEvent.Image)
            || ContainsSafeworker(sysmonEvent.CommandLine)
            || ContainsSafeworker(sysmonEvent.ParentImage)
            || ContainsSafeworker(sysmonEvent.ParentCommandLine);
    }

    private static bool IsTestDirectoryEvent(SysmonEventEntry sysmonEvent, string targetDirectory)
    {
        return MeasurementPath.ContainsTarget(sysmonEvent.TargetObject, targetDirectory)
            || MeasurementPath.ContainsTarget(sysmonEvent.Image, targetDirectory)
            || MeasurementPath.ContainsTarget(sysmonEvent.CommandLine, targetDirectory);
    }

    private static bool ContainsSafeworker(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains("RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase);
    }

}

public sealed record SysmonEventSample(
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp,
    [property: JsonPropertyName("event_code")] int? EventCode,
    [property: JsonPropertyName("event_type")] string? EventType,
    [property: JsonPropertyName("image")] string? Image,
    [property: JsonPropertyName("process_id")] int? ProcessId,
    [property: JsonPropertyName("process_guid")] string? ProcessGuid,
    [property: JsonPropertyName("command_line")] string? CommandLine,
    [property: JsonPropertyName("parent_image")] string? ParentImage,
    [property: JsonPropertyName("target_object")] string? TargetObject)
{
    public static SysmonEventSample FromEvent(SysmonEventEntry sysmonEvent)
    {
        return new SysmonEventSample(
            sysmonEvent.Timestamp,
            sysmonEvent.EventCode,
            sysmonEvent.EventType,
            sysmonEvent.Image,
            sysmonEvent.ProcessId,
            sysmonEvent.ProcessGuid,
            sysmonEvent.CommandLine,
            sysmonEvent.ParentImage,
            sysmonEvent.TargetObject);
    }
}

public sealed record SilradMlDecisionReport(
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("primary_detection_model")] string PrimaryDetectionModel,
    [property: JsonPropertyName("model_source")] string ModelSource,
    [property: JsonPropertyName("model_scorer")] string ModelScorer,
    [property: JsonPropertyName("rest_endpoint")] string RestEndpoint,
    [property: JsonPropertyName("feature_count")] int FeatureCount,
    [property: JsonPropertyName("decision_mode")] string DecisionMode,
    [property: JsonPropertyName("warn_threshold")] double WarnThreshold,
    [property: JsonPropertyName("block_threshold")] double BlockThreshold,
    [property: JsonPropertyName("rest_api_status")] string RestApiStatus,
    [property: JsonPropertyName("silrad_model_loaded")] bool SilradModelLoaded,
    [property: JsonPropertyName("silrad_using_mock_model")] bool SilradUsingMockModel,
    [property: JsonPropertyName("total_ml_decisions")] int TotalMlDecisions,
    [property: JsonPropertyName("ml_allow_count")] int MlAllowCount,
    [property: JsonPropertyName("ml_warn_count")] int MlWarnCount,
    [property: JsonPropertyName("ml_block_count")] int MlBlockCount,
    [property: JsonPropertyName("max_ml_probability")] double MaxMlProbability,
    [property: JsonPropertyName("average_ml_probability")] double AverageMlProbability,
    [property: JsonPropertyName("first_ml_warn_at")] DateTimeOffset? FirstMlWarnAt,
    [property: JsonPropertyName("first_ml_block_at")] DateTimeOffset? FirstMlBlockAt,
    [property: JsonPropertyName("final_decision_source_counts")] IReadOnlyDictionary<string, int> FinalDecisionSourceCounts,
    [property: JsonPropertyName("heuristic_agreement_count")] int HeuristicAgreementCount,
    [property: JsonPropertyName("heuristic_disagreement_count")] int HeuristicDisagreementCount,
    [property: JsonPropertyName("total_safeworker_ml_decisions")] int TotalSafeworkerMlDecisions,
    [property: JsonPropertyName("safeworker_ml_allow_count")] int SafeworkerMlAllowCount,
    [property: JsonPropertyName("safeworker_ml_warn_count")] int SafeworkerMlWarnCount,
    [property: JsonPropertyName("safeworker_ml_block_count")] int SafeworkerMlBlockCount,
    [property: JsonPropertyName("max_safeworker_ml_probability")] double MaxSafeworkerMlProbability,
    [property: JsonPropertyName("first_safeworker_ml_decision_at")] DateTimeOffset? FirstSafeworkerMlDecisionAt,
    [property: JsonPropertyName("first_safeworker_ml_block_at")] DateTimeOffset? FirstSafeworkerMlBlockAt,
    [property: JsonPropertyName("probability_constant_warning")] bool ProbabilityConstantWarning,
    [property: JsonPropertyName("probability_unique_values")] IReadOnlyList<double> ProbabilityUniqueValues,
    [property: JsonPropertyName("possible_causes")] IReadOnlyList<string> PossibleCauses,
    [property: JsonPropertyName("expected_feature_columns")] IReadOnlyList<string> ExpectedFeatureColumns,
    [property: JsonPropertyName("received_feature_columns")] IReadOnlyList<string> ReceivedFeatureColumns,
    [property: JsonPropertyName("missing_feature_columns")] IReadOnlyList<string> MissingFeatureColumns,
    [property: JsonPropertyName("extra_feature_columns")] IReadOnlyList<string> ExtraFeatureColumns,
    [property: JsonPropertyName("all_expected_features_present")] bool AllExpectedFeaturesPresent,
    [property: JsonPropertyName("prediction_events_found")] int PredictionEventsFound,
    [property: JsonPropertyName("prediction_events_in_scope")] int PredictionEventsInScope,
    [property: JsonPropertyName("prediction_events_out_of_scope")] int PredictionEventsOutOfScope,
    [property: JsonPropertyName("prediction_events_missing_measurement_id")] int PredictionEventsMissingMeasurementId,
    [property: JsonPropertyName("report_scope_start")] DateTimeOffset? ReportScopeStart,
    [property: JsonPropertyName("report_scope_end")] DateTimeOffset? ReportScopeEnd,
    [property: JsonPropertyName("scored_event_code_counts")] IReadOnlyDictionary<string, int> ScoredEventCodeCounts,
    [property: JsonPropertyName("max_probability_by_event_code")] IReadOnlyDictionary<string, double> MaxProbabilityByEventCode,
    [property: JsonPropertyName("ml_decision_counts_by_event_code")] IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> MlDecisionCountsByEventCode,
    [property: JsonPropertyName("safeworker_scored_event_code_counts")] IReadOnlyDictionary<string, int> SafeworkerScoredEventCodeCounts,
    [property: JsonPropertyName("test_directory_scored_event_code_counts")] IReadOnlyDictionary<string, int> TestDirectoryScoredEventCodeCounts,
    [property: JsonPropertyName("file_related_ml_decisions")] int FileRelatedMlDecisions,
    [property: JsonPropertyName("file_related_max_probability")] double FileRelatedMaxProbability,
    [property: JsonPropertyName("registry_related_ml_decisions")] int RegistryRelatedMlDecisions,
    [property: JsonPropertyName("registry_related_max_probability")] double RegistryRelatedMaxProbability,
    [property: JsonPropertyName("latest_decisions")] IReadOnlyList<SilradMlDecisionTrace> LatestDecisions)
{
    public static SilradMlDecisionReport FromDecisions(
        IReadOnlyList<DecisionEntry> decisions,
        MeasurementMetadata metadata,
        AgentOptions options)
    {
        var reportScopeStart = metadata.StartedAt?.ToUniversalTime();
        var reportScopeEnd = (metadata.FinishedAt ?? DateTimeOffset.UtcNow).ToUniversalTime().AddSeconds(30);
        var predictionEvents = decisions
            .Where(decision => decision.IsSilradPredictionEvent)
            .ToList();
        var predictionEventsInScope = predictionEvents
            .Where(decision => BelongsToReportScope(decision, metadata))
            .ToList();
        var fallbackSilradDecisions = decisions
            .Where(IsSilradDecision)
            .Where(decision => BelongsToReportScope(decision, metadata))
            .OrderBy(decision => decision.Timestamp ?? DateTimeOffset.MinValue)
            .ToList();
        var silradDecisions = (predictionEventsInScope.Count > 0 ? predictionEventsInScope : fallbackSilradDecisions)
            .OrderBy(decision => decision.Timestamp ?? DateTimeOffset.MinValue)
            .ToList();
        var probabilities = silradDecisions
            .Where(decision => decision.MlProbability.HasValue || decision.Probability.HasValue)
            .Select(decision => Math.Round(decision.MlProbability ?? decision.Probability!.Value, 6))
            .ToList();
        var uniqueProbabilities = probabilities.Distinct().OrderBy(value => value).ToList();
        var safeworkerDecisions = silradDecisions.Where(IsSafeworkerDecision).ToList();
        var safeworkerProbabilities = safeworkerDecisions
            .Where(decision => decision.MlProbability.HasValue || decision.Probability.HasValue)
            .Select(decision => decision.MlProbability ?? decision.Probability!.Value)
            .ToList();
        var expectedColumns = silradDecisions
            .Select(decision => decision.ExpectedFeatureColumns)
            .FirstOrDefault(columns => columns is { Count: > 0 })
            ?? [];
        var receivedColumns = silradDecisions
            .Select(decision => decision.ReceivedFeatureColumns)
            .FirstOrDefault(columns => columns is { Count: > 0 })
            ?? silradDecisions
                .Select(decision => decision.Features?.Keys.ToList())
                .FirstOrDefault(columns => columns is { Count: > 0 })
            ?? [];
        var missingColumns = expectedColumns.Except(receivedColumns, StringComparer.Ordinal).OrderBy(value => value).ToList();
        var extraColumns = receivedColumns.Except(expectedColumns, StringComparer.Ordinal).OrderBy(value => value).ToList();
        var probabilityConstantWarning = probabilities.Count > 1 && uniqueProbabilities.Count == 1;
        var fileRelatedDecisions = silradDecisions.Where(decision => IsFileRelatedEventCode(decision.EventCode)).ToList();
        var registryRelatedDecisions = silradDecisions.Where(decision => IsRegistryRelatedEventCode(decision.EventCode)).ToList();
        var featureCount = silradDecisions
            .Select(decision => decision.FeatureCount)
            .FirstOrDefault(value => value.HasValue)
            ?? FeatureCountFromLatestDecision(silradDecisions)
            ?? 0;
        var modelScorer = silradDecisions.Any(decision =>
            string.Equals(decision.ModelScorer, "REST", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision.Source, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase))
            ? "REST"
            : "Mock";
        var restApiStatus = modelScorer == "REST"
            ? "available"
            : "degraded";

        return new SilradMlDecisionReport(
            metadata.MeasurementId,
            DateTimeOffset.UtcNow,
            metadata.ActiveProfile,
            "SILRAD Sysmon ML model",
            "SILRAD dataset",
            modelScorer,
            options.Model.RestEndpoint,
            featureCount,
            options.SilradModel.DecisionMode,
            options.SilradModel.WarnThreshold,
            options.SilradModel.BlockThreshold,
            restApiStatus,
            silradDecisions.Count > 0 && silradDecisions.All(decision => decision.SilradModelLoaded != false),
            silradDecisions.Any(decision => decision.SilradUsingMockModel == true)
                || string.Equals(modelScorer, "Mock", StringComparison.OrdinalIgnoreCase),
            silradDecisions.Count,
            silradDecisions.Count(decision => IsMlDecision(decision, "allow")),
            silradDecisions.Count(decision => IsMlDecision(decision, "warn")),
            silradDecisions.Count(decision => IsMlDecision(decision, "block")),
            probabilities.Count == 0 ? 0 : probabilities.Max(),
            probabilities.Count == 0 ? 0 : probabilities.Average(),
            silradDecisions
                .Where(decision => IsMlDecision(decision, "warn"))
                .Select(decision => decision.Timestamp)
                .FirstOrDefault(timestamp => timestamp.HasValue),
            silradDecisions
                .Where(decision => IsMlDecision(decision, "block"))
                .Select(decision => decision.Timestamp)
                .FirstOrDefault(timestamp => timestamp.HasValue),
            silradDecisions
                .GroupBy(decision => NormalizeSource(decision.FinalDecisionSource ?? decision.DecisionSource ?? "UNKNOWN"))
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal),
            silradDecisions.Count(decision => decision.MlVsHeuristicAgreement == true || decision.DecisionAgreement == true),
            silradDecisions.Count(decision => decision.MlVsHeuristicAgreement == false || decision.DecisionAgreement == false),
            safeworkerDecisions.Count,
            safeworkerDecisions.Count(decision => IsMlDecision(decision, "allow")),
            safeworkerDecisions.Count(decision => IsMlDecision(decision, "warn")),
            safeworkerDecisions.Count(decision => IsMlDecision(decision, "block")),
            safeworkerProbabilities.Count == 0 ? 0 : safeworkerProbabilities.Max(),
            safeworkerDecisions.Select(decision => decision.Timestamp).FirstOrDefault(timestamp => timestamp.HasValue),
            safeworkerDecisions
                .Where(decision => IsMlDecision(decision, "block"))
                .Select(decision => decision.Timestamp)
                .FirstOrDefault(timestamp => timestamp.HasValue),
            probabilityConstantWarning,
            uniqueProbabilities,
            probabilityConstantWarning
                ?
                [
                    "mock scorer fallback",
                    "insufficient feature variance",
                    "only process creation events scored",
                    "feature mapping mismatch"
                ]
                : [],
            expectedColumns,
            receivedColumns,
            missingColumns,
            extraColumns,
            missingColumns.Count == 0,
            predictionEvents.Count,
            predictionEventsInScope.Count,
            predictionEvents.Count - predictionEventsInScope.Count,
            predictionEvents.Count(decision => string.IsNullOrWhiteSpace(decision.MeasurementId)),
            reportScopeStart,
            reportScopeEnd,
            CountByCode(silradDecisions.Select(decision => decision.EventCode)),
            MaxProbabilityByCode(silradDecisions),
            DecisionCountsByCode(silradDecisions),
            CountByCode(safeworkerDecisions.Select(decision => decision.EventCode)),
            CountByCode(silradDecisions.Where(decision => MeasurementPath.ContainsTarget(decision.TargetObject, options.TargetDirectory)).Select(decision => decision.EventCode)),
            fileRelatedDecisions.Count,
            MaxProbability(fileRelatedDecisions),
            registryRelatedDecisions.Count,
            MaxProbability(registryRelatedDecisions),
            silradDecisions
                .OrderByDescending(decision => decision.Timestamp ?? DateTimeOffset.MinValue)
                .Take(25)
                .Select(decision => SilradMlDecisionTrace.FromDecision(decision, options.TargetDirectory))
                .ToList());
    }

    private static IReadOnlyDictionary<string, int> CountByCode(IEnumerable<int?> codes)
    {
        return codes
            .Where(code => code.HasValue)
            .GroupBy(code => code!.Value)
            .OrderBy(group => group.Key)
            .ToDictionary(group => group.Key.ToString(CultureInfo.InvariantCulture), group => group.Count(), StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, double> MaxProbabilityByCode(IEnumerable<DecisionEntry> decisions)
    {
        return decisions
            .Where(decision => decision.EventCode.HasValue && (decision.MlProbability.HasValue || decision.Probability.HasValue))
            .GroupBy(decision => decision.EventCode!.Value)
            .OrderBy(group => group.Key)
            .ToDictionary(
                group => group.Key.ToString(CultureInfo.InvariantCulture),
                group => group.Max(decision => decision.MlProbability ?? decision.Probability ?? 0),
                StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> DecisionCountsByCode(IEnumerable<DecisionEntry> decisions)
    {
        return decisions
            .Where(decision => decision.EventCode.HasValue)
            .GroupBy(decision => decision.EventCode!.Value)
            .OrderBy(group => group.Key)
            .ToDictionary(
                group => group.Key.ToString(CultureInfo.InvariantCulture),
                group => (IReadOnlyDictionary<string, int>)group
                    .GroupBy(decision => decision.MlDecision ?? decision.Decision ?? "unknown", StringComparer.OrdinalIgnoreCase)
                    .OrderBy(decisionGroup => decisionGroup.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(decisionGroup => decisionGroup.Key, decisionGroup => decisionGroup.Count(), StringComparer.OrdinalIgnoreCase),
                StringComparer.Ordinal);
    }

    private static double MaxProbability(IEnumerable<DecisionEntry> decisions)
    {
        var values = decisions
            .Where(decision => decision.MlProbability.HasValue || decision.Probability.HasValue)
            .Select(decision => decision.MlProbability ?? decision.Probability!.Value)
            .ToList();
        return values.Count == 0 ? 0 : values.Max();
    }

    private static bool IsFileRelatedEventCode(int? eventCode)
    {
        return eventCode is 2 or 11 or 15 or 23 or 25 or 26;
    }

    private static bool IsRegistryRelatedEventCode(int? eventCode)
    {
        return eventCode is 12 or 13 or 14;
    }


    private static bool IsSilradDecision(DecisionEntry decision)
    {
        return string.Equals(decision.Source, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision.Source, "MOCK_SCORER", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision.MlDecisionSource, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision.MlDecisionSource, "MOCK_SCORER", StringComparison.OrdinalIgnoreCase);
    }

    private static bool BelongsToReportScope(DecisionEntry decision, MeasurementMetadata metadata)
    {
        if (!string.IsNullOrWhiteSpace(decision.MeasurementId))
        {
            return string.Equals(decision.MeasurementId, metadata.MeasurementId, StringComparison.OrdinalIgnoreCase);
        }

        if (!decision.Timestamp.HasValue || !metadata.StartedAt.HasValue)
        {
            return true;
        }

        var lowerBound = metadata.StartedAt.Value.ToUniversalTime();
        var upperBound = (metadata.FinishedAt ?? DateTimeOffset.UtcNow).ToUniversalTime().AddSeconds(30);
        var value = decision.Timestamp.Value.ToUniversalTime();
        return value >= lowerBound && value <= upperBound;
    }

    private static bool IsMlDecision(DecisionEntry decision, string expected)
    {
        return string.Equals(decision.MlDecision ?? decision.Decision, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSource(string source)
    {
        return string.IsNullOrWhiteSpace(source)
            ? "UNKNOWN"
            : source.Trim();
    }

    private static bool IsSafeworkerDecision(DecisionEntry decision)
    {
        return ContainsSafeworker(decision.Image)
            || ContainsSafeworker(decision.CommandLine)
            || ContainsSafeworker(decision.ParentImage)
            || ContainsSafeworker(decision.ParentCommandLine)
            || ContainsSafeworker(decision.ProcessName)
            || ContainsSafeworker(decision.ParentProcessName);
    }

    private static bool ContainsSafeworker(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains("RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase);
    }

    private static int? FeatureCountFromLatestDecision(IReadOnlyList<DecisionEntry> decisions)
    {
        var featureCount = decisions
            .Select(decision => decision.Features?.Count)
            .FirstOrDefault(value => value.HasValue && value.Value > 0);
        return featureCount is > 0 ? featureCount : null;
    }
}

public sealed record SilradMlDecisionTrace(
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp,
    [property: JsonPropertyName("event_code")] int? EventCode,
    [property: JsonPropertyName("image")] string? Image,
    [property: JsonPropertyName("process_id")] int? ProcessId,
    [property: JsonPropertyName("process_guid")] string? ProcessGuid,
    [property: JsonPropertyName("is_safeworker_event")] bool IsSafeworkerEvent,
    [property: JsonPropertyName("process_name")] string? ProcessName,
    [property: JsonPropertyName("parent_process_name")] string? ParentProcessName,
    [property: JsonPropertyName("image_contains_safeworker")] bool ImageContainsSafeworker,
    [property: JsonPropertyName("commandline_contains_safeworker")] bool CommandLineContainsSafeworker,
    [property: JsonPropertyName("target_object_under_test_directory")] bool TargetObjectUnderTestDirectory,
    [property: JsonPropertyName("target_object_path")] string? TargetObjectPath,
    [property: JsonPropertyName("ml_probability")] double? MlProbability,
    [property: JsonPropertyName("ml_decision")] string? MlDecision,
    [property: JsonPropertyName("warn_threshold")] double? WarnThreshold,
    [property: JsonPropertyName("block_threshold")] double? BlockThreshold,
    [property: JsonPropertyName("heuristic_baseline_decision")] string? HeuristicBaselineDecision,
    [property: JsonPropertyName("final_decision")] string? FinalDecision,
    [property: JsonPropertyName("final_decision_source")] string? FinalDecisionSource,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("feature_summary")] IReadOnlyDictionary<string, object?>? FeatureSummary)
{
    public static SilradMlDecisionTrace FromDecision(DecisionEntry decision, string targetDirectory = @"C:\RansomwareDefenseTest")
    {
        return new SilradMlDecisionTrace(
            decision.Timestamp,
            decision.EventCode,
            decision.Image,
            decision.ProcessId,
            decision.ProcessGuid,
            IsSafeworkerDecision(decision),
            ResolveProcessName(decision),
            ResolveParentProcessName(decision),
            ContainsSafeworker(decision.Image),
            ContainsSafeworker(decision.CommandLine),
            MeasurementPath.ContainsTarget(decision.TargetObject, targetDirectory),
            string.IsNullOrWhiteSpace(decision.TargetObject) ? null : decision.TargetObject,
            decision.MlProbability ?? decision.Probability,
            decision.MlDecision ?? decision.Decision,
            decision.WarnThreshold,
            decision.BlockThreshold ?? decision.Threshold,
            decision.HeuristicBaselineDecision ?? decision.HeuristicDecision,
            decision.FinalDecision ?? decision.Decision,
            decision.FinalDecisionSource ?? decision.DecisionSource,
            decision.MlReason ?? decision.Reason,
            BuildFeatureSummary(decision.Features));
    }

    private static IReadOnlyDictionary<string, object?>? BuildFeatureSummary(IReadOnlyDictionary<string, object?>? features)
    {
        if (features is null || features.Count == 0)
        {
            return null;
        }

        var summary = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var key in new[] { "event.code", "Image", "CommandLine", "ProcessId", "TargetObject" })
        {
            if (features.TryGetValue(key, out var value))
            {
                summary[key] = value;
            }
        }

        summary["feature_count"] = features.Count;
        return summary;
    }

    private static bool IsSafeworkerDecision(DecisionEntry decision)
    {
        return ContainsSafeworker(decision.Image)
            || ContainsSafeworker(decision.CommandLine)
            || ContainsSafeworker(decision.ParentImage)
            || ContainsSafeworker(decision.ParentCommandLine)
            || ContainsSafeworker(decision.ProcessName)
            || ContainsSafeworker(decision.ParentProcessName);
    }

    private static bool ContainsSafeworker(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.Contains("RansomwareDefense.SafeWorker", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveProcessName(DecisionEntry decision)
    {
        return !string.IsNullOrWhiteSpace(decision.ProcessName)
            ? decision.ProcessName
            : FileName(decision.Image);
    }

    private static string? ResolveParentProcessName(DecisionEntry decision)
    {
        return !string.IsNullOrWhiteSpace(decision.ParentProcessName)
            ? decision.ParentProcessName
            : FileName(decision.ParentImage);
    }

    private static string? FileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFileName(path);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

}

public sealed record FileActivityModelComparisonReport(
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("total_file_activity_decisions")] int TotalFileActivityDecisions,
    [property: JsonPropertyName("model_available_count")] int ModelAvailableCount,
    [property: JsonPropertyName("model_unavailable_count")] int ModelUnavailableCount,
    [property: JsonPropertyName("agreement_count")] int AgreementCount,
    [property: JsonPropertyName("disagreement_count")] int DisagreementCount,
    [property: JsonPropertyName("ml_higher_count")] int MlHigherCount,
    [property: JsonPropertyName("heuristic_higher_count")] int HeuristicHigherCount,
    [property: JsonPropertyName("average_ml_probability")] double AverageMlProbability,
    [property: JsonPropertyName("max_ml_probability")] double MaxMlProbability,
    [property: JsonPropertyName("scenario_breakdown")] IReadOnlyList<FileActivityModelScenarioBreakdown> ScenarioBreakdown,
    [property: JsonPropertyName("latest_disagreements")] IReadOnlyList<FileActivityModelDisagreement> LatestDisagreements)
{
    public static FileActivityModelComparisonReport FromDecisions(IReadOnlyList<DecisionEntry> decisions)
    {
        var fileActivityDecisions = decisions
            .Where(decision => IsFileActivitySource(decision.Source))
            .Where(decision => decision.FileActivityModelAvailable.HasValue
                || decision.FileActivityModelProbability.HasValue
                || !string.IsNullOrWhiteSpace(decision.DecisionDisagreementType))
            .ToList();

        var probabilities = fileActivityDecisions
            .Where(decision => decision.FileActivityModelProbability.HasValue)
            .Select(decision => decision.FileActivityModelProbability!.Value)
            .ToList();

        var latestDisagreements = fileActivityDecisions
            .Where(decision => string.Equals(decision.DecisionAgreement?.ToString(), "False", StringComparison.OrdinalIgnoreCase)
                || string.Equals(decision.DecisionDisagreementType, "ml_higher", StringComparison.OrdinalIgnoreCase)
                || string.Equals(decision.DecisionDisagreementType, "heuristic_higher", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(decision => decision.Timestamp ?? DateTimeOffset.MinValue)
            .Take(10)
            .Select(FileActivityModelDisagreement.FromDecision)
            .ToList();

        return new FileActivityModelComparisonReport(
            DateTimeOffset.UtcNow,
            fileActivityDecisions.Count,
            fileActivityDecisions.Count(decision => decision.FileActivityModelAvailable == true),
            fileActivityDecisions.Count(decision => decision.FileActivityModelAvailable != true),
            fileActivityDecisions.Count(decision => decision.DecisionAgreement == true),
            fileActivityDecisions.Count(decision => decision.DecisionAgreement == false),
            fileActivityDecisions.Count(decision => string.Equals(decision.DecisionDisagreementType, "ml_higher", StringComparison.OrdinalIgnoreCase)),
            fileActivityDecisions.Count(decision => string.Equals(decision.DecisionDisagreementType, "heuristic_higher", StringComparison.OrdinalIgnoreCase)),
            probabilities.Count == 0 ? 0 : probabilities.Average(),
            probabilities.Count == 0 ? 0 : probabilities.Max(),
            FileActivityModelScenarioBreakdown.FromDecisions(fileActivityDecisions),
            latestDisagreements);
    }

    private static bool IsFileActivitySource(string? source)
    {
        return !string.IsNullOrWhiteSpace(source)
            && (source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "CONTROLLED_ENCRYPTION_FAST_BLOCK", StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record FileActivityModelDisagreement(
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp,
    [property: JsonPropertyName("scenario")] string? Scenario,
    [property: JsonPropertyName("scenario_type")] string? ScenarioType,
    [property: JsonPropertyName("label")] int? Label,
    [property: JsonPropertyName("expected_result")] string? ExpectedResult,
    [property: JsonPropertyName("run_id")] string? RunId,
    [property: JsonPropertyName("heuristic_original_decision")] string? HeuristicOriginalDecision,
    [property: JsonPropertyName("heuristic_final_decision")] string? HeuristicFinalDecision,
    [property: JsonPropertyName("downgrade_applied")] bool? DowngradeApplied,
    [property: JsonPropertyName("downgrade_reason")] string? DowngradeReason,
    [property: JsonPropertyName("heuristic_decision")] string? HeuristicDecision,
    [property: JsonPropertyName("ml_decision")] string? MlDecision,
    [property: JsonPropertyName("ml_probability")] double? MlProbability,
    [property: JsonPropertyName("final_decision")] string FinalDecision,
    [property: JsonPropertyName("total_file_events")] int? TotalFileEvents,
    [property: JsonPropertyName("estimated_write_intensity")] double? EstimatedWriteIntensity,
    [property: JsonPropertyName("file_rename_count")] int? FileRenameCount,
    [property: JsonPropertyName("reason")] string? Reason)
{
    public static FileActivityModelDisagreement FromDecision(DecisionEntry decision)
    {
        return new FileActivityModelDisagreement(
            decision.Timestamp,
            decision.Scenario ?? "unknown",
            decision.ScenarioType ?? "unknown",
            decision.Label,
            decision.ExpectedResult ?? "unknown",
            decision.RunId ?? "unknown",
            decision.HeuristicOriginalDecision,
            decision.HeuristicFinalDecision,
            decision.DowngradeApplied,
            decision.DowngradeReason,
            decision.HeuristicDecision,
            decision.MlDecision,
            decision.FileActivityModelProbability,
            decision.Decision,
            TryGetFeatureInt(decision.Features, "total_events"),
            TryGetFeatureDouble(decision.Features, "estimated_write_intensity"),
            TryGetFeatureInt(decision.Features, "renamed_count"),
            decision.Reason);
    }

    internal static int? TryGetFeatureInt(IReadOnlyDictionary<string, object?>? features, string key)
    {
        if (features is null || !features.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            int number => number,
            long number => checked((int)number),
            double number => (int)number,
            string text when int.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }

    internal static double? TryGetFeatureDouble(IReadOnlyDictionary<string, object?>? features, string key)
    {
        if (features is null || !features.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            int number => number,
            long number => number,
            double number => number,
            string text when double.TryParse(text, out var parsed) => parsed,
            _ => null
        };
    }
}

public sealed record FileActivityModelScenarioBreakdown(
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("scenario_type")] string ScenarioType,
    [property: JsonPropertyName("total_decisions")] int TotalDecisions,
    [property: JsonPropertyName("agreement_count")] int AgreementCount,
    [property: JsonPropertyName("disagreement_count")] int DisagreementCount,
    [property: JsonPropertyName("ml_higher_count")] int MlHigherCount,
    [property: JsonPropertyName("heuristic_higher_count")] int HeuristicHigherCount,
    [property: JsonPropertyName("average_ml_probability")] double AverageMlProbability,
    [property: JsonPropertyName("max_ml_probability")] double MaxMlProbability,
    [property: JsonPropertyName("heuristic_block_count")] int HeuristicBlockCount,
    [property: JsonPropertyName("ml_block_count")] int MlBlockCount,
    [property: JsonPropertyName("final_block_count")] int FinalBlockCount)
{
    public static IReadOnlyList<FileActivityModelScenarioBreakdown> FromDecisions(
        IReadOnlyList<DecisionEntry> decisions)
    {
        return decisions
            .GroupBy(decision => new
            {
                Scenario = string.IsNullOrWhiteSpace(decision.Scenario) ? "unknown" : decision.Scenario!,
                ScenarioType = string.IsNullOrWhiteSpace(decision.ScenarioType) ? "unknown" : decision.ScenarioType!
            })
            .Select(group =>
            {
                var probabilities = group
                    .Where(decision => decision.FileActivityModelProbability.HasValue)
                    .Select(decision => decision.FileActivityModelProbability!.Value)
                    .ToList();

                return new FileActivityModelScenarioBreakdown(
                    group.Key.Scenario,
                    group.Key.ScenarioType,
                    group.Count(),
                    group.Count(decision => decision.DecisionAgreement == true),
                    group.Count(decision => decision.DecisionAgreement == false),
                    group.Count(decision => string.Equals(decision.DecisionDisagreementType, "ml_higher", StringComparison.OrdinalIgnoreCase)),
                    group.Count(decision => string.Equals(decision.DecisionDisagreementType, "heuristic_higher", StringComparison.OrdinalIgnoreCase)),
                    probabilities.Count == 0 ? 0 : probabilities.Average(),
                    probabilities.Count == 0 ? 0 : probabilities.Max(),
                    group.Count(decision => string.Equals(decision.HeuristicOriginalDecision ?? decision.HeuristicDecision, "block", StringComparison.OrdinalIgnoreCase)),
                    group.Count(decision => string.Equals(decision.MlDecision, "block", StringComparison.OrdinalIgnoreCase)),
                    group.Count(decision => string.Equals(decision.Decision, "block", StringComparison.OrdinalIgnoreCase)));
            })
            .OrderBy(breakdown => breakdown.Scenario, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public sealed record SuspiciousProcessSummary(
    [property: JsonPropertyName("image")] string Image,
    [property: JsonPropertyName("process_id")] int? ProcessId,
    [property: JsonPropertyName("decision_count")] int DecisionCount,
    [property: JsonPropertyName("block_count")] int BlockCount,
    [property: JsonPropertyName("max_probability")] double MaxProbability,
    [property: JsonPropertyName("last_decision")] string LastDecision,
    [property: JsonPropertyName("last_seen")] DateTimeOffset? LastSeen);

public sealed record DetailedDecisionEvent(
    [property: JsonPropertyName("timestamp")] DateTimeOffset? Timestamp,
    [property: JsonPropertyName("source")] string? Source,
    [property: JsonPropertyName("decision")] string Decision,
    [property: JsonPropertyName("ransomware_probability")] double? RansomwareProbability,
    [property: JsonPropertyName("risk_score")] double? RiskScore,
    [property: JsonPropertyName("threshold")] double? Threshold,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("action")] string? Action,
    [property: JsonPropertyName("image")] string? Image,
    [property: JsonPropertyName("processId")] int? ProcessId,
    [property: JsonPropertyName("eventCode")] int? EventCode,
    [property: JsonPropertyName("eventType")] string? EventType,
    [property: JsonPropertyName("features")] IReadOnlyDictionary<string, object?>? Features,
    [property: JsonPropertyName("attribution")] ProcessAttributionResult? Attribution,
    [property: JsonPropertyName("file_activity_model_available")] bool? FileActivityModelAvailable,
    [property: JsonPropertyName("file_activity_model_probability")] double? FileActivityModelProbability,
    [property: JsonPropertyName("file_activity_model_decision")] string? FileActivityModelDecision,
    [property: JsonPropertyName("file_activity_model_threshold")] double? FileActivityModelThreshold,
    [property: JsonPropertyName("file_activity_model_reporting_only")] bool? FileActivityModelReportingOnly,
    [property: JsonPropertyName("file_activity_model_endpoint")] string? FileActivityModelEndpoint,
    [property: JsonPropertyName("file_activity_model_error")] string? FileActivityModelError,
    [property: JsonPropertyName("heuristic_decision")] string? HeuristicDecision,
    [property: JsonPropertyName("heuristic_original_decision")] string? HeuristicOriginalDecision,
    [property: JsonPropertyName("heuristic_final_decision")] string? HeuristicFinalDecision,
    [property: JsonPropertyName("ml_decision")] string? MlDecision,
    [property: JsonPropertyName("decision_agreement")] bool? DecisionAgreement,
    [property: JsonPropertyName("decision_disagreement_type")] string? DecisionDisagreementType,
    [property: JsonPropertyName("downgrade_applied")] bool? DowngradeApplied,
    [property: JsonPropertyName("downgrade_reason")] string? DowngradeReason,
    [property: JsonPropertyName("heuristic_category")] string? HeuristicCategory,
    [property: JsonPropertyName("decision_source")] string? DecisionSource)
{
    public static DetailedDecisionEvent FromDecision(DecisionEntry decision)
    {
        return new DetailedDecisionEvent(
            decision.Timestamp,
            decision.Source,
            decision.Decision,
            decision.Probability,
            decision.RiskScore,
            decision.Threshold,
            decision.Reason,
            decision.Action,
            decision.Image,
            decision.ProcessId,
            decision.EventCode,
            decision.EventType,
            decision.Features,
            decision.Attribution,
            decision.FileActivityModelAvailable,
            decision.FileActivityModelProbability,
            decision.FileActivityModelDecision,
            decision.FileActivityModelThreshold,
            decision.FileActivityModelReportingOnly,
            decision.FileActivityModelEndpoint,
            decision.FileActivityModelError,
            decision.HeuristicDecision,
            decision.HeuristicOriginalDecision,
            decision.HeuristicFinalDecision,
            decision.MlDecision,
            decision.DecisionAgreement,
            decision.DecisionDisagreementType,
            decision.DowngradeApplied,
            decision.DowngradeReason,
            decision.HeuristicCategory,
            decision.DecisionSource ?? decision.Source);
    }
}

public readonly record struct ScenarioStartEntry(
    string Scenario,
    string RunId,
    DateTimeOffset StartedAt,
    string? TargetDirectory,
    string? MeasurementId,
    int? SimulatorProcessId = null);

public readonly record struct ScenarioEndEntry(
    string Scenario,
    string RunId,
    DateTimeOffset FinishedAt,
    string? SummaryPath,
    string? MeasurementId);

public sealed record ScenarioRunEntry(
    string Scenario,
    string RunId,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string? TargetDirectory,
    string? SummaryPath,
    string? SourceRunFile,
    int? WorkerProcessId,
    string? WorkerProcessName,
    bool? WorkerWasTerminated,
    string? MeasurementId,
    int? SimulatorProcessId = null,
    string? SimulatorGuid = null,
    string? WorkerGuid = null)
{
    internal static bool IsImage(string? image, string name)
    {
        var file = Path.GetFileName(image?.Replace('\\', '/'));
        return string.Equals(file, name + ".exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(file, name, StringComparison.OrdinalIgnoreCase);
    }

    public bool Matches(DecisionEntry decision)
    {
        if (decision.Timestamp is not { } timestamp) return false;
        if (!string.IsNullOrWhiteSpace(decision.RunId))
            return decision.RunId == RunId && timestamp >= StartedAt && timestamp <= FinishedAt.AddSeconds(30);
        var candidate = decision.Attribution is { HasCandidate: true } ? decision.Attribution.BestCandidate : null;
        var pid = decision.ProcessId ?? candidate?.ProcessId;
        var image = decision.ProcessId.HasValue ? decision.Image ?? decision.ProcessName : candidate?.ImagePath ?? candidate?.ProcessName;
        if (!(pid > 0)) return false;
        var worker = pid == WorkerProcessId && IsImage(image, "RansomwareDefense.SafeWorker");
        if (!worker && !(pid == SimulatorProcessId && IsImage(image, "RansomwareDefense.SafeSimulator"))) return false;
        var guid = worker ? WorkerGuid : SimulatorGuid;
        if (!string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(decision.ProcessGuid))
            return string.Equals(guid, decision.ProcessGuid, StringComparison.OrdinalIgnoreCase);
        return timestamp >= StartedAt && timestamp <= FinishedAt.AddSeconds(5);
    }

    public bool Matches(ResponseActionRecord action) =>
        WorkerProcessId > 0 && action.TargetProcessId == WorkerProcessId
        && IsImage(action.TargetProcessName ?? action.TargetProcessPath, "RansomwareDefense.SafeWorker")
        && action.Timestamp >= StartedAt && action.Timestamp <= FinishedAt.AddSeconds(5);
}

public readonly record struct ScenarioSummaryInfo(
    int? WorkerProcessId,
    string? WorkerProcessName,
    bool? WorkerWasTerminated,
    string? MeasurementId)
{
    public static ScenarioSummaryInfo Empty { get; } = new(null, null, null, null);
}

public sealed record TestEvaluationReport(
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("measurement_name")] string MeasurementName,
    [property: JsonPropertyName("measurement_type")] string MeasurementType,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("total_scenarios")] int TotalScenarios,
    [property: JsonPropertyName("passed_scenarios")] int PassedScenarios,
    [property: JsonPropertyName("partial_scenarios")] int PartialScenarios,
    [property: JsonPropertyName("failed_scenarios")] int FailedScenarios,
    [property: JsonPropertyName("scenario_results")] IReadOnlyList<ScenarioEvaluationResult> ScenarioResults)
{
    [JsonPropertyName("inconclusive_scenarios")]
    public int InconclusiveScenarios => ScenarioResults.Count(row => row.EvaluationStatus == "inconclusive");
    public static TestEvaluationReport Empty()
    {
        return new TestEvaluationReport(
            DateTimeOffset.UtcNow,
            $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_unknown_metadata_fallback",
            "unknown metadata fallback",
            "Metadata fallback",
            "unknown",
            true,
            0,
            0,
            0,
            0,
            []);
    }

    public static TestEvaluationReport FromRuns(
        IReadOnlyList<ScenarioRunEntry> runs,
        IReadOnlyList<DecisionEntry> decisions,
        IReadOnlyList<ResponseActionRecord> responseActions,
        MeasurementMetadata metadata)
    {
        var results = runs
            .Select(run => ScenarioEvaluationResult.FromRun(
                run,
                DecisionsForRun(run, decisions),
                ResponseActionsForRun(run, responseActions),
                metadata.MeasurementId))
            .ToList();

        return new TestEvaluationReport(
            DateTimeOffset.UtcNow,
            metadata.MeasurementId,
            metadata.MeasurementName,
            metadata.MeasurementType,
            metadata.ActiveProfile,
            metadata.DryRun,
            results.Count,
            results.Count(result => string.Equals(result.EvaluationStatus, "passed", StringComparison.OrdinalIgnoreCase)),
            results.Count(result => string.Equals(result.EvaluationStatus, "partial_pass", StringComparison.OrdinalIgnoreCase)),
            results.Count(result => string.Equals(result.EvaluationStatus, "failed", StringComparison.OrdinalIgnoreCase)),
            results);
    }

    private static IReadOnlyList<ResponseActionRecord> ResponseActionsForRun(
        ScenarioRunEntry run,
        IReadOnlyList<ResponseActionRecord> responseActions)
    {
        return responseActions
            .Where(run.Matches)
            .ToList();
    }

    private static IReadOnlyList<DecisionEntry> DecisionsForRun(
        ScenarioRunEntry run,
        IReadOnlyList<DecisionEntry> decisions)
    {
        return decisions
            .Where(run.Matches)
            .ToList();
    }
}

public sealed record ScenarioEvaluationResult(
    [property: JsonPropertyName("measurement_id")] string MeasurementId,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("finished_at")] DateTimeOffset FinishedAt,
    [property: JsonPropertyName("source_run_file")] string? SourceRunFile,
    [property: JsonPropertyName("total_decisions")] int TotalDecisions,
    [property: JsonPropertyName("allow_count")] int AllowCount,
    [property: JsonPropertyName("warn_count")] int WarnCount,
    [property: JsonPropertyName("block_count")] int BlockCount,
    [property: JsonPropertyName("detection_count")] int DetectionCount,
    [property: JsonPropertyName("detection_rate")] double? DetectionRate,
    [property: JsonPropertyName("block_rate")] double? BlockRate,
    [property: JsonPropertyName("allow_rate")] double? AllowRate,
    [property: JsonPropertyName("max_probability")] double? MaxProbability,
    [property: JsonPropertyName("average_probability")] double? AverageProbability,
    [property: JsonPropertyName("blocked_events")] IReadOnlyList<DetailedDecisionEvent> BlockedEvents,
    [property: JsonPropertyName("expected_result")] string ExpectedResult,
    [property: JsonPropertyName("evaluation_status")] string EvaluationStatus,
    [property: JsonPropertyName("evaluation_reason")] string EvaluationReason,
    [property: JsonPropertyName("test_passed")] bool TestPassed,
    [property: JsonPropertyName("worker_process_id")] int? WorkerProcessId,
    [property: JsonPropertyName("worker_process_name")] string? WorkerProcessName,
    [property: JsonPropertyName("worker_was_terminated")] bool? WorkerWasTerminated,
    [property: JsonPropertyName("successful_test_terminations")] int SuccessfulTestTerminations)
{
    public static ScenarioEvaluationResult FromRun(
        ScenarioRunEntry run,
        IReadOnlyList<DecisionEntry> decisions,
        IReadOnlyList<ResponseActionRecord> responseActions,
        string measurementId)
    {
        var probabilities = decisions
            .Where(decision => decision.Probability.HasValue)
            .Select(decision => decision.Probability!.Value)
            .ToList();
        var allowCount = decisions.Count(decision => IsDecision(decision, "allow"));
        var warnCount = decisions.Count(decision => IsDecision(decision, "warn"));
        var blockCount = decisions.Count(decision => IsDecision(decision, "block"));
        var totalDecisions = decisions.Count;
        var detectionCount = warnCount + blockCount;
        var detectionRate = Rate(detectionCount, totalDecisions);
        var blockRate = Rate(blockCount, totalDecisions);
        var allowRate = Rate(allowCount, totalDecisions);
        var expectedResult = ExpectedResultFor(run.Scenario);
        var successfulTestTerminations = responseActions.Count(IsSuccessfulTestTermination);
        var blockedEvents = decisions
            .Where(decision => IsDecision(decision, "block"))
            .Select(DetailedDecisionEvent.FromDecision)
            .Select(blockedEvent => ApplyControlledTerminationAction(
                blockedEvent,
                expectedResult,
                successfulTestTerminations))
            .ToList();
        var evaluation = EvaluateScenario(
            run.Scenario,
            expectedResult,
            totalDecisions,
            allowCount,
            warnCount,
            blockCount,
            detectionRate,
            blockRate,
            allowRate,
            successfulTestTerminations);

        return new ScenarioEvaluationResult(
            measurementId,
            run.Scenario,
            run.RunId,
            run.StartedAt,
            run.FinishedAt,
            run.SourceRunFile,
            totalDecisions,
            allowCount,
            warnCount,
            blockCount,
            detectionCount,
            totalDecisions == 0 ? null : detectionRate,
            totalDecisions == 0 ? null : blockRate,
            totalDecisions == 0 ? null : allowRate,
            probabilities.Count == 0 ? null : probabilities.Max(),
            probabilities.Count == 0 ? null : probabilities.Average(),
            blockedEvents,
            expectedResult,
            evaluation.Status,
            evaluation.Reason,
            string.Equals(evaluation.Status, "passed", StringComparison.OrdinalIgnoreCase),
            run.WorkerProcessId,
            run.WorkerProcessName,
            run.WorkerWasTerminated,
            successfulTestTerminations);
    }

    private static string ExpectedResultFor(string scenario)
    {
        return scenario switch
        {
            "benign-small" => "allow",
            "benign-editor" => "allow",
            "benign-backup" => "allow_or_warn",
            "benign-document-editing" => "allow",
            "benign-photo-import" => "allow_or_warn",
            "benign-project-build" => "allow_or_warn",
            "benign-package-restore" => "allow_or_warn",
            "benign-log-rotation" => "allow_or_warn",
            "benign-backup-large" => "allow_or_warn",
            "suspicious-mass-write" => "warn_or_block",
            "suspicious-rename" => "warn_or_block",
            "controlled-real-encryption" => "warn_or_block",
            "controlled-termination-demo" => "controlled_termination",
            "advanced-ransomware-like" => "process_window_warn_or_block",
            "controlled-ransomware-like-advanced" => "process_window_warn_or_block",
            _ => "unknown"
        };
    }

    private static ScenarioEvaluation EvaluateScenario(
        string scenario,
        string expectedResult,
        int totalDecisions,
        int allowCount,
        int warnCount,
        int blockCount,
        double detectionRate,
        double blockRate,
        double allowRate,
        int successfulTestTerminations)
    {
        if (totalDecisions == 0 && successfulTestTerminations == 0)
            return new("inconclusive", "No decisions were recorded; detection cannot be evaluated from missing telemetry.");
        if (string.Equals(scenario, "controlled-real-encryption", StringComparison.OrdinalIgnoreCase))
        {
            if (blockCount == 0 || detectionRate < 0.25)
            {
                return new("failed", "Controlled real encryption did not produce enough warn/block decisions.");
            }

            if (blockCount >= 1 && detectionRate >= 0.60 && allowRate <= 0.40)
            {
                return new("passed", "Controlled real encryption was detected consistently.");
            }

            return new("partial_pass", "Controlled real encryption produced block decisions, but most encryption windows were allowed.");
        }

        if (string.Equals(scenario, "controlled-real-encryption-prevention", StringComparison.OrdinalIgnoreCase))
        {
            if (successfulTestTerminations >= 1 && blockCount >= 1)
            {
                return new("passed", "Controlled encryption worker was blocked and terminated.");
            }

            if (blockCount >= 1)
            {
                return new("partial_pass", "Block decision occurred, but prevention was not fully confirmed.");
            }

            return new("failed", "No block decision or controlled termination was observed.");
        }

        if (string.Equals(scenario, "suspicious-mass-write", StringComparison.OrdinalIgnoreCase))
        {
            return detectionRate >= 0.60
                ? new("passed", "Suspicious mass-write activity was detected in most decision windows.")
                : detectionRate >= 0.25
                    ? new("partial_pass", "Suspicious mass-write activity was detected, but coverage was weak.")
                    : new("failed", "Suspicious mass-write activity was mostly allowed.");
        }

        if (string.Equals(scenario, "suspicious-rename", StringComparison.OrdinalIgnoreCase))
        {
            if (blockCount >= 1 && detectionRate >= 0.50)
            {
                return new("passed", "Suspicious rename activity produced block decisions with sufficient coverage.");
            }

            if (blockCount >= 1 || detectionRate >= 0.30)
            {
                return new("partial_pass", "Suspicious rename activity was detected, but coverage was weak.");
            }

            return new("failed", "Suspicious rename activity was mostly allowed.");
        }

        if (string.Equals(expectedResult, "allow", StringComparison.OrdinalIgnoreCase))
        {
            if (blockCount > 0)
            {
                return new("failed", "Benign allow scenario produced block decisions.");
            }

            return warnCount > 0
                ? new("partial_pass", "Benign allow scenario produced warnings but no blocks.")
                : new("passed", "Benign allow scenario stayed fully allowed.");
        }

        if (string.Equals(expectedResult, "allow_or_warn", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(scenario, "benign-project-build", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scenario, "benign-package-restore", StringComparison.OrdinalIgnoreCase))
            {
                if (blockCount == 0)
                {
                    return new("passed", "Benign build/package activity produced no block decisions.");
                }

                if (blockCount == 1 && detectionRate <= 0.25 && blockRate <= 0.25)
                {
                    return new("partial_pass", "Benign build/package activity produced one low-rate block decision.");
                }

                return new("failed", "Benign build/package activity produced too many block decisions.");
            }

            return blockCount == 0
                ? new("passed", "Benign allow_or_warn scenario produced no block decisions.")
                : new("failed", "Benign allow_or_warn scenario produced block decisions.");
        }

        if (string.Equals(expectedResult, "controlled_termination", StringComparison.OrdinalIgnoreCase))
        {
            if (successfulTestTerminations >= 1)
                return new("passed", "The response log confirms SafeWorker termination.");
            return blockCount > 0
                ? new("partial_pass", "Block decision recorded without confirmed SafeWorker termination.")
                : new("failed", "No block or confirmed termination was recorded.");
        }

        if (string.Equals(expectedResult, "process_window_warn_or_block", StringComparison.OrdinalIgnoreCase))
        {
            if (successfulTestTerminations >= 1)
            {
                return new("passed", "Process/window aggregation produced controlled lab enforcement.");
            }

            if (blockCount > 0 || warnCount > 0)
            {
                return new("partial_pass", "Advanced workload reached event-level warn/block, but controlled lab enforcement was not confirmed.");
            }

            return new("failed", "Advanced workload did not reach event-level warn/block or confirmed process/window enforcement.");
        }

        if (string.Equals(expectedResult, "warn_or_block", StringComparison.OrdinalIgnoreCase))
        {
            return detectionRate >= 0.60
                ? new("passed", "Suspicious activity was detected in most decision windows.")
                : detectionRate >= 0.25
                    ? new("partial_pass", "Suspicious activity was detected, but coverage was weak.")
                    : new("failed", "Suspicious activity was mostly allowed.");
        }

        return totalDecisions == 0
            ? new("failed", "No decisions were recorded for the scenario.")
            : new("failed", "Unknown scenario expectation.");
    }

    private static double Rate(int numerator, int denominator)
    {
        return denominator <= 0
            ? 0
            : Math.Round((double)numerator / denominator, 3);
    }

    private static bool IsDecision(DecisionEntry decision, string expected)
    {
        return string.Equals(decision.Decision, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSuccessfulTestTermination(ResponseActionRecord action)
    {
        return action.AttemptedRealAction && !action.DryRun && action.TerminationAllowed && string.Equals(
            action.RealActionResult,
            "controlled_test_process_terminated",
            StringComparison.OrdinalIgnoreCase);
    }

    private static DetailedDecisionEvent ApplyControlledTerminationAction(
        DetailedDecisionEvent blockedEvent,
        string expectedResult,
        int successfulTestTerminations)
    {
        if (!string.Equals(expectedResult, "controlled_termination", StringComparison.OrdinalIgnoreCase))
        {
            return blockedEvent;
        }

        return blockedEvent with
        {
            Action = successfulTestTerminations >= 1
                ? "ControlledTerminationDemo: SafeWorker test process was terminated by the response engine."
                : "ControlledTerminationDemo: block decision reached, but SafeWorker termination was not completed."
        };
    }
}

public readonly record struct ScenarioEvaluation(string Status, string Reason);
