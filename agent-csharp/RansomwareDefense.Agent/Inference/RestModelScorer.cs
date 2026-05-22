using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Inference;

public sealed class RestModelScorer(
    IOptions<AgentOptions> options,
    ILogger<RestModelScorer> logger) : IModelScorer
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly AgentOptions _options = options.Value;
    private readonly SemaphoreSlim _predictionSemaphore = new(Math.Max(1, options.Value.SilradModel.Rest.MaxConcurrentPredictions));
    private readonly SemaphoreSlim _priorityPredictionSemaphore = new(Math.Max(
        1,
        Math.Min(4, options.Value.SilradModel.Rest.MaxConcurrentPredictions)));

    public ModelScore Score(FeatureVector features)
    {
        return new ModelScore(
            0.1,
            "REST scoring is reserved for Sysmon/SILRAD features. FileActivity uses FileActivityHeuristicScorer.",
            "allow",
            Source: "FILE_ACTIVITY_HEURISTIC");
    }

    public ModelScore ScoreSysmonFeatures(IReadOnlyDictionary<string, double> features)
    {
        return ScoreSysmonFeatures(features, highPriority: false);
    }

    public ModelScore ScoreSysmonFeatures(IReadOnlyDictionary<string, double> features, bool highPriority)
    {
        var payload = features.ToDictionary(pair => pair.Key, pair => (object)pair.Value, StringComparer.Ordinal);
        return ScoreSilradFeatures(payload, highPriority);
    }

    private ModelScore ScoreSilradFeatures(Dictionary<string, object> features, bool highPriority)
    {
        var warnThreshold = _options.SilradModel.WarnThreshold;
        var blockThreshold = _options.SilradModel.BlockThreshold;

        try
        {
            var payload = new PredictRequest(features);
            using var response = PostWithRetry(payload, highPriority);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("REST model API returned {StatusCode}. Reporting REST unavailable score.", response.StatusCode);
                return RestUnavailableScore($"REST model API returned {response.StatusCode}.");
            }

            var result = response.Content.ReadFromJsonAsync<PredictResponse>()
                .GetAwaiter()
                .GetResult();

            if (result is null)
            {
                logger.LogWarning("REST model API returned an empty response. Reporting REST unavailable score.");
                return RestUnavailableScore("REST model API returned an empty response.");
            }

            var probability = result.ResolvedProbability;
            var silradDecision = DecisionFromProbability(probability, warnThreshold, blockThreshold);

            return new ModelScore(
                probability,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SILRAD REST model decision={silradDecision}, probability={probability:F4}, warn_threshold={warnThreshold:F2}, block_threshold={blockThreshold:F2}"),
                silradDecision,
                Source: "SILRAD_ML_MODEL",
                RansomwareProbability: probability,
                Threshold: blockThreshold,
                MissingFeaturesCount: result.MissingFeaturesCount,
                ExtraFeaturesCount: result.ExtraFeaturesCount,
                DecisionSource: "SILRAD_ML_MODEL",
                ModelName: "SILRAD Sysmon ML model",
                ModelType: string.IsNullOrWhiteSpace(result.ModelType) ? "Sysmon/SILRAD" : result.ModelType,
                FeatureCount: result.FeatureCount ?? result.ExpectedFeatureCount,
                ModelScorer: "REST",
                RestEndpoint: _options.Model.RestEndpoint,
                WarnThreshold: warnThreshold,
                BlockThreshold: blockThreshold,
                ExpectedFeatureCount: result.ExpectedFeatureCount,
                NonZeroFeatureCount: result.NonZeroFeatureCount,
                MissingFeatures: result.MissingFeatureColumns ?? result.MissingFeatures,
                ExtraFeatures: result.ExtraFeatureColumns ?? result.ExtraFeatures,
                ExpectedFeatureColumns: result.ExpectedInputColumns,
                ReceivedFeatureColumns: result.ReceivedFeatureColumns,
                AllExpectedFeaturesPresent: result.AllExpectedFeaturesPresent,
                SilradModelLoaded: result.ResolvedModelLoaded,
                SilradUsingMockModel: result.UsingMockModel);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "REST model API is unavailable after retry. Reporting REST unavailable score.");
            return RestUnavailableScore($"REST model API is unavailable: {exception.GetType().Name}.");
        }
    }

    private HttpResponseMessage PostWithRetry(PredictRequest payload, bool highPriority)
    {
        var retryCount = Math.Max(0, _options.SilradModel.Rest.RetryCount);
        var timeoutSeconds = Math.Max(1, _options.SilradModel.Rest.RequestTimeoutSeconds);
        Exception? lastException = null;

        var semaphore = highPriority ? _priorityPredictionSemaphore : _predictionSemaphore;
        semaphore.Wait();
        try
        {
            for (var attempt = 0; attempt <= retryCount; attempt++)
            {
                try
                {
                    using var cancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
                    return HttpClient.PostAsJsonAsync(
                            _options.Model.RestEndpoint,
                            payload,
                            cancellationTokenSource.Token)
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception exception) when (IsTransientRestException(exception))
                {
                    lastException = exception;
                    if (attempt >= retryCount)
                    {
                        break;
                    }

                    logger.LogWarning(
                        exception,
                        "REST model API request failed on attempt {Attempt}/{MaxAttempts}. Retrying.",
                        attempt + 1,
                        retryCount + 1);
                    Thread.Sleep(TimeSpan.FromMilliseconds(150 * (attempt + 1)));
                }
            }
        }
        finally
        {
            semaphore.Release();
        }

        throw new HttpRequestException("REST model API request failed after retry.", lastException);
    }

    private static bool IsTransientRestException(Exception exception)
    {
        return exception is HttpRequestException
            or IOException
            or TaskCanceledException
            or OperationCanceledException;
    }

    private ModelScore RestUnavailableScore(string reason)
    {
        return new ModelScore(
            0.1,
            reason,
            "allow",
            Source: "SILRAD_REST_UNAVAILABLE",
            RansomwareProbability: null,
            Threshold: null,
            MissingFeaturesCount: null,
            ExtraFeaturesCount: null,
            DecisionSource: "SILRAD_REST_UNAVAILABLE",
            ModelName: "SILRAD Sysmon ML model",
            ModelType: "Sysmon/SILRAD",
            ModelScorer: "REST_UNAVAILABLE",
            RestEndpoint: _options.Model.RestEndpoint,
            WarnThreshold: _options.SilradModel.WarnThreshold,
            BlockThreshold: _options.SilradModel.BlockThreshold,
            SilradModelLoaded: false,
            SilradUsingMockModel: false);
    }

    private static string DecisionFromProbability(
        double probability,
        double warnThreshold,
        double blockThreshold)
    {
        if (probability >= blockThreshold)
        {
            return "block";
        }

        return probability >= warnThreshold
            ? "warn"
            : "allow";
    }

    private sealed record PredictRequest(Dictionary<string, object> Features);

    private sealed class PredictResponse
    {
        [JsonPropertyName("ransomware_probability")]
        public double? RansomwareProbability { get; init; }

        [JsonPropertyName("probability")]
        public double? Probability { get; init; }

        [JsonPropertyName("threshold")]
        public double Threshold { get; init; }

        [JsonPropertyName("decision")]
        public string? Decision { get; init; }

        [JsonPropertyName("prediction")]
        public string? Prediction { get; init; }

        [JsonPropertyName("missing_features_count")]
        public int MissingFeaturesCount { get; init; }

        [JsonPropertyName("extra_features_count")]
        public int ExtraFeaturesCount { get; init; }

        [JsonPropertyName("missing_features")]
        public IReadOnlyList<string> MissingFeatures { get; init; } = [];

        [JsonPropertyName("missing_feature_columns")]
        public IReadOnlyList<string>? MissingFeatureColumns { get; init; }

        [JsonPropertyName("extra_features")]
        public IReadOnlyList<string> ExtraFeatures { get; init; } = [];

        [JsonPropertyName("extra_feature_columns")]
        public IReadOnlyList<string>? ExtraFeatureColumns { get; init; }

        [JsonPropertyName("input_feature_count")]
        public int InputFeatureCount { get; init; }

        [JsonPropertyName("feature_count")]
        public int? FeatureCount { get; init; }

        [JsonPropertyName("expected_feature_count")]
        public int ExpectedFeatureCount { get; init; }

        [JsonPropertyName("non_zero_feature_count")]
        public int NonZeroFeatureCount { get; init; }

        [JsonPropertyName("expected_input_columns")]
        public IReadOnlyList<string> ExpectedInputColumns { get; init; } = [];

        [JsonPropertyName("received_feature_columns")]
        public IReadOnlyList<string> ReceivedFeatureColumns { get; init; } = [];

        [JsonPropertyName("all_expected_features_present")]
        public bool AllExpectedFeaturesPresent { get; init; }

        [JsonPropertyName("model_type")]
        public string? ModelType { get; init; }

        [JsonPropertyName("model_loaded")]
        public bool? ModelLoaded { get; init; }

        [JsonPropertyName("silrad_model_loaded")]
        public bool? SilradModelLoaded { get; init; }

        [JsonPropertyName("using_mock_model")]
        public bool UsingMockModel { get; init; }

        public double ResolvedProbability => RansomwareProbability ?? Probability ?? 0;

        public bool ResolvedModelLoaded => SilradModelLoaded ?? ModelLoaded ?? false;
    }
}
