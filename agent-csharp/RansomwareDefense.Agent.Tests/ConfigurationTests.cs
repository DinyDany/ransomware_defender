using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent;
using RansomwareDefense.Agent.Configuration;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ConfigurationTests
{
    [Fact]
    public void ExplicitDirectoriesReplaceDefaultsInRegisteredAgent()
    {
        const string folder = @"C:\IsolatedMeasurement\test-files";
        var config = new ConfigurationBuilder().SetBasePath(FindAgentDirectory())
            .AddJsonFile("appsettings.json").AddJsonFile("appsettings.DemoSafe.json")
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["WatchDirectories:0"] = folder, ["MonitoringScope:ProtectedPaths:0"] = folder
            }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRansomwareDefenseAgentServices(config);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AgentOptions>>().Value;
        Assert.Equal(folder, Assert.Single(options.WatchDirectories));
        Assert.Equal(folder, Assert.Single(options.MonitoringScope.ProtectedPaths));
    }

    [Theory]
    [InlineData("SilradProcessEvents", true)]
    [InlineData("SilradProcessEventsEnforced", false)]
    public void ProcessProfiles_BindEffectiveConfigurationAndResolveDetector(string profile, bool dryRun)
    {
        var configuration = new ConfigurationBuilder().SetBasePath(FindAgentDirectory())
            .AddJsonFile("appsettings.json").AddJsonFile($"appsettings.{profile}.json").Build();
        var options = configuration.Get<AgentOptions>()!;
        new ProfileValidator().Validate(options);
        Assert.True(options.Model.IsProcessEventModel);
        Assert.Equal(dryRun, options.DryRun);
        Assert.Equal(dryRun, options.Response.DryRun);
        Assert.False(options.EnableFileActivityMonitor);
        Assert.False(options.SilradModel.Aggregation.Enabled);
        Assert.Contains("silrad_process_events", options.JsonLogPath);
        Assert.True(options.MonitoringScope.LabOnly);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRansomwareDefenseAgentServices(configuration);
        using var provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<SilradProcessEventDetector>());
    }

    [Fact]
    public void Appsettings_BindsExpectedAgentOptions()
    {
        var options = LoadAgentOptions("appsettings.json");

        Assert.NotNull(options);
        Assert.True(ProfileValidator.IsKnownProfile(options.Profile));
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
        Assert.True(options.Response.EnableResponseEngine);
        Assert.False(options.Response.AllowProcessTermination);
        AssertSafetySettingsForProfile(options);
        Assert.True(options.Attribution.EnableProcessAttribution);
        Assert.Equal(120, options.Attribution.ProcessCacheWindowSeconds);
        Assert.Equal(0.3, options.Attribution.MinConfidenceForReporting);
        Assert.Contains("System", options.Attribution.NeverAttributeProcessNames);
        Assert.Contains("powershell", options.Attribution.LowConfidenceProcessNames);
        Assert.False(options.EnableFileActivityMonitor);
        Assert.True(options.EnableSysmonEventMonitor);
        Assert.Equal("Microsoft-Windows-Sysmon/Operational", options.SysmonLogName);
        Assert.Equal(@"ml-python\models\silrad_feature_columns.json", options.ModelFeatureColumnsPath);
        Assert.False(options.Monitoring.EnableFileActivityMonitor);
        Assert.True(options.Monitoring.EnableSysmonEventMonitor);
        Assert.Equal("Microsoft-Windows-Sysmon/Operational", options.Monitoring.SysmonLogName);
        Assert.Equal("REST", options.Model.Mode);
        Assert.Equal("http://127.0.0.1:8000/predict", options.Model.RestEndpoint);
        Assert.Equal(@"ml-python\models\silrad_feature_columns.json", options.Model.FeatureColumnsPath);
        Assert.False(options.FileActivityModel.EnableFileActivityModel);
        Assert.Equal("http://127.0.0.1:8000/predict-file-activity", options.FileActivityModel.Endpoint);
        Assert.Equal(0.3, options.FileActivityModel.WarnThreshold);
        Assert.Equal(0.7, options.FileActivityModel.BlockThreshold);
        Assert.True(options.FileActivityModel.ReportingOnly);
        Assert.NotNull(options.SysmonFiltering.IgnoreImages);
        Assert.NotNull(options.SysmonFiltering.IgnoreEventCodes);
        Assert.NotNull(options.SysmonFiltering.OnlyEvaluateEventCodes);
    }

    [Fact]
    public void DemoSafeProfile_HasDryRunTrue()
    {
        var options = LoadAgentOptions("appsettings.DemoSafe.json");

        Assert.Equal("DemoSafe", options.Profile);
        Assert.True(options.DryRun);
        Assert.True(options.Response.DryRun);
        Assert.False(options.Response.AllowProcessTermination);
        Assert.False(options.Response.AllowControlledTestTermination);
        Assert.Contains("RansomwareDefense.SafeWorker", options.Response.AllowedTestProcessNames);
    }

    [Fact]
    public void ControlledEncryptionDemoProfile_HasDryRunFalseAndSafeWorkerOnlyControlledTermination()
    {
        var options = LoadAgentOptions("appsettings.ControlledEncryptionDemo.json");

        Assert.Equal("ControlledEncryptionDemo", options.Profile);
        Assert.False(options.DryRun);
        Assert.False(options.Response.DryRun);
        Assert.False(options.Response.AllowProcessTermination);
        Assert.True(options.Response.AllowControlledTestTermination);
        Assert.Equal("RansomwareDefense.SafeWorker", options.Response.AllowedTerminationProcessName);
        Assert.Equal(["RansomwareDefense.SafeWorker"], options.Response.AllowedTestProcessNames);
        Assert.Equal(@"C:\RansomwareDefenseTest", options.TargetDirectory);
    }

    [Fact]
    public void UnknownActiveProfile_FallsBackToDemoSafeWithWarning()
    {
        var options = new AgentOptions
        {
            Profile = "UnknownProfile",
            DryRun = false,
            Response =
            {
                DryRun = false,
                AllowProcessTermination = true,
                AllowControlledTestTermination = true,
                AllowedTestProcessNames = ["RansomwareDefense.SafeWorker"]
            }
        };

        var result = new ProfileValidator().Validate(options);

        Assert.Equal("DemoSafe", result.ActiveProfile);
        Assert.Equal("DemoSafe", options.Profile);
        Assert.True(options.DryRun);
        Assert.True(options.Response.DryRun);
        Assert.False(options.Response.AllowProcessTermination);
        Assert.False(options.Response.AllowControlledTestTermination);
        Assert.Contains(result.Warnings, warning => warning.Contains("Unknown profile 'UnknownProfile'", StringComparison.Ordinal));
    }

    private static void AssertSafetySettingsForProfile(AgentOptions options)
    {
        switch (options.Profile)
        {
            case "DemoSafe":
                Assert.True(options.DryRun);
                Assert.True(options.Response.DryRun);
                Assert.False(options.Response.AllowControlledTestTermination);
                break;
            case "ControlledEncryptionDemo":
                Assert.False(options.DryRun);
                Assert.False(options.Response.DryRun);
                Assert.True(options.Response.AllowControlledTestTermination);
                Assert.Equal(@"C:\RansomwareDefenseTest", options.TargetDirectory);
                Assert.Equal("RansomwareDefense.SafeWorker", options.Response.AllowedTerminationProcessName);
                Assert.Equal(["RansomwareDefense.SafeWorker"], options.Response.AllowedTestProcessNames);
                break;
            case "ControlledTerminationDemo":
                Assert.False(options.Response.DryRun);
                Assert.True(options.Response.AllowControlledTestTermination);
                Assert.Equal("RansomwareDefense.SafeWorker", options.Response.AllowedTerminationProcessName);
                Assert.Equal(["RansomwareDefense.SafeWorker"], options.Response.AllowedTestProcessNames);
                break;
            default:
                Assert.True(options.DryRun);
                Assert.True(options.Response.DryRun);
                Assert.False(options.Response.AllowControlledTestTermination);
                break;
        }

        Assert.False(options.Response.AllowProcessTermination);
    }

    private static AgentOptions LoadAgentOptions(string fileName)
    {
        var agentDirectory = FindAgentDirectory();
        var configuration = new ConfigurationBuilder()
            .SetBasePath(agentDirectory)
            .AddJsonFile(fileName, optional: false)
            .Build();

        var options = configuration.Get<AgentOptions>();
        Assert.NotNull(options);
        return options;
    }

    private static string FindAgentDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidates = new[]
            {
                Path.Combine(directory.FullName, "RansomwareDefense.Agent", "appsettings.json"),
                Path.Combine(directory.FullName, "agent-csharp", "RansomwareDefense.Agent", "appsettings.json")
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return Path.GetDirectoryName(candidate)!;
                }
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate RansomwareDefense.Agent/appsettings.json.");
    }
}
