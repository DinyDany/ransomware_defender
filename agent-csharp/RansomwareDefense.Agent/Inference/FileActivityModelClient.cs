using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Inference;

public sealed class FileActivityModelClient(
    IOptions<AgentOptions> options,
    ILogger<FileActivityModelClient> logger)
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private readonly AgentOptions _options = options.Value;

    public async Task<FileActivityModelPrediction?> PredictAsync(
        FeatureVector features,
        CancellationToken cancellationToken = default)
    {
        if (!_options.FileActivityModel.EnableFileActivityModel)
        {
            return null;
        }

        try
        {
            var request = new FileActivityPredictRequest(
                features.WindowSeconds,
                features.created_count,
                features.changed_count,
                features.deleted_count,
                features.renamed_count,
                features.total_events,
                features.unique_extension_count,
                features.unique_directory_count,
                features.estimated_write_intensity,
                features.process_count_started,
                features.ContextAnalysis.EncryptedExtensionCount,
                features.ContextAnalysis.EncryptedExtensionRatio,
                features.ContextAnalysis.HighEntropyWriteIndicator,
                features.ContextAnalysis.ExtensionChangeCount,
                features.ContextAnalysis.ExtensionChangeRatio,
                features.ContextAnalysis.RapidContentRewriteCount,
                features.ContextAnalysis.CreatedEncryptedFileCount,
                features.ContextAnalysis.OriginalToEncryptedRenameCount);

            var response = await HttpClient.PostAsJsonAsync(
                _options.FileActivityModel.Endpoint,
                request,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var error = $"endpoint returned HTTP {(int)response.StatusCode}";
                logger.LogWarning(
                    "File activity ML endpoint returned {StatusCode}. Prediction is unavailable.",
                    response.StatusCode);
                return FileActivityModelPrediction.Unavailable(
                    error,
                    _options.FileActivityModel.Endpoint,
                    _options.FileActivityModel.ReportingOnly);
            }

            var result = await response.Content.ReadFromJsonAsync<FileActivityPredictResponse>(
                cancellationToken: cancellationToken);
            if (result is null)
            {
                return FileActivityModelPrediction.Unavailable(
                    "empty response",
                    _options.FileActivityModel.Endpoint,
                    _options.FileActivityModel.ReportingOnly);
            }

            return new FileActivityModelPrediction(
                result.ModelAvailable,
                result.SuspiciousProbability,
                result.Threshold,
                result.Decision,
                result.ModelName,
                null,
                _options.FileActivityModel.ReportingOnly,
                _options.FileActivityModel.Endpoint);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            logger.LogWarning(exception, "File activity ML endpoint is unavailable.");
            return FileActivityModelPrediction.Unavailable(
                exception.GetType().Name,
                _options.FileActivityModel.Endpoint,
                _options.FileActivityModel.ReportingOnly);
        }
    }

    private sealed record FileActivityPredictRequest(
        [property: JsonPropertyName("window_seconds")] double WindowSeconds,
        [property: JsonPropertyName("file_create_count")] int FileCreateCount,
        [property: JsonPropertyName("file_change_count")] int FileChangeCount,
        [property: JsonPropertyName("file_delete_count")] int FileDeleteCount,
        [property: JsonPropertyName("file_rename_count")] int FileRenameCount,
        [property: JsonPropertyName("total_file_events")] int TotalFileEvents,
        [property: JsonPropertyName("unique_extensions_count")] int UniqueExtensionsCount,
        [property: JsonPropertyName("unique_directories_count")] int UniqueDirectoriesCount,
        [property: JsonPropertyName("estimated_write_intensity")] double EstimatedWriteIntensity,
        [property: JsonPropertyName("process_count_started")] int ProcessCountStarted,
        [property: JsonPropertyName("encrypted_extension_count")] int EncryptedExtensionCount,
        [property: JsonPropertyName("encrypted_extension_ratio")] double EncryptedExtensionRatio,
        [property: JsonPropertyName("high_entropy_write_indicator")] int HighEntropyWriteIndicator,
        [property: JsonPropertyName("extension_change_count")] int ExtensionChangeCount,
        [property: JsonPropertyName("extension_change_ratio")] double ExtensionChangeRatio,
        [property: JsonPropertyName("rapid_content_rewrite_count")] int RapidContentRewriteCount,
        [property: JsonPropertyName("created_encrypted_file_count")] int CreatedEncryptedFileCount,
        [property: JsonPropertyName("original_to_encrypted_rename_count")] int OriginalToEncryptedRenameCount);

    private sealed record FileActivityPredictResponse(
        [property: JsonPropertyName("suspicious_probability")] double? SuspiciousProbability,
        [property: JsonPropertyName("threshold")] double? Threshold,
        [property: JsonPropertyName("decision")] string Decision,
        [property: JsonPropertyName("model_name")] string ModelName,
        [property: JsonPropertyName("model_available")] bool ModelAvailable);
}

public sealed record FileActivityModelPrediction(
    bool ModelAvailable,
    double? SuspiciousProbability,
    double? Threshold,
    string Decision,
    string ModelName,
    string? Error,
    bool ReportingOnly,
    string Endpoint)
{
    public static FileActivityModelPrediction Unavailable(
        string? error = null,
        string endpoint = "",
        bool reportingOnly = true)
    {
        return new FileActivityModelPrediction(
            false,
            null,
            null,
            "unavailable",
            "file_activity_window_model",
            error ?? "model unavailable",
            reportingOnly,
            endpoint);
    }
}

public sealed record FileActivityDecisionComparison(
    string HeuristicDecision,
    string? MlDecision,
    bool? DecisionAgreement,
    string DecisionDisagreementType)
{
    public static FileActivityDecisionComparison From(
        RansomwareDefense.Agent.Response.ResponseDecision heuristicDecision,
        FileActivityModelPrediction? prediction)
    {
        var heuristic = heuristicDecision.ToString().ToLowerInvariant();
        if (prediction is null || !prediction.ModelAvailable)
        {
            return new FileActivityDecisionComparison(
                heuristic,
                prediction?.Decision,
                null,
                "model_unavailable");
        }

        var ml = NormalizeDecision(prediction.Decision);
        if (string.Equals(heuristic, ml, StringComparison.OrdinalIgnoreCase))
        {
            return new FileActivityDecisionComparison(heuristic, ml, true, "none");
        }

        return new FileActivityDecisionComparison(
            heuristic,
            ml,
            false,
            DecisionRank(ml) > DecisionRank(heuristic)
                ? "ml_higher"
                : "heuristic_higher");
    }

    private static string NormalizeDecision(string? decision)
    {
        return string.IsNullOrWhiteSpace(decision)
            ? "unavailable"
            : decision.Trim().ToLowerInvariant();
    }

    private static int DecisionRank(string decision)
    {
        return decision.ToLowerInvariant() switch
        {
            "block" => 2,
            "warn" => 1,
            "allow" => 0,
            _ => -1
        };
    }
}
