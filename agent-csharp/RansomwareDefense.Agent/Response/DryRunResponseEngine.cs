using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Alerts;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Response;

public sealed class DryRunResponseEngine(
    IOptions<AgentOptions> options,
    ControlledProcessTerminator controlledProcessTerminator,
    ILogger<DryRunResponseEngine> logger,
    ControllerSession? session = null) : IResponseEngine
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly AgentOptions _options = options.Value;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private string? _cachedMeasurementId;
    private DateTimeOffset _measurementIdCheckedAt = DateTimeOffset.MinValue;

    public async Task HandleAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        if (!_options.Response.EnableResponseEngine || !IsBlockHighAlert(alert))
        {
            return;
        }

        if (IsSilradAdvisoryOnly(alert))
        {
            logger.LogInformation(
                "SILRAD ML block was recorded in {DecisionMode} mode; response engine will not enforce it.",
                _options.SilradModel.DecisionMode);
            return;
        }

        await HandleBlockAlertAsync(alert, cancellationToken);
    }

    public Task<ResponseActionRecord?> HandleAggregateBlockAsync(
        AggregateBlockDecision decision,
        CancellationToken cancellationToken)
    {
        var alert = new AlertRecord(
            DateTimeOffset.UtcNow,
            "high",
            decision.DecisionSource,
            "block",
            decision.AggregateScore,
            decision.EventLevelProbability,
            decision.AggregateReason,
            "controlled_test_process_termination",
            decision.ProcessPath,
            decision.ProcessId,
            null,
            "SILRAD process/window aggregate",
            decision.Features,
            DecisionSource: decision.DecisionSource);

        return HandleBlockAlertAsync(alert, cancellationToken);
    }

    private async Task<ResponseActionRecord?> HandleBlockAlertAsync(
        AlertRecord alert,
        CancellationToken cancellationToken)
    {
        var termination = await controlledProcessTerminator.TryTerminateAsync(
            alert.Source,
            alert.ProcessId,
            alert.Image,
            alert.Features,
            cancellationToken);
        if (alert.Source == Detection.SilradProcessEventDetector.Source)
            session?.RecordResponse(termination);

        var action = new ResponseActionRecord(
            DateTimeOffset.UtcNow,
            alert.Source,
            alert.Decision,
            alert.Severity,
            PlannedActionFor(alert.Source),
            DryRun: _options.Response.DryRun || _options.DryRun || !termination.AttemptedRealAction,
            termination.AttemptedRealAction,
            termination.RealActionResult,
            termination.TerminationAllowed,
            termination.TerminationReason,
            termination.TargetProcessId,
            termination.TargetProcessName,
            termination.TargetProcessPath,
            alert.Reason,
            alert.Image,
            alert.ProcessId,
            alert.EventCode,
            alert.EventType,
            alert.RiskScore,
            alert.RansomwareProbability,
            alert.Features,
            alert.Attribution,
            alert.FileActivityModelAvailable,
            alert.FileActivityModelProbability,
            alert.FileActivityModelDecision,
            alert.FileActivityModelThreshold,
            alert.FileActivityModelReportingOnly,
            alert.FileActivityModelEndpoint,
            alert.FileActivityModelError,
            alert.HeuristicDecision,
            alert.MlDecision,
            alert.DecisionAgreement,
            alert.DecisionDisagreementType,
            alert.DecisionSource ?? alert.Source,
            await GetMeasurementIdAsync(cancellationToken),
            FeatureString(alert.Features, "attribution_source"),
            string.Equals(alert.Source, "SILRAD_PROCESS_WINDOW_AGGREGATION", StringComparison.OrdinalIgnoreCase)
                ? "immediate_in_memory"
                : null);

        await WriteActionAsync(action, cancellationToken);
        logger.LogWarning(
            "Response action recorded for {Source}: {PlannedAction}; real action attempted: {AttemptedRealAction}; result: {RealActionResult}",
            action.Source,
            action.PlannedAction,
            action.AttemptedRealAction,
            action.RealActionResult);
        return action;
    }

    private async Task WriteActionAsync(
        ResponseActionRecord action,
        CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(_options.ResponseActionsLogPath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var line = JsonSerializer.Serialize(action, SerializerOptions) + Environment.NewLine;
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

    private static bool IsBlockHighAlert(AlertRecord alert)
    {
        return string.Equals(alert.Decision, "block", StringComparison.OrdinalIgnoreCase)
            && string.Equals(alert.Severity, "high", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSilradAdvisoryOnly(AlertRecord alert)
    {
        if (string.Equals(alert.Source, "SILRAD_PROCESS_WINDOW_AGGREGATION", StringComparison.OrdinalIgnoreCase)
            || string.Equals(alert.DecisionSource, "SILRAD_PROCESS_WINDOW_AGGREGATION", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var isSilrad = string.Equals(alert.Source, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
            || string.Equals(alert.Source, Detection.SilradProcessEventDetector.Source, StringComparison.OrdinalIgnoreCase)
            || string.Equals(alert.DecisionSource, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
            || string.Equals(alert.DecisionSource, "HYBRID", StringComparison.OrdinalIgnoreCase);

        return isSilrad
            && !string.Equals(_options.SilradModel.DecisionMode, "MlEnforced", StringComparison.OrdinalIgnoreCase);
    }

    private string PlannedActionFor(string source)
    {
        if (string.Equals(source, Detection.SilradProcessEventDetector.Source, StringComparison.Ordinal))
            return _options.DryRun || _options.Response.DryRun
                ? "Would stop the identified process after a SILRAD process event model block"
                : "Stop a non-critical isolated lab process after a SILRAD process event model block and identity checks";

        if (string.Equals(source, "SILRAD_PROCESS_WINDOW_AGGREGATION", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(_options.Profile, "IsolatedLabEnforced", StringComparison.OrdinalIgnoreCase))
            {
                return "Terminate non-critical lab process from SILRAD process/window aggregate block";
            }

            return "Controlled test process termination from SILRAD process/window aggregate block";
        }

        if (string.Equals(_options.Profile, "DemoSafe", StringComparison.OrdinalIgnoreCase)
            && (source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "CONTROLLED_ENCRYPTION_FAST_BLOCK", StringComparison.OrdinalIgnoreCase)))
        {
            return "Would stop controlled encryption SafeWorker in ControlledEncryptionDemo profile";
        }

        return string.Equals(source, "SILRAD_ML_MODEL", StringComparison.OrdinalIgnoreCase)
            || string.Equals(source, "REST_SYSMON", StringComparison.OrdinalIgnoreCase)
            ? "Would isolate or terminate suspicious process in non-DryRun mode"
            : source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase)
                || string.Equals(source, "CONTROLLED_ENCRYPTION_FAST_BLOCK", StringComparison.OrdinalIgnoreCase)
                ? "Would stop controlled encryption worker. Would block controlled encryption-like activity."
            : "Would pause or block suspicious file activity in non-DryRun mode";
    }

    private static string? FeatureString(IReadOnlyDictionary<string, object?>? features, string name)
    {
        return features is not null && features.TryGetValue(name, out var value)
            ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
            : null;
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
}
