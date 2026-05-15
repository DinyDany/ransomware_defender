namespace RansomwareDefense.Agent;

public sealed class AgentOptions
{
    public string Profile { get; set; } = "DemoSafe";

    public bool DryRun { get; set; } = true;

    public MonitoringOptions Monitoring { get; set; } = new();

    public bool EnableFileActivityMonitor
    {
        get => Monitoring.EnableFileActivityMonitor;
        set => Monitoring.EnableFileActivityMonitor = value;
    }

    public bool EnableSysmonEventMonitor
    {
        get => Monitoring.EnableSysmonEventMonitor;
        set => Monitoring.EnableSysmonEventMonitor = value;
    }

    public int MonitoringWindowSeconds { get; set; } = 5;

    public double RiskThresholdWarn { get; set; } = 0.75;

    public double RiskThresholdBlock { get; set; } = 0.90;

    public List<string> WatchDirectories { get; set; } = [@"C:\RansomwareDefenseTest"];

    public string JsonLogPath { get; set; } = @"logs\events.jsonl";

    public string CsvFeaturePath { get; set; } = @"logs\features.csv";

    public string DetectionReportPath { get; set; } = @"logs\detection_report.json";

    public string TestEvaluationReportPath { get; set; } = @"logs\test_evaluation_report.json";

    public string AlertsLogPath { get; set; } = @"logs\alerts.jsonl";

    public string AlertReportPath { get; set; } = @"logs\alert_report.json";

    public string ResponseActionsLogPath { get; set; } = @"logs\response_actions.jsonl";

    public string ResponseReportPath { get; set; } = @"logs\response_report.json";

    public string FileActivityModelComparisonReportPath { get; set; } = @"logs\file_activity_model_comparison_report.json";

    public string HealthStatusPath { get; set; } = @"logs\health_status.json";

    public string ControlledWorkerStatePath { get; set; } = @"logs\controlled_worker_state.json";

    public string ControlledEncryptionWorkerStatePath { get; set; } = @"logs\controlled_encryption_worker_state.json";

    public string ScenarioContextPath { get; set; } = @"logs\current_scenario_context.json";

    public int HealthCheckIntervalSeconds { get; set; } = 60;

    public NotificationOptions Notifications { get; set; } = new();

    public ResponseOptions Response { get; set; } = new();

    public AttributionOptions Attribution { get; set; } = new();

    public SysmonFilteringOptions SysmonFiltering { get; set; } = new();

    public string SysmonLogName
    {
        get => Monitoring.SysmonLogName;
        set => Monitoring.SysmonLogName = value;
    }

    public string ModelFeatureColumnsPath
    {
        get => Model.FeatureColumnsPath;
        set => Model.FeatureColumnsPath = value;
    }

    public ModelOptions Model { get; set; } = new();

    public FileActivityModelOptions FileActivityModel { get; set; } = new();

    public TrainingDataOptions TrainingData { get; set; } = new();
}

public sealed class MonitoringOptions
{
    public bool EnableFileActivityMonitor { get; set; } = true;

    public bool EnableSysmonEventMonitor { get; set; } = false;

    public string SysmonLogName { get; set; } = "Microsoft-Windows-Sysmon/Operational";
}

public sealed class ModelOptions
{
    public string Mode { get; set; } = "MOCK";

    public string RestEndpoint { get; set; } = "http://127.0.0.1:8000/predict";

    public string FeatureColumnsPath { get; set; } = @"ml-python\models\silrad_feature_columns.json";
}

public sealed class FileActivityModelOptions
{
    public bool EnableFileActivityModel { get; set; } = false;

    public string Endpoint { get; set; } = "http://127.0.0.1:8000/predict-file-activity";

    public double WarnThreshold { get; set; } = 0.3;

    public double BlockThreshold { get; set; } = 0.7;

    public bool ReportingOnly { get; set; } = true;
}

public sealed class TrainingDataOptions
{
    public string Mode { get; set; } = "Training";

    public string TrainingCsvPath { get; set; } = @"logs\training\file_activity_training_windows.csv";

    public string HoldoutCsvPath { get; set; } = @"logs\holdout\file_activity_holdout.csv";
}

public sealed class SysmonFilteringOptions
{
    public List<string> IgnoreImages { get; set; } = [];

    public List<int> IgnoreEventCodes { get; set; } = [];

    public List<int> OnlyEvaluateEventCodes { get; set; } = [];

    public bool LogIgnoredEvents { get; set; } = false;
}

public sealed class NotificationOptions
{
    public bool EnableConsoleNotifications { get; set; } = true;

    public bool EnableWindowsToastNotifications { get; set; } = false;

    public string MinSeverity { get; set; } = "medium";

    public int CooldownSeconds { get; set; } = 10;
}

public sealed class ResponseOptions
{
    public bool DryRun { get; set; } = true;

    public bool EnableResponseEngine { get; set; } = true;

    public bool AllowProcessTermination { get; set; } = false;

    public bool AllowControlledTestTermination { get; set; } = false;

    public List<string> AllowedTestProcessNames { get; set; } = [];
}

public sealed class AttributionOptions
{
    public bool EnableProcessAttribution { get; set; } = true;

    public int ProcessCacheWindowSeconds { get; set; } = 120;

    public double MinConfidenceForReporting { get; set; } = 0.3;

    public List<string> NeverAttributeProcessNames { get; set; } =
    [
        "System",
        "Idle",
        "csrss",
        "wininit",
        "services",
        "lsass"
    ];

    public List<string> LowConfidenceProcessNames { get; set; } =
    [
        "chrome",
        "Code",
        "powershell",
        "cmd",
        "git",
        "conhost"
    ];
}
