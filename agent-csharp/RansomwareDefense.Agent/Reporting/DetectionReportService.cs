using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Alerts;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Reporting;

public sealed class DetectionReportService(
    IOptions<AgentOptions> options,
    ILogger<DetectionReportService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly AgentOptions _options = options.Value;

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
        try
        {
            var report = await BuildReportAsync(cancellationToken);
            var testReport = await BuildTestEvaluationReportAsync(cancellationToken);
            var alertReport = await BuildAlertReportAsync(cancellationToken);
            var responseReport = await BuildResponseReportAsync(cancellationToken);
            var comparisonReport = await BuildFileActivityModelComparisonReportAsync(cancellationToken);
            var detectionJson = JsonSerializer.Serialize(report, SerializerOptions);
            var testJson = JsonSerializer.Serialize(testReport, SerializerOptions);
            var alertJson = JsonSerializer.Serialize(alertReport, SerializerOptions);
            var responseJson = JsonSerializer.Serialize(responseReport, SerializerOptions);
            var comparisonJson = JsonSerializer.Serialize(comparisonReport, SerializerOptions);
            await WriteReportFileAsync(_options.DetectionReportPath, detectionJson, cancellationToken);
            await WriteReportFileAsync(_options.TestEvaluationReportPath, testJson, cancellationToken);
            await WriteReportFileAsync(_options.AlertReportPath, alertJson, cancellationToken);
            await WriteReportFileAsync(_options.ResponseReportPath, responseJson, cancellationToken);
            await WriteReportFileAsync(_options.FileActivityModelComparisonReportPath, comparisonJson, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to write detection report.");
        }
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
            ? FilterScenarioRunsToMeasurement(await ReadScenarioRunsAsync(logPath, cancellationToken), metadata)
            : [];
        return FileActivityModelComparisonReport.FromDecisions(ApplyScenarioMetadata(decisions, scenarioRuns));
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
        var scenarioRuns = FilterScenarioRunsToMeasurement(await ReadScenarioRunsAsync(logPath, cancellationToken), metadata);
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

        return decisions;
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

                var action = JsonSerializer.Deserialize<ResponseActionRecord>(line, SerializerOptions);
                if (action is not null)
                {
                    actions.Add(action);
                }
            }
            catch (JsonException)
            {
                // Ignore malformed partial lines while the agent is running.
            }
        }

        return actions;
    }

    private static async Task<List<ScenarioRunEntry>> ReadScenarioRunsAsync(
        string logPath,
        CancellationToken cancellationToken)
    {
        var starts = new Dictionary<string, ScenarioStartEntry>(StringComparer.OrdinalIgnoreCase);
        var ends = new List<ScenarioEndEntry>();
        var logDirectory = Path.GetDirectoryName(Path.GetFullPath(logPath));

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
            .Where(end => starts.ContainsKey(end.RunId))
            .Select(end =>
            {
                var start = starts[end.RunId];
                var summary = ReadScenarioSummary(end.SummaryPath, logDirectory);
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
                    summary.MeasurementId ?? start.MeasurementId ?? end.MeasurementId);
            })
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

    private static ScenarioSummaryInfo ReadScenarioSummary(string? summaryPath, string? logDirectory)
    {
        if (string.IsNullOrWhiteSpace(summaryPath))
        {
            return ScenarioSummaryInfo.Empty;
        }

        var candidates = new List<string> { summaryPath };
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

                var timestamp = decision.Timestamp.Value;
                var run = scenarioRuns
                    .Where(candidate => timestamp >= candidate.StartedAt && timestamp <= candidate.FinishedAt)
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

    private static List<ScenarioRunEntry> FilterScenarioRunsToMeasurement(
        IReadOnlyList<ScenarioRunEntry> runs,
        MeasurementMetadata metadata)
    {
        return runs
            .Where(run => BelongsToMeasurement(run.MeasurementId, run.StartedAt, metadata)
                || BelongsToMeasurement(run.MeasurementId, run.FinishedAt, metadata))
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
                || !string.Equals(eventType, "response_decision", StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("payload", out var payload))
            {
                return false;
            }

            TryGetString(payload, "decision", out var decisionText);
            TryGetString(payload, "source", out var source);
            TryGetString(payload, "image", out var image);
            TryGetString(payload, "reason", out var reason);
            TryGetString(payload, "action", out var action);
            TryGetString(payload, "eventType", out var sysmonEventType);
            TryGetInt(payload, "processId", out var processId);
            TryGetInt(payload, "eventCode", out var eventCode);
            TryGetDouble(payload, "ransomware_probability", out var probability);
            TryGetDouble(payload, "risk_score", out var riskScore);
            TryGetDouble(payload, "threshold", out var threshold);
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
                processId,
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
                null,
                null,
                null,
                null,
                null,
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
            TryGetMeasurementId(root, payload, out var measurementId);
            start = new ScenarioStartEntry(
                scenario!,
                runId!,
                startedAt!.Value,
                targetDirectory,
                measurementId);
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
            && source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase);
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
    int? ProcessId,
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
    string? Scenario,
    string? ScenarioType,
    int? Label,
    string? ExpectedResult,
    string? RunId,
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
    [property: JsonPropertyName("finished_at")] DateTimeOffset? FinishedAt = null)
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
                finishedAt);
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
            && source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase);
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
    [property: JsonPropertyName("heuristic_category")] string? HeuristicCategory)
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
            decision.HeuristicCategory);
    }
}

public readonly record struct ScenarioStartEntry(
    string Scenario,
    string RunId,
    DateTimeOffset StartedAt,
    string? TargetDirectory,
    string? MeasurementId);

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
    string? MeasurementId);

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
    [property: JsonPropertyName("failed_scenarios")] int FailedScenarios,
    [property: JsonPropertyName("scenario_results")] IReadOnlyList<ScenarioEvaluationResult> ScenarioResults)
{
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
            results.Count(result => result.TestPassed),
            results.Count(result => !result.TestPassed),
            results);
    }

    private static IReadOnlyList<ResponseActionRecord> ResponseActionsForRun(
        ScenarioRunEntry run,
        IReadOnlyList<ResponseActionRecord> responseActions)
    {
        return responseActions
            .Where(action =>
                action.Timestamp >= run.StartedAt
                && action.Timestamp <= run.FinishedAt)
            .ToList();
    }

    private static IReadOnlyList<DecisionEntry> DecisionsForRun(
        ScenarioRunEntry run,
        IReadOnlyList<DecisionEntry> decisions)
    {
        return decisions
            .Where(decision =>
                decision.Timestamp.HasValue
                && decision.Timestamp.Value >= run.StartedAt
                && decision.Timestamp.Value <= run.FinishedAt)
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
    [property: JsonPropertyName("max_probability")] double MaxProbability,
    [property: JsonPropertyName("average_probability")] double AverageProbability,
    [property: JsonPropertyName("blocked_events")] IReadOnlyList<DetailedDecisionEvent> BlockedEvents,
    [property: JsonPropertyName("expected_result")] string ExpectedResult,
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

        return new ScenarioEvaluationResult(
            measurementId,
            run.Scenario,
            run.RunId,
            run.StartedAt,
            run.FinishedAt,
            run.SourceRunFile,
            decisions.Count,
            allowCount,
            warnCount,
            blockCount,
            probabilities.Count == 0 ? 0 : probabilities.Max(),
            probabilities.Count == 0 ? 0 : probabilities.Average(),
            blockedEvents,
            expectedResult,
            EvaluateTestPassed(
                expectedResult,
                warnCount,
                blockCount,
                successfulTestTerminations,
                run.WorkerWasTerminated),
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
            _ => "unknown"
        };
    }

    private static bool EvaluateTestPassed(
        string expectedResult,
        int warnCount,
        int blockCount,
        int successfulTestTerminations,
        bool? workerWasTerminated)
    {
        return expectedResult switch
        {
            "allow" => blockCount == 0,
            "allow_or_warn" => blockCount == 0,
            "warn_or_block" => warnCount > 0 || blockCount > 0,
            "controlled_termination" =>
                blockCount > 0
                || successfulTestTerminations >= 1
                || workerWasTerminated == true,
            _ => false
        };
    }

    private static bool IsDecision(DecisionEntry decision, string expected)
    {
        return string.Equals(decision.Decision, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSuccessfulTestTermination(ResponseActionRecord action)
    {
        return string.Equals(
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
