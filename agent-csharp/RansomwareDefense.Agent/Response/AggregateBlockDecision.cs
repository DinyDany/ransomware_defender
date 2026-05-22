namespace RansomwareDefense.Agent.Response;

public sealed record AggregateBlockDecision(
    string? MeasurementId,
    DateTimeOffset FirstAggregateBlockAt,
    int ProcessId,
    string ProcessName,
    string ProcessPath,
    string? ProcessGuid,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    double AggregateScore,
    double? EventLevelProbability,
    string AggregateReason,
    IReadOnlyDictionary<string, object?> Features,
    string AttributionSource = "aggregate_process_id",
    string DecisionSource = "SILRAD_PROCESS_WINDOW_AGGREGATION");
