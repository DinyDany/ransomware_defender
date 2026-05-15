using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Alerts;

namespace RansomwareDefense.Agent.Response;

public sealed class DryRunResponseEngine(
    IOptions<AgentOptions> options,
    ControlledProcessTerminator controlledProcessTerminator,
    ILogger<DryRunResponseEngine> logger) : IResponseEngine
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly AgentOptions _options = options.Value;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task HandleAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        if (!_options.Response.EnableResponseEngine || !IsBlockHighAlert(alert))
        {
            return;
        }

        var termination = await controlledProcessTerminator.TryTerminateAsync(
            alert.Source,
            alert.ProcessId,
            alert.Image,
            cancellationToken);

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
            alert.DecisionDisagreementType);

        await WriteActionAsync(action, cancellationToken);
        logger.LogWarning(
            "Response action recorded for {Source}: {PlannedAction}; real action attempted: {AttemptedRealAction}; result: {RealActionResult}",
            action.Source,
            action.PlannedAction,
            action.AttemptedRealAction,
            action.RealActionResult);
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

    private static string PlannedActionFor(string source)
    {
        return string.Equals(source, "REST_SYSMON", StringComparison.OrdinalIgnoreCase)
            ? "Would isolate or terminate suspicious process in non-DryRun mode"
            : source.Contains("FILE_ACTIVITY", StringComparison.OrdinalIgnoreCase)
                ? "Would stop controlled encryption worker. Would block controlled encryption-like activity."
            : "Would pause or block suspicious file activity in non-DryRun mode";
    }
}
