using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Logging;

public sealed class FileActivityTrainingLogger(IOptions<AgentOptions> options)
{
    public const string Header =
        "timestamp,run_id,scenario,scenario_type,label,expected_result,window_seconds,file_create_count,file_change_count,file_delete_count,file_rename_count,total_file_events,unique_extensions_count,unique_directories_count,estimated_write_intensity,process_count_started,heuristic_decision,heuristic_reason,heuristic_category,source_profile,encryption_used,encrypted_extension_count,extension_change_count,created_encrypted_file_count,original_to_encrypted_rename_count,high_entropy_write_indicator";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly AgentOptions _options = options.Value;
    private readonly TrainingDataOptions _trainingData = options.Value.TrainingData ?? new TrainingDataOptions();

    public async Task WriteAsync(
        FeatureVector features,
        ModelScore heuristicScore,
        ResponsePolicyResult policyResult,
        CancellationToken cancellationToken = default)
    {
        var trainingPath = ResolveTrainingPath();
        if (string.IsNullOrWhiteSpace(trainingPath))
        {
            return;
        }

        var path = Path.GetFullPath(trainingPath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var context = ReadScenarioContext(features);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            var shouldWriteHeader = !File.Exists(path) || new FileInfo(path).Length == 0;
            await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            await using var writer = new StreamWriter(stream);

            if (shouldWriteHeader)
            {
                await writer.WriteLineAsync(Header);
            }

            var values = new[]
            {
                features.window_end.ToString("O", CultureInfo.InvariantCulture),
                context.RunId,
                context.Scenario,
                context.ScenarioType,
                context.Label?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                context.ExpectedResult,
                features.WindowSeconds.ToString(CultureInfo.InvariantCulture),
                features.created_count.ToString(CultureInfo.InvariantCulture),
                features.changed_count.ToString(CultureInfo.InvariantCulture),
                features.deleted_count.ToString(CultureInfo.InvariantCulture),
                features.renamed_count.ToString(CultureInfo.InvariantCulture),
                features.total_events.ToString(CultureInfo.InvariantCulture),
                features.unique_extension_count.ToString(CultureInfo.InvariantCulture),
                features.unique_directory_count.ToString(CultureInfo.InvariantCulture),
                features.estimated_write_intensity.ToString(CultureInfo.InvariantCulture),
                features.process_count_started.ToString(CultureInfo.InvariantCulture),
                policyResult.Decision.ToString().ToLowerInvariant(),
                heuristicScore.Reason,
                Categorize(heuristicScore),
                _options.Profile,
                IsEncryptionScenario(context, features).ToString().ToLowerInvariant(),
                features.ContextAnalysis.EncryptedExtensionCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.ExtensionChangeCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.CreatedEncryptedFileCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.OriginalToEncryptedRenameCount.ToString(CultureInfo.InvariantCulture),
                features.ContextAnalysis.HighEntropyWriteIndicator.ToString(CultureInfo.InvariantCulture)
            };

            await writer.WriteLineAsync(string.Join(",", values.Select(EscapeCsv)));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static bool IsEncryptionScenario(
        ScenarioContextRecord context,
        FeatureVector features)
    {
        return string.Equals(context.Scenario, "controlled-real-encryption", StringComparison.OrdinalIgnoreCase)
            || features.ContextAnalysis.EncryptedExtensionCount > 0
            || features.ContextAnalysis.CreatedEncryptedFileCount > 0
            || features.ContextAnalysis.OriginalToEncryptedRenameCount > 0;
    }

    private string? ResolveTrainingPath()
    {
        var mode = _trainingData.Mode?.Trim();
        if (string.Equals(mode, "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(mode, "Holdout", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(_trainingData.HoldoutCsvPath))
            {
                return _trainingData.HoldoutCsvPath;
            }
        }

        return _trainingData.TrainingCsvPath;
    }

    private ScenarioContextRecord ReadScenarioContext(FeatureVector features)
    {
        var path = Path.GetFullPath(_options.ScenarioContextPath);
        if (!File.Exists(path))
        {
            return ScenarioContextRecord.Unknown;
        }

        try
        {
            var context = JsonSerializer.Deserialize<ScenarioContextRecord>(
                File.ReadAllText(path),
                SerializerOptions);
            if (context is null)
            {
                return ScenarioContextRecord.Unknown;
            }

            if (context.StartedAt is { } startedAt &&
                features.window_end < startedAt.AddSeconds(-2))
            {
                return ScenarioContextRecord.Unknown;
            }

            if (context.FinishedAt is { } finishedAt)
            {
                var graceSeconds = Math.Max(10, _options.MonitoringWindowSeconds * 2);
                if (features.window_start > finishedAt.AddSeconds(graceSeconds))
                {
                    return ScenarioContextRecord.Unknown;
                }
            }

            return context;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return ScenarioContextRecord.Unknown;
        }
    }

    private static string Categorize(ModelScore score)
    {
        if (!string.IsNullOrWhiteSpace(score.HeuristicCategory))
        {
            return score.HeuristicCategory;
        }

        var reason = score.Reason.ToLowerInvariant();
        if (reason.Contains("backup-like", StringComparison.OrdinalIgnoreCase))
        {
            return "backup_like";
        }

        if (reason.Contains("rename", StringComparison.OrdinalIgnoreCase))
        {
            return "mass_rename";
        }

        if (reason.Contains("delete", StringComparison.OrdinalIgnoreCase))
        {
            return "mass_delete";
        }

        if (reason.Contains("change", StringComparison.OrdinalIgnoreCase))
        {
            return "mass_change";
        }

        if (reason.Contains("write intensity", StringComparison.OrdinalIgnoreCase))
        {
            return "write_intensity";
        }

        return score.SuggestedDecision?.ToLowerInvariant() ?? "unknown";
    }

    private static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;
        if (!text.Contains(',') && !text.Contains('"') && !text.Contains('\n') && !text.Contains('\r'))
        {
            return text;
        }

        return $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}

public sealed record ScenarioContextRecord(
    [property: JsonPropertyName("run_id")] string RunId,
    [property: JsonPropertyName("scenario")] string Scenario,
    [property: JsonPropertyName("scenario_type")] string ScenarioType,
    [property: JsonPropertyName("label")] int? Label,
    [property: JsonPropertyName("expected_result")] string ExpectedResult,
    [property: JsonPropertyName("started_at")] DateTimeOffset? StartedAt,
    [property: JsonPropertyName("finished_at")] DateTimeOffset? FinishedAt,
    [property: JsonPropertyName("target_directory")] string? TargetDirectory)
{
    public static ScenarioContextRecord Unknown { get; } = new(
        "unknown",
        "unknown",
        "unknown",
        null,
        "unknown",
        null,
        null,
        null);
}
