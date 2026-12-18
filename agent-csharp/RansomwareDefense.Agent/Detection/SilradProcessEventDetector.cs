using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Detection;

public sealed class ProcessEventMonitoringStatus
{
    private string? _failure;
    public string? Failure => Volatile.Read(ref _failure);
    public void MarkFailure(string reason) => Interlocked.Exchange(ref _failure, reason);
}

public sealed class SilradProcessEventDetector(
    IOptions<AgentOptions> options,
    ProcessEventWindowBuilder windows,
    IProcessEventModelClient client,
    ResponsePolicy policy,
    RansomwareDefense.Agent.Alerts.AlertService alerts,
    JsonEventLogger eventLogger,
    ControllerSession? session = null)
{
    public const string Source = "SILRAD_PROCESS_EVENT_MODEL";
    private readonly AgentOptions _options = options.Value;
    private readonly ProcessEventScorer _scorer = new(windows, client, ProcessEventSchema.For(options.Value.Model));

    public async Task ObserveAsync(SysmonEventRecord record, CancellationToken cancellationToken)
    {
        var receivedAt = DateTimeOffset.UtcNow;
        var result = await _scorer.ObserveAsync(record, receivedAt, cancellationToken);
        if (result is null) return;
        var (snapshot, prediction, mlDecision) = result;
        if (session is not null && !session.Accepts(prediction))
        {
            prediction = new(false, Error: "The active model or block threshold differs from the controller session.");
            mlDecision = "unavailable";
        }
        session?.RecordDecision(record, mlDecision, prediction.Probability);
        var schema = ProcessEventSchema.For(_options.Model);
        var modelFeatures = prediction.Features ?? snapshot.Features;
        var decisionAt = DateTimeOffset.UtcNow;
        var finalDecision = mlDecision;
        if (prediction.Available)
        {
            var score = new ModelScore(prediction.Probability, "SILRAD process event model prediction.",
                string.Equals(_options.SilradModel.DecisionMode, "ReportingOnly", StringComparison.OrdinalIgnoreCase) ? "allow" : mlDecision,
                Source, RansomwareProbability: prediction.Probability, Threshold: prediction.BlockThreshold,
                DecisionSource: Source, ModelName: "SILRAD process event model", ModelType: schema.RepresentationName,
                FeatureCount: modelFeatures.Count, ModelScorer: "REST", RestEndpoint: _options.Model.RestEndpoint,
                WarnThreshold: prediction.WarnThreshold, BlockThreshold: prediction.BlockThreshold,
                SilradModelLoaded: true, SilradUsingMockModel: false);
            var decision = policy.Evaluate(score);
            finalDecision = decision.Decision.ToString().ToLowerInvariant();
            var features = modelFeatures.ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
            features["process_guid"] = record.ProcessGuid;
            features["process_start_utc"] = snapshot.ProcessStartedAt;
            features["schema_hash"] = schema.Hash;
            features["event_count"] = snapshot.Events?.Count ?? modelFeatures.GetValueOrDefault("event_count");
            features["observed_process_events"] = snapshot.ObservedEvents;
            features["ransomware_probability"] = prediction.Probability;
            features["block_threshold"] = prediction.BlockThreshold;
            await alerts.PublishAsync(score, decision, record.Image, record.ProcessId, record.EventCode, record.EventType,
                features, cancellationToken: cancellationToken);
        }
        await eventLogger.WriteAsync("SILRAD_PROCESS_EVENT_DECISION", new
        {
            source = Source,
            decision_source = Source,
            final_decision_source = Source,
            model_name = "SILRAD process event model",
            model_type = schema.RepresentationName,
            model_scorer = "REST",
            feature_count = modelFeatures.Count,
            event_code = record.EventCode,
            event_type = record.EventType,
            input_representation = schema.RepresentationName,
            schema_hash = schema.Hash,
            model_sha256 = prediction.ModelHash,
            process_id = record.ProcessId,
            process_guid = record.ProcessGuid,
            image = record.Image,
            event_utc = record.UtcTime,
            processing_started_at = receivedAt,
            decision_at = decisionAt,
            observed_process_events = snapshot.ObservedEvents,
            features = modelFeatures,
            model_available = prediction.Available,
            risk_score = prediction.Available ? prediction.Probability : (double?)null,
            ransomware_probability = prediction.Available ? prediction.Probability : (double?)null,
            warn_threshold = prediction.Available ? prediction.WarnThreshold : (double?)null,
            block_threshold = prediction.Available ? prediction.BlockThreshold : (double?)null,
            ml_decision = mlDecision,
            final_decision = finalDecision,
            error = prediction.Error,
            dry_run = _options.DryRun
        }, cancellationToken);
    }
}
