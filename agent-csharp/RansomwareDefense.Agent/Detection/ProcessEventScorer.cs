using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Detection;

public sealed record ProcessEventResult(ProcessEventSnapshot Snapshot, ProcessEventPrediction Prediction, string Decision);

// The live detector and dataset replay share this path up to the ML decision.
// Only the live detector is connected to the alert and response services.
public sealed class ProcessEventScorer(ProcessEventWindowBuilder windows, IProcessEventModelClient client, ProcessEventSchema schema)
{
    public async Task<ProcessEventResult?> ObserveAsync(SysmonEventRecord record, DateTimeOffset receivedAt,
        CancellationToken cancellationToken)
    {
        var snapshot = windows.Observe(record, receivedAt);
        if (snapshot is null) return null;
        var prediction = await client.PredictAsync(snapshot.Features, cancellationToken, schema.IsSequence ? snapshot.Events : null);
        var decision = !prediction.Available ? "unavailable"
            : prediction.Probability >= prediction.BlockThreshold ? "block"
            : prediction.Probability >= prediction.WarnThreshold ? "warn" : "allow";
        return new(snapshot, prediction, decision);
    }
}
