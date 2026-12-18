using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Inference;

public interface IProcessEventModelClient
{
    Task<ProcessEventPrediction> PredictAsync(IReadOnlyDictionary<string, double> features, CancellationToken cancellationToken,
        IReadOnlyList<int>? events = null);
}

public sealed record ProcessEventPrediction(bool Available, double Probability = 0, double WarnThreshold = 0,
    double BlockThreshold = 0, string? Error = null, string? ModelHash = null,
    IReadOnlyDictionary<string, double>? Features = null);

public sealed class ProcessEventModelClient(IOptions<AgentOptions> options, HttpClient? httpClient = null) : IProcessEventModelClient
{
    private static readonly HttpClient SharedClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly AgentOptions _options = options.Value;

    public async Task<ProcessEventPrediction> PredictAsync(IReadOnlyDictionary<string, double> features, CancellationToken cancellationToken,
        IReadOnlyList<int>? events = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.SilradModel.Rest.RequestTimeoutSeconds)));
        try
        {
            var schema = ProcessEventSchema.For(_options.Model);
            object payload = schema.IsSequence ? new { events, schema_hash = schema.Hash }
                : new { features, schema_hash = schema.Hash };
            using var response = await (httpClient ?? SharedClient).PostAsJsonAsync(_options.Model.RestEndpoint,
                payload, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var root = json.RootElement;
            if (root.GetProperty("schema_hash").GetString() != schema.Hash
                || root.GetProperty("input_representation").GetString() != schema.RepresentationName
                || !root.GetProperty("model_loaded").GetBoolean()
                || root.GetProperty("using_mock_model").GetBoolean()
                || root.GetProperty("feature_count").GetInt32() != schema.FeatureColumns.Count)
                return new(false, Error: "Process event model identity or feature schema mismatch.");
            var probability = root.GetProperty("ransomware_probability").GetDouble();
            var warn = root.GetProperty("warn_threshold").GetDouble();
            var block = root.GetProperty("block_threshold").GetDouble();
            if (!double.IsFinite(probability) || probability < 0 || probability > 1
                || !double.IsFinite(warn) || !double.IsFinite(block) || warn < 0 || warn > block || block > 1)
                return new(false, Error: "Invalid model probability or decision thresholds.");
            var modelHash = root.TryGetProperty("model_sha256", out var checksum) ? checksum.GetString() : null;
            Dictionary<string, double>? modelFeatures = null;
            if (schema.IsSequence)
            {
                modelFeatures = root.GetProperty("features").EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.GetDouble());
                if (!schema.FeatureColumns.ToHashSet(StringComparer.Ordinal).SetEquals(modelFeatures.Keys)
                    || modelFeatures.Values.Any(value => !double.IsFinite(value)))
                    return new(false, Error: "API sequence feature vector differs from its declared schema.");
            }
            return new(true, probability, warn, block, ModelHash: modelHash, Features: modelFeatures);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException
            or KeyNotFoundException or FormatException or OperationCanceledException)
        {
            return new(false, Error: $"Process event inference unavailable: {exception.Message}");
        }
    }
}
