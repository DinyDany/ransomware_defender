using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Inference;

namespace RansomwareDefense.Agent.Response;

public sealed class ResponsePolicy(IOptions<AgentOptions> options)
{
    private readonly AgentOptions _options = options.Value;

    public ResponsePolicyResult Evaluate(ModelScore score)
    {
        var decision = ParseSuggestedDecision(score.SuggestedDecision)
            ?? (score.RiskScore >= _options.RiskThresholdBlock
            ? ResponseDecision.Block
            : score.RiskScore >= _options.RiskThresholdWarn
                ? ResponseDecision.Warn
                : ResponseDecision.Allow);

        var action = decision switch
        {
            ResponseDecision.Block when _options.DryRun
                && (string.Equals(score.HeuristicCategory, "encryption_like_activity", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(score.HeuristicCategory, "controlled_encryption_fast_block", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(score.DecisionSource, "CONTROLLED_ENCRYPTION_FAST_BLOCK", StringComparison.OrdinalIgnoreCase)) =>
                "Would stop controlled encryption worker. Would block controlled encryption-like activity.",
            ResponseDecision.Block when _options.DryRun =>
                "DryRun: would block suspicious activity; no process was stopped.",
            ResponseDecision.Block when string.Equals(
                _options.Profile,
                "SilradProcessEventsEnforced",
                StringComparison.OrdinalIgnoreCase) =>
                "Isolated lab ML block: response engine may stop a non-critical process after identity checks.",
            ResponseDecision.Block when string.Equals(
                _options.Profile,
                "ControlledTerminationDemo",
                StringComparison.OrdinalIgnoreCase) =>
                "ControlledTerminationDemo: block decision reached; response engine may terminate only the SafeWorker test process.",
            ResponseDecision.Block when string.Equals(
                _options.Profile,
                "ControlledEncryptionDemo",
                StringComparison.OrdinalIgnoreCase) =>
                "ControlledEncryptionDemo: block decision reached; response engine may terminate only the controlled SafeWorker encryption workload.",
            ResponseDecision.Block =>
                "Block decision reached, but enforcement is not enabled in this profile.",
            ResponseDecision.Warn =>
                "Warn: suspicious activity should be reviewed.",
            _ =>
                "Allow: activity remains below configured thresholds."
        };

        return new ResponsePolicyResult(decision, _options.DryRun, action);
    }

    private static ResponseDecision? ParseSuggestedDecision(string? suggestedDecision)
    {
        if (string.IsNullOrWhiteSpace(suggestedDecision))
        {
            return null;
        }

        return suggestedDecision.ToLowerInvariant() switch
        {
            "allow" => ResponseDecision.Allow,
            "warn" => ResponseDecision.Warn,
            "block" => ResponseDecision.Block,
            _ => null
        };
    }
}

public enum ResponseDecision
{
    Allow,
    Warn,
    Block
}

public sealed record ResponsePolicyResult(
    ResponseDecision Decision,
    bool DryRun,
    string Action);
