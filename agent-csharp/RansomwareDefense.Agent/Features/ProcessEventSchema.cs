using System.Security.Cryptography;
using System.Text.Json;
using System.Text;

namespace RansomwareDefense.Agent.Features;

public sealed class ProcessEventSchema
{
    public const string Representation = "silrad_process_events_v1";
    public const string SequenceRepresentation = "silrad_process_events_v2";
    public static ProcessEventSchema Default { get; } = Load("silrad_process_events_v1.json", Representation);
    public static ProcessEventSchema Sequence { get; } = Load("silrad_process_events_v2.json", SequenceRepresentation);
    public static ProcessEventSchema For(ModelOptions model) => model.IsSequenceModel ? Sequence : Default;
    public required string RepresentationName { get; init; }
    public bool IsSequence => RepresentationName == SequenceRepresentation;
    public required int[] EventCodes { get; init; }
    public required int WindowEvents { get; init; }
    public required int MinEvents { get; init; }
    public required int StrideEvents { get; init; }
    public required string Hash { get; init; }
    public required IReadOnlyList<string> FeatureColumns { get; init; }

    private static ProcessEventSchema Load(string resource, string representation)
    {
        using var stream = typeof(ProcessEventSchema).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Embedded SILRAD process event schema is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (root.GetProperty("representation").GetString() != representation)
            throw new InvalidOperationException("Unexpected process event representation.");
        var codes = root.GetProperty("event_codes").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        var window = root.GetProperty("window_events").GetInt32();
        var min = root.GetProperty("min_events").GetInt32();
        var stride = root.GetProperty("stride_events").GetInt32();
        var columns = root.TryGetProperty("feature_columns", out var declared)
            ? declared.EnumerateArray().Select(value => value.GetString()!).ToArray()
            : new[] { "event_count", "unique_event_code_count" }
                .Concat(new[] { "count", "ratio" }.SelectMany(suffix => codes.Select(code => $"event_{code}_{suffix}"))).ToArray();
        var canonical = $"{representation}|{string.Join(",", codes)}|{window}|{min}|{stride}";
        if (root.TryGetProperty("views", out var views))
            canonical += $"|{string.Join(",", views.EnumerateArray().Select(value => value.GetInt32()))}|{string.Join(",", columns)}";
        return new ProcessEventSchema
        {
            RepresentationName = representation,
            EventCodes = codes,
            WindowEvents = window,
            MinEvents = min,
            StrideEvents = stride,
            Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant(),
            FeatureColumns = columns
        };
    }

    public IReadOnlyDictionary<string, double> BuildFeatures(IReadOnlyCollection<int> events)
    {
        if (IsSequence) throw new InvalidOperationException("Sequence features are computed by the shared Python extractor.");
        if (events.Count < MinEvents || events.Count > WindowEvents || events.Any(code => !EventCodes.Contains(code)))
            throw new ArgumentException("Invalid process event window.", nameof(events));
        var counts = events.GroupBy(code => code).ToDictionary(group => group.Key, group => group.Count());
        var features = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["event_count"] = events.Count,
            ["unique_event_code_count"] = counts.Count
        };
        foreach (var code in EventCodes)
            features[$"event_{code}_count"] = counts.GetValueOrDefault(code);
        foreach (var code in EventCodes)
            features[$"event_{code}_ratio"] = (double)counts.GetValueOrDefault(code) / events.Count;
        return features;
    }
}
