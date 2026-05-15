using System.Text.Json.Serialization;
using RansomwareDefense.Agent.Attribution;

namespace RansomwareDefense.Agent.Response;

public sealed record ResponseActionRecord(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("decision")] string Decision,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("planned_action")] string PlannedAction,
    [property: JsonPropertyName("dryRun")] bool DryRun,
    [property: JsonPropertyName("attempted_real_action")] bool AttemptedRealAction,
    [property: JsonPropertyName("real_action_result")] string RealActionResult,
    [property: JsonPropertyName("termination_allowed")] bool TerminationAllowed,
    [property: JsonPropertyName("termination_reason")] string TerminationReason,
    [property: JsonPropertyName("target_process_id")] int? TargetProcessId,
    [property: JsonPropertyName("target_process_name")] string? TargetProcessName,
    [property: JsonPropertyName("target_process_path")] string? TargetProcessPath,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("image")] string? Image,
    [property: JsonPropertyName("processId")] int? ProcessId,
    [property: JsonPropertyName("eventCode")] int? EventCode,
    [property: JsonPropertyName("eventType")] string? EventType,
    [property: JsonPropertyName("risk_score")] double RiskScore,
    [property: JsonPropertyName("ransomware_probability")] double? RansomwareProbability,
    [property: JsonPropertyName("features")] IReadOnlyDictionary<string, object?>? Features,
    [property: JsonPropertyName("attribution")] ProcessAttributionResult? Attribution = null,
    [property: JsonPropertyName("file_activity_model_available")] bool? FileActivityModelAvailable = null,
    [property: JsonPropertyName("file_activity_model_probability")] double? FileActivityModelProbability = null,
    [property: JsonPropertyName("file_activity_model_decision")] string? FileActivityModelDecision = null,
    [property: JsonPropertyName("file_activity_model_threshold")] double? FileActivityModelThreshold = null,
    [property: JsonPropertyName("file_activity_model_reporting_only")] bool? FileActivityModelReportingOnly = null,
    [property: JsonPropertyName("file_activity_model_endpoint")] string? FileActivityModelEndpoint = null,
    [property: JsonPropertyName("file_activity_model_error")] string? FileActivityModelError = null,
    [property: JsonPropertyName("heuristic_decision")] string? HeuristicDecision = null,
    [property: JsonPropertyName("ml_decision")] string? MlDecision = null,
    [property: JsonPropertyName("decision_agreement")] bool? DecisionAgreement = null,
    [property: JsonPropertyName("decision_disagreement_type")] string? DecisionDisagreementType = null);
