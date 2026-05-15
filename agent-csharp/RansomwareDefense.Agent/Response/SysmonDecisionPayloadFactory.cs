using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Response;

public static class SysmonDecisionPayloadFactory
{
    public static object Create(
        SysmonEventRecord record,
        ModelScore score,
        ResponsePolicyResult decision)
    {
        return new
        {
            source = score.Source,
            eventCode = record.EventCode,
            eventType = record.EventType,
            image = record.Image,
            processId = record.ProcessId,
            ransomware_probability = score.RansomwareProbability,
            threshold = score.Threshold,
            decision = decision.Decision.ToString().ToLowerInvariant(),
            missing_features_count = score.MissingFeaturesCount,
            extra_features_count = score.ExtraFeaturesCount,
            dryRun = decision.DryRun,
            reason = score.Reason,
            action = decision.Action
        };
    }
}
