using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Logging;

namespace RansomwareDefense.Agent.Response;

public sealed class ImmediateAggregateEnforcementDispatcher(
    IOptions<AgentOptions> options,
    IResponseEngine responseEngine,
    JsonEventLogger eventLogger) : IAggregateEnforcementDispatcher
{
    private readonly AgentOptions _options = options.Value;
    private readonly object _sync = new();
    private readonly HashSet<string> _attemptedProcessKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _duplicateSuppressedCount;

    public async Task<AggregateEnforcementDispatchResult> DispatchAsync(
        AggregateBlockDecision decision,
        CancellationToken cancellationToken)
    {
        if (!ImmediateEnforcementEnabled())
        {
            return new AggregateEnforcementDispatchResult(false, null, "immediate_enforcement_disabled");
        }

        var processKey = $"{decision.MeasurementId}|{decision.DecisionSource}|{decision.ProcessId}";
        var duplicateSuppressed = false;
        lock (_sync)
        {
            if (!_attemptedProcessKeys.Add(processKey))
            {
                _duplicateSuppressedCount++;
                duplicateSuppressed = true;
            }
        }

        if (duplicateSuppressed)
        {
            var suppressedAt = DateTimeOffset.UtcNow;
            await WriteAuditAsync(
                decision,
                null,
                suppressedAt,
                suppressedAt,
                duplicateSuppressed: true,
                "duplicate_enforcement_suppressed",
                cancellationToken);
            return new AggregateEnforcementDispatchResult(true, null, "duplicate_enforcement_suppressed");
        }

        var actionStartedAt = DateTimeOffset.UtcNow;
        ResponseActionRecord? action = null;
        try
        {
            action = await responseEngine.HandleAggregateBlockAsync(decision, cancellationToken);
            return new AggregateEnforcementDispatchResult(false, action, null);
        }
        finally
        {
            var actionCompletedAt = DateTimeOffset.UtcNow;
            await WriteAuditAsync(
                decision,
                action,
                actionStartedAt,
                actionCompletedAt,
                duplicateSuppressed: false,
                null,
                cancellationToken);
        }
    }

    private bool ImmediateEnforcementEnabled()
    {
        var aggregation = _options.SilradModel.Aggregation;
        return aggregation.Enabled
            && aggregation.EnforcementEnabled
            && string.Equals(aggregation.BlockAction, "ControlledTestProcessTermination", StringComparison.OrdinalIgnoreCase)
            && aggregation.EnforcementProfiles.Any(profile =>
                string.Equals(profile, _options.Profile, StringComparison.OrdinalIgnoreCase));
    }

    private async Task WriteAuditAsync(
        AggregateBlockDecision decision,
        ResponseActionRecord? action,
        DateTimeOffset actionStartedAt,
        DateTimeOffset actionCompletedAt,
        bool duplicateSuppressed,
        string? suppressionReason,
        CancellationToken cancellationToken)
    {
        var latency = Math.Max(0, (long)(actionStartedAt - decision.FirstAggregateBlockAt).TotalMilliseconds);
        await eventLogger.WriteAsync(
            "SILRAD_IMMEDIATE_ENFORCEMENT_ACTION",
            new
            {
                timestamp = actionCompletedAt,
                measurement_id = decision.MeasurementId,
                process_id = decision.ProcessId,
                process_name = decision.ProcessName,
                process_path = decision.ProcessPath,
                target_process_id = action?.TargetProcessId ?? decision.ProcessId,
                target_process_name = action?.TargetProcessName ?? decision.ProcessName,
                target_process_path = action?.TargetProcessPath ?? decision.ProcessPath,
                attribution_source = decision.AttributionSource,
                aggregate_score = decision.AggregateScore,
                aggregate_reason = decision.AggregateReason,
                first_aggregate_block_at = decision.FirstAggregateBlockAt,
                action_started_at = actionStartedAt,
                action_completed_at = actionCompletedAt,
                response_latency_ms = latency,
                action_attempted = action?.AttemptedRealAction ?? false,
                action_successful = string.Equals(
                    action?.RealActionResult,
                    "controlled_test_process_terminated",
                    StringComparison.OrdinalIgnoreCase),
                action_result = action?.RealActionResult ?? suppressionReason ?? "not_attempted",
                denied_reason = action is not null && !action.TerminationAllowed
                    ? action.TerminationReason
                    : suppressionReason,
                duplicate_suppressed = duplicateSuppressed,
                duplicate_enforcement_suppressed_count = _duplicateSuppressedCount,
                enforcement_path = "immediate_in_memory"
            },
            cancellationToken);
    }
}
