using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent;

namespace RansomwareDefense.Agent.Response;

public static class SysmonDecisionPayloadFactory
{
    public static object Create(
        SysmonEventRecord record,
        ModelScore score,
        ResponsePolicyResult decision,
        IReadOnlyDictionary<string, double>? features = null,
        SilradModelOptions? silradOptions = null,
        string? restEndpoint = null,
        string? finalDecisionSource = null)
    {
        var mlDecision = string.IsNullOrWhiteSpace(score.SuggestedDecision)
            ? "allow"
            : score.SuggestedDecision;
        var finalDecision = decision.Decision.ToString().ToLowerInvariant();
        var featureSummary = features is null
            ? null
            : new
            {
                event_code = FeatureValue(features, "event.code"),
                image = FeatureValue(features, "Image"),
                command_line = FeatureValue(features, "CommandLine"),
                process_id = FeatureValue(features, "ProcessId"),
                target_object = FeatureValue(features, "TargetObject")
            };

        return new
        {
            source = score.Source,
            primary_detection_model = "SILRAD Sysmon ML model",
            model_source = "SILRAD dataset",
            model_name = score.ModelName ?? "SILRAD Sysmon ML model",
            model_type = score.ModelType ?? "Sysmon/SILRAD",
            model_scorer = score.ModelScorer ?? "REST",
            rest_endpoint = score.RestEndpoint ?? restEndpoint,
            eventCode = record.EventCode,
            eventType = record.EventType,
            image = record.Image,
            processId = record.ProcessId,
            processGuid = record.ProcessGuid,
            commandLine = record.CommandLine,
            parentImage = record.ParentImage,
            parentCommandLine = record.ParentCommandLine,
            parentProcessId = record.ParentProcessId,
            targetObject = record.TargetObject,
            targetImage = record.TargetImage,
            process_name = ProcessName(record.Image),
            parent_process_name = ProcessName(record.ParentImage),
            ransomware_probability = score.RansomwareProbability,
            ml_probability = score.RansomwareProbability,
            ml_decision = mlDecision,
            ml_decision_source = score.DecisionSource ?? "SILRAD_ML_MODEL",
            ml_reason = score.Reason,
            threshold = score.Threshold,
            warn_threshold = score.WarnThreshold ?? silradOptions?.WarnThreshold,
            block_threshold = score.BlockThreshold ?? silradOptions?.BlockThreshold,
            decision = finalDecision,
            final_decision = finalDecision,
            final_decision_source = finalDecisionSource ?? score.DecisionSource ?? score.Source,
            heuristic_baseline_decision = (string?)null,
            heuristic_reason = (string?)null,
            ml_vs_heuristic_agreement = (bool?)null,
            missing_features_count = score.MissingFeaturesCount,
            extra_features_count = score.ExtraFeaturesCount,
            missing_features = score.MissingFeatures,
            extra_features = score.ExtraFeatures,
            input_feature_count = score.FeatureCount ?? features?.Count,
            expected_feature_count = score.ExpectedFeatureCount,
            non_zero_feature_count = score.NonZeroFeatureCount,
            expected_feature_columns = score.ExpectedFeatureColumns,
            received_feature_columns = score.ReceivedFeatureColumns,
            all_expected_features_present = score.AllExpectedFeaturesPresent,
            silrad_model_loaded = score.SilradModelLoaded,
            silrad_using_mock_model = score.SilradUsingMockModel,
            feature_count = score.FeatureCount ?? features?.Count,
            feature_summary = featureSummary,
            features = features?.ToDictionary(pair => pair.Key, pair => (object?)pair.Value, StringComparer.Ordinal),
            dryRun = decision.DryRun,
            reason = score.Reason,
            action = decision.Action
        };
    }

    private static double? FeatureValue(IReadOnlyDictionary<string, double> features, string key)
    {
        return features.TryGetValue(key, out var value)
            ? value
            : null;
    }

    private static string? ProcessName(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        try
        {
            return Path.GetFileName(image);
        }
        catch (ArgumentException)
        {
            return image;
        }
    }
}
