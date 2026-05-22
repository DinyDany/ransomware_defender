using Microsoft.Extensions.Logging;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;

namespace RansomwareDefense.Agent.Response;

public sealed class AlertService(
    JsonEventLogger eventLogger,
    RansomwareDefense.Agent.Alerts.AlertService alertService,
    ProcessAttributionService attributionService,
    ILogger<AlertService> logger)
{
    public async Task PublishDecisionAsync(
        FeatureVector features,
        ModelScore score,
        ResponsePolicyResult policyResult,
        FileActivityModelPrediction? fileActivityModelPrediction = null,
        CancellationToken cancellationToken = default)
    {
        var decisionText = policyResult.Decision.ToString().ToLowerInvariant();
        var comparison = FileActivityDecisionComparison.From(policyResult.Decision, fileActivityModelPrediction);
        var reportingReason = score.Reason;
        if (fileActivityModelPrediction?.ReportingOnly == true)
        {
            reportingReason = $"{reportingReason} File activity ML model ran in reporting-only mode and did not change the final heuristic decision.";
        }

        var attribution = attributionService.AttributeFileActivity(features);
        await eventLogger.WriteAsync(
            "response_decision",
            new
            {
                risk_score = score.RiskScore,
                source = score.Source,
                decision_source = score.DecisionSource ?? score.Source,
                ransomware_probability = score.RansomwareProbability,
                threshold = score.Threshold,
                decision = decisionText,
                missing_features_count = score.MissingFeaturesCount,
                extra_features_count = score.ExtraFeaturesCount,
                file_activity_model_available = fileActivityModelPrediction?.ModelAvailable,
                file_activity_model_probability = fileActivityModelPrediction?.SuspiciousProbability,
                file_activity_model_decision = fileActivityModelPrediction?.Decision,
                file_activity_model_threshold = fileActivityModelPrediction?.Threshold,
                file_activity_model_reporting_only = fileActivityModelPrediction?.ReportingOnly,
                file_activity_model_endpoint = fileActivityModelPrediction?.Endpoint,
                file_activity_model_error = fileActivityModelPrediction?.Error,
                heuristic_decision = comparison.HeuristicDecision,
                heuristic_original_decision = score.HeuristicOriginalDecision,
                heuristic_final_decision = score.HeuristicFinalDecision ?? comparison.HeuristicDecision,
                ml_decision = comparison.MlDecision,
                decision_agreement = comparison.DecisionAgreement,
                decision_disagreement_type = comparison.DecisionDisagreementType,
                downgrade_applied = score.DowngradeApplied,
                downgrade_reason = score.DowngradeReason,
                heuristic_category = score.HeuristicCategory,
                dryRun = policyResult.DryRun,
                reason = reportingReason,
                action = policyResult.Action,
                attribution,
                features = new
                {
                    created_count = features.created_count,
                    changed_count = features.changed_count,
                    deleted_count = features.deleted_count,
                    renamed_count = features.renamed_count,
                    total_events = features.total_events,
                    unique_extension_count = features.unique_extension_count,
                    unique_directory_count = features.unique_directory_count,
                    estimated_write_intensity = features.estimated_write_intensity,
                    process_count_started = features.process_count_started,
                    build_like_path_count = features.ContextAnalysis.BuildLikePathCount,
                    temp_like_path_count = features.ContextAnalysis.TempLikePathCount,
                    executable_output_count = features.ContextAnalysis.ExecutableOutputCount,
                    suspicious_extension_change_count = features.ContextAnalysis.SuspiciousExtensionChangeCount,
                    encrypted_extension_count = features.ContextAnalysis.EncryptedExtensionCount,
                    encrypted_extension_ratio = features.ContextAnalysis.EncryptedExtensionRatio,
                    high_entropy_write_indicator = features.ContextAnalysis.HighEntropyWriteIndicator,
                    extension_change_count = features.ContextAnalysis.ExtensionChangeCount,
                    extension_change_ratio = features.ContextAnalysis.ExtensionChangeRatio,
                    rapid_content_rewrite_count = features.ContextAnalysis.RapidContentRewriteCount,
                    created_encrypted_file_count = features.ContextAnalysis.CreatedEncryptedFileCount,
                    original_to_encrypted_rename_count = features.ContextAnalysis.OriginalToEncryptedRenameCount,
                    rename_ratio = features.ContextAnalysis.RenameRatio,
                    delete_ratio = features.ContextAnalysis.DeleteRatio,
                    change_ratio = features.ContextAnalysis.ChangeRatio
                }
            },
            cancellationToken);
        await alertService.PublishFileActivityAsync(
            features,
            score with { Reason = reportingReason, DecisionSource = score.DecisionSource ?? score.Source },
            policyResult,
            attribution,
            fileActivityModelPrediction,
            comparison,
            cancellationToken);

        Console.WriteLine(
            $"decision={decisionText} risk={score.RiskScore:F2} dryRun={policyResult.DryRun}: {policyResult.Action}");

        var message = "{Decision} risk={RiskScore:F2} dryRun={DryRun}: {Action}";
        if (policyResult.Decision == ResponseDecision.Block)
        {
            logger.LogWarning(message, policyResult.Decision, score.RiskScore, policyResult.DryRun, policyResult.Action);
            return;
        }

        if (policyResult.Decision == ResponseDecision.Warn)
        {
            logger.LogWarning(message, policyResult.Decision, score.RiskScore, policyResult.DryRun, policyResult.Action);
            return;
        }

        logger.LogInformation(message, policyResult.Decision, score.RiskScore, policyResult.DryRun, policyResult.Action);
    }
}
