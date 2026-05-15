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
        Timeout = TimeSpan.FromSeconds(5)
    };

    private readonly AgentOptions _options = options.Value;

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
        var payload = features.ToDictionary(pair => pair.Key, pair => (object)pair.Value, StringComparer.Ordinal);
        var score = ScoreSilradFeatures(payload);
        return score with
        {
            Source = score.Source switch
            {
                "REST" => "REST_SYSMON",
                "MOCK_FALLBACK" => "MOCK_FALLBACK_SYSMON",
                _ => score.Source
            }
        };
    }

    private ModelScore ScoreSilradFeatures(Dictionary<string, object> features)
    {
        try
        {
            var payload = new PredictRequest(features);
            var response = HttpClient.PostAsJsonAsync(_options.Model.RestEndpoint, payload)
                .GetAwaiter()
                .GetResult();

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("REST model API returned {StatusCode}. Falling back to mock scorer.", response.StatusCode);
                return RestUnavailableScore($"REST model API returned {response.StatusCode}.");
            }

            var result = response.Content.ReadFromJsonAsync<PredictResponse>()
                .GetAwaiter()
                .GetResult();

            if (result is null)
            {
                logger.LogWarning("REST model API returned an empty response. Falling back to mock scorer.");
                return RestUnavailableScore("REST model API returned an empty response.");
            }

            var adjustedRiskScore = string.Equals(result.Decision, "block", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(result.RansomwareProbability, _options.RiskThresholdBlock)
                : result.RansomwareProbability;

            return new ModelScore(
                adjustedRiskScore,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"REST model decision={result.Decision}, probability={result.RansomwareProbability:F4}, threshold={result.Threshold:F2}"),
                result.Decision,
                Source: "REST",
                RansomwareProbability: result.RansomwareProbability,
                Threshold: result.Threshold,
                MissingFeaturesCount: result.MissingFeaturesCount,
                ExtraFeaturesCount: result.ExtraFeaturesCount);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "REST model API is unavailable. Falling back to mock scorer.");
            return RestUnavailableScore("REST model API is unavailable.");
        }
    }

    private static ModelScore RestUnavailableScore(string reason)
    {
        return new ModelScore(
            0.1,
            reason,
            "allow",
            Source: "MOCK_FALLBACK",
            RansomwareProbability: null,
            Threshold: null,
            MissingFeaturesCount: null,
            ExtraFeaturesCount: null);
    }

    private sealed record PredictRequest(Dictionary<string, object> Features);

    private sealed record PredictResponse(
        [property: JsonPropertyName("ransomware_probability")] double RansomwareProbability,
        [property: JsonPropertyName("threshold")] double Threshold,
        [property: JsonPropertyName("decision")] string Decision,
        [property: JsonPropertyName("missing_features_count")] int MissingFeaturesCount,
        [property: JsonPropertyName("extra_features_count")] int ExtraFeaturesCount);
}
