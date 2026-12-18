using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using RansomwareDefense.Agent.Configuration;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;

namespace RansomwareDefense.Agent.Inference;

public sealed class ModelScorerStartupLogger(
    IOptions<AgentOptions> options,
    JsonEventLogger eventLogger,
    FeatureColumnProvider featureColumnProvider,
    ProfileValidationResult profileValidation,
    ILogger<ModelScorerStartupLogger> logger) : IHostedService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private readonly AgentOptions _options = options.Value;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var selected = string.Equals(_options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase)
            ? "REST"
            : "MOCK";
        var featureCount = featureColumnProvider.GetFeatureColumns().Count;
        var modelInfo = string.Equals(selected, "REST", StringComparison.OrdinalIgnoreCase)
            ? await TryReadModelInfoAsync(cancellationToken)
            : null;
        var sysmonLogAvailable = false;
        string? sysmonReason = null;
        if (OperatingSystem.IsWindows())
        {
            sysmonLogAvailable = SysmonEventMonitor.TryCheckLogAvailability(_options.Monitoring.SysmonLogName, out sysmonReason);
        }
        else
        {
            sysmonReason = "Sysmon Event Log monitoring is only available on Windows.";
        }

        Console.WriteLine(
            $"active_profile={profileValidation.ActiveProfile} dryRun={_options.DryRun} " +
            $"sysmon_monitor_enabled={_options.Monitoring.EnableSysmonEventMonitor} " +
            $"file_activity_monitor_enabled={_options.Monitoring.EnableFileActivityMonitor} " +
            $"notifications_enabled={_options.Notifications.EnableConsoleNotifications} " +
            $"response_engine_enabled={_options.Response.EnableResponseEngine}");
        foreach (var warning in profileValidation.Warnings)
        {
            Console.WriteLine($"profile_warning={warning}");
            logger.LogWarning("{ProfileWarning}", warning);
        }

        Console.WriteLine(
            $"selected_model_scorer={selected} rest_endpoint={_options.Model.RestEndpoint} " +
            $"enable_sysmon_event_monitor={_options.Monitoring.EnableSysmonEventMonitor} " +
            $"sysmon_log_available={sysmonLogAvailable} silrad_feature_columns_count={featureCount}");
        if (modelInfo is not null)
        {
            Console.WriteLine(
                $"model_scorer=REST silrad_model_loaded={modelInfo.SilradModelLoaded} " +
                $"using_mock_model={modelInfo.UsingMockModel} model_type={modelInfo.ModelType} " +
                $"api_feature_count={modelInfo.FeatureCount} fallback_enabled={modelInfo.FallbackEnabled}");
        }

        logger.LogInformation(
            "Selected model scorer: {SelectedModelScorer}; REST endpoint: {RestEndpoint}; Sysmon enabled: {SysmonEnabled}; Sysmon log available: {SysmonLogAvailable}; SILRAD feature columns: {FeatureCount}; model info loaded: {ModelInfoLoaded}; using mock model: {UsingMockModel}",
            selected,
            _options.Model.RestEndpoint,
            _options.Monitoring.EnableSysmonEventMonitor,
            sysmonLogAvailable,
            featureCount,
            modelInfo?.SilradModelLoaded,
            modelInfo?.UsingMockModel);

        await eventLogger.WriteAsync(
            "model_scorer_selected",
            new
            {
                selected_model_scorer = selected,
                rest_endpoint = _options.Model.RestEndpoint,
                enable_sysmon_event_monitor = _options.Monitoring.EnableSysmonEventMonitor,
                sysmon_log_name = _options.Monitoring.SysmonLogName,
                sysmon_log_available = sysmonLogAvailable,
                sysmon_log_status = sysmonReason,
                silrad_feature_columns_count = featureCount,
                model_info = modelInfo
            },
            cancellationToken);

        await eventLogger.WriteAsync(
            "configuration_profile_selected",
            new
            {
                active_profile = profileValidation.ActiveProfile,
                dryRun = _options.DryRun,
                sysmon_monitor_enabled = _options.Monitoring.EnableSysmonEventMonitor,
                file_activity_monitor_enabled = _options.Monitoring.EnableFileActivityMonitor,
                notifications_enabled = _options.Notifications.EnableConsoleNotifications,
                response_engine_enabled = _options.Response.EnableResponseEngine,
                profile_warnings = profileValidation.Warnings
            },
            cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private async Task<ModelInfoResponse?> TryReadModelInfoAsync(CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = new Uri(_options.Model.RestEndpoint);
            var uri = new UriBuilder(endpoint)
            {
                Path = "/model-info",
                Query = _options.Model.IsProcessEventModel
                    ? $"representation={_options.Model.InputRepresentation}" : string.Empty
            }.Uri;
            return await HttpClient.GetFromJsonAsync<ModelInfoResponse>(uri, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            logger.LogWarning(exception, "Could not read SILRAD REST /model-info endpoint.");
            return new ModelInfoResponse(
                false,
                null,
                null,
                null,
                0,
                "unavailable",
                true,
                true,
                null,
                [],
                "REST /model-info unavailable",
                false,
                true,
                "deprecated local experiment");
        }
    }

    private sealed record ModelInfoResponse(
        [property: JsonPropertyName("silrad_model_loaded")] bool SilradModelLoaded,
        [property: JsonPropertyName("model_path")] string? ModelPath,
        [property: JsonPropertyName("preprocessor_path")] string? PreprocessorPath,
        [property: JsonPropertyName("feature_columns_path")] string? FeatureColumnsPath,
        [property: JsonPropertyName("feature_count")] int FeatureCount,
        [property: JsonPropertyName("model_type")] string? ModelType,
        [property: JsonPropertyName("using_mock_model")] bool UsingMockModel,
        [property: JsonPropertyName("fallback_enabled")] bool FallbackEnabled,
        [property: JsonPropertyName("loaded_at")] string? LoadedAt,
        [property: JsonPropertyName("expected_input_columns")] IReadOnlyList<string> ExpectedInputColumns,
        [property: JsonPropertyName("load_error")] string? LoadError,
        [property: JsonPropertyName("file_activity_model_enabled")] bool FileActivityModelEnabled,
        [property: JsonPropertyName("file_activity_model_deprecated")] bool FileActivityModelDeprecated,
        [property: JsonPropertyName("file_activity_model_status")] string? FileActivityModelStatus);
}
