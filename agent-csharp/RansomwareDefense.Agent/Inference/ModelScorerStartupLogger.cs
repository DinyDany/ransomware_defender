using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    private readonly AgentOptions _options = options.Value;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var selected = string.Equals(_options.Model.Mode, "REST", StringComparison.OrdinalIgnoreCase)
            ? "REST"
            : "MOCK";
        var featureCount = featureColumnProvider.GetFeatureColumns().Count;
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
        logger.LogInformation(
            "Selected model scorer: {SelectedModelScorer}; REST endpoint: {RestEndpoint}; Sysmon enabled: {SysmonEnabled}; Sysmon log available: {SysmonLogAvailable}; SILRAD feature columns: {FeatureCount}",
            selected,
            _options.Model.RestEndpoint,
            _options.Monitoring.EnableSysmonEventMonitor,
            sysmonLogAvailable,
            featureCount);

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
                silrad_feature_columns_count = featureCount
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
}
