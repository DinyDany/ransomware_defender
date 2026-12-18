using System.Text.Json;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Reporting;

public static class SilradReplay
{
    public static async Task RunAsync(string inputPath)
    {
        // Never build a host or load a machine profile in replay mode.
        var options = new AgentOptions
        {
            DryRun = true,
            Model = { Mode = "REST", InputRepresentation = ProcessEventSchema.SequenceRepresentation,
                RestEndpoint = "http://127.0.0.1:8000/predict-process-events" }
        };
        var client = new ProcessEventModelClient(Options.Create(options));
        using var input = JsonDocument.Parse(await File.ReadAllBytesAsync(inputPath));
        var root = input.RootElement;
        var model = root.GetProperty("model_sha256").GetString();
        if (string.IsNullOrEmpty(model) || root.GetProperty("schema_hash").GetString() != ProcessEventSchema.Sequence.Hash)
            throw new InvalidDataException("Invalid SILRAD replay model or schema.");
        foreach (var group in root.GetProperty("groups").EnumerateArray())
        {
            var id = group.GetProperty("id").GetString()!;
            var events = group.GetProperty("events").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            await ReplayGroupAsync(id, events, model, client, Console.Out, CancellationToken.None);
        }
    }

    public static async Task ReplayGroupAsync(string id, IReadOnlyList<int> events, string expectedHash,
        IProcessEventModelClient client, TextWriter output, CancellationToken cancellationToken)
    {
        var schema = ProcessEventSchema.Sequence;
        if (string.IsNullOrWhiteSpace(id) || events.Count < schema.MinEvents || events.Any(e => !schema.EventCodes.Contains(e)))
            throw new InvalidDataException("Invalid SILRAD group.");
        var scorer = new ProcessEventScorer(new ProcessEventWindowBuilder(schema: schema), client, schema);
        foreach (var code in events)
        {
            // The CSV carries an ordering, but no usable clock or local process identity.
            var record = new SysmonEventRecord { ProcessGuid = id, ProcessId = 1, EventCode = code, UtcTime = DateTimeOffset.UnixEpoch };
            var result = await scorer.ObserveAsync(record, record.UtcTime, cancellationToken);
            if (result is null) continue;
            var prediction = result.Prediction;
            if (!prediction.Available || prediction.ModelHash != expectedHash)
                throw new InvalidDataException(prediction.Error ?? "SILRAD model changed during replay.");
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                id, position = result.Snapshot.ObservedEvents, decision = result.Decision,
                probability = prediction.Probability, warn = prediction.WarnThreshold, block = prediction.BlockThreshold
            }));
        }
    }
}
