using System.Text.Json.Serialization;
using RansomwareDefense.Agent.Attribution;

namespace RansomwareDefense.Agent.Alerts;

public sealed record AlertRecord(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("decision")] string Decision,
    [property: JsonPropertyName("risk_score")] double RiskScore,
    [property: JsonPropertyName("ransomware_probability")] double? RansomwareProbability,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("image")] string? Image,
    [property: JsonPropertyName("processId")] int? ProcessId,
    [property: JsonPropertyName("eventCode")] int? EventCode,
    [property: JsonPropertyName("eventType")] string? EventType,
    [property: JsonPropertyName("features")] IReadOnlyDictionary<string, object?>? Features,
    [property: JsonPropertyName("attribution")] ProcessAttributionResult? Attribution = null,
    [property: JsonPropertyName("attributed_process_name")] string? AttributedProcessName = null,
    [property: JsonPropertyName("attributed_process_id")] int? AttributedProcessId = null,
    [property: JsonPropertyName("attribution_confidence")] double? AttributionConfidence = null,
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
    [property: JsonPropertyName("decision_disagreement_type")] string? DecisionDisagreementType = null,
    [property: JsonPropertyName("decision_source")] string? DecisionSource = null,
    [property: JsonPropertyName("notification_shown")] bool NotificationShown = false,
    [property: JsonPropertyName("notification_suppressed")] bool NotificationSuppressed = false);
