using Microsoft.Extensions.Configuration;
using RansomwareDefense.Agent;
using RansomwareDefense.Agent.Configuration;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ConfigurationTests
{
    [Fact]
    public void Appsettings_BindsExpectedAgentOptions()
    {
        var appsettingsPath = FindAgentAppsettings();
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.GetDirectoryName(appsettingsPath)!)
            .AddJsonFile(Path.GetFileName(appsettingsPath), optional: false)
            .Build();

        var options = configuration.Get<AgentOptions>();

        Assert.NotNull(options);
        Assert.True(ProfileValidator.IsKnownProfile(options.Profile));
        Assert.True(options.DryRun);
        Assert.Equal(5, options.MonitoringWindowSeconds);
        Assert.Equal(0.75, options.RiskThresholdWarn);
        Assert.Equal(0.90, options.RiskThresholdBlock);
        Assert.Contains(@"C:\RansomwareDefenseTest", options.WatchDirectories);
        Assert.Equal(@"logs\events.jsonl", options.JsonLogPath);
        Assert.Equal(@"logs\features.csv", options.CsvFeaturePath);
        Assert.Equal(@"logs\detection_report.json", options.DetectionReportPath);
        Assert.Equal(@"logs\test_evaluation_report.json", options.TestEvaluationReportPath);
        Assert.Equal(@"logs\alerts.jsonl", options.AlertsLogPath);
        Assert.Equal(@"logs\alert_report.json", options.AlertReportPath);
        Assert.Equal(@"logs\response_actions.jsonl", options.ResponseActionsLogPath);
        Assert.Equal(@"logs\response_report.json", options.ResponseReportPath);
        Assert.Equal(@"logs\file_activity_model_comparison_report.json", options.FileActivityModelComparisonReportPath);
        Assert.Equal(@"logs\health_status.json", options.HealthStatusPath);
        Assert.Equal(@"logs\controlled_worker_state.json", options.ControlledWorkerStatePath);
        Assert.Equal(@"logs\controlled_encryption_worker_state.json", options.ControlledEncryptionWorkerStatePath);
        Assert.Equal(@"logs\current_scenario_context.json", options.ScenarioContextPath);
        Assert.NotNull(options.TrainingData);
        Assert.Contains(options.TrainingData.Mode, new[] { "Training", "Holdout" });
        Assert.Equal(@"logs\training\file_activity_training_windows.csv", options.TrainingData.TrainingCsvPath);
        Assert.Equal(@"logs\holdout\file_activity_holdout.csv", options.TrainingData.HoldoutCsvPath);
        Assert.Equal(60, options.HealthCheckIntervalSeconds);
        Assert.True(options.Notifications.EnableConsoleNotifications);
        Assert.False(options.Notifications.EnableWindowsToastNotifications);
        Assert.Equal("medium", options.Notifications.MinSeverity);
        Assert.Equal(10, options.Notifications.CooldownSeconds);
        Assert.True(options.Response.DryRun);
        Assert.True(options.Response.EnableResponseEngine);
        Assert.False(options.Response.AllowProcessTermination);
        Assert.False(options.Response.AllowControlledTestTermination);
        Assert.Equal(["RansomwareDefense.SafeWorker"], options.Response.AllowedTestProcessNames);
        Assert.True(options.Attribution.EnableProcessAttribution);
        Assert.Equal(120, options.Attribution.ProcessCacheWindowSeconds);
        Assert.Equal(0.3, options.Attribution.MinConfidenceForReporting);
        Assert.Contains("System", options.Attribution.NeverAttributeProcessNames);
        Assert.Contains("powershell", options.Attribution.LowConfidenceProcessNames);
        Assert.True(options.EnableFileActivityMonitor);
        Assert.True(options.EnableSysmonEventMonitor);
        Assert.Equal("Microsoft-Windows-Sysmon/Operational", options.SysmonLogName);
        Assert.Equal(@"ml-python\models\silrad_feature_columns.json", options.ModelFeatureColumnsPath);
        Assert.True(options.Monitoring.EnableFileActivityMonitor);
        Assert.True(options.Monitoring.EnableSysmonEventMonitor);
        Assert.Equal("Microsoft-Windows-Sysmon/Operational", options.Monitoring.SysmonLogName);
        Assert.Equal("REST", options.Model.Mode);
        Assert.Equal("http://127.0.0.1:8000/predict", options.Model.RestEndpoint);
        Assert.Equal(@"ml-python\models\silrad_feature_columns.json", options.Model.FeatureColumnsPath);
        Assert.True(options.FileActivityModel.EnableFileActivityModel);
        Assert.Equal("http://127.0.0.1:8000/predict-file-activity", options.FileActivityModel.Endpoint);
        Assert.Equal(0.3, options.FileActivityModel.WarnThreshold);
        Assert.Equal(0.7, options.FileActivityModel.BlockThreshold);
        Assert.True(options.FileActivityModel.ReportingOnly);
        Assert.Contains(@"C:\Program Files\Git\", options.SysmonFiltering.IgnoreImages);
        Assert.Contains(@"C:\Users\KomPhone\AppData\Local\Programs\Microsoft VS Code\", options.SysmonFiltering.IgnoreImages);
        Assert.Empty(options.SysmonFiltering.IgnoreEventCodes);
        Assert.Equal([1, 11, 15, 22], options.SysmonFiltering.OnlyEvaluateEventCodes);
        Assert.False(options.SysmonFiltering.LogIgnoredEvents);
    }

    private static string FindAgentAppsettings()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "RansomwareDefense.Agent",
                "appsettings.json");

            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate RansomwareDefense.Agent/appsettings.json.");
    }
}
