namespace RansomwareDefense.Agent;

public sealed class AgentOptions
{
    public string MeasurementStopRequestPath { get; set; } = "";
    public int MeasurementDrainTimeoutSeconds { get; set; } = 120;
    public string Profile { get; set; } = "DemoSafe";

    public bool DryRun { get; set; } = true;

    public MonitoringOptions Monitoring { get; set; } = new();

    public MonitoringScopeOptions MonitoringScope { get; set; } = new();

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

    public int ControlledEncryptionFastBlockThresholdFiles { get; set; } = 5;

    public int ControlledEncryptionFastBlockThresholdEvents { get; set; } = 10;

    public List<string> WatchDirectories { get; set; } = [@"C:\RansomwareDefenseTest"];

    public string TargetDirectory { get; set; } = @"C:\RansomwareDefenseTest";

    public string JsonLogPath { get; set; } = @"logs\events.jsonl";

    public string CsvFeaturePath { get; set; } = @"logs\features.csv";

    public string DetectionReportPath { get; set; } = @"logs\detection_report.json";

    public string TestEvaluationReportPath { get; set; } = @"logs\test_evaluation_report.json";

    public string AlertsLogPath { get; set; } = @"logs\alerts.jsonl";

    public string AlertReportPath { get; set; } = @"logs\alert_report.json";

    public string LoggerDiagnosticsPath { get; set; } = @"logs\logger_diagnostics.json";

    public string ResponseActionsLogPath { get; set; } = @"logs\response_actions.jsonl";

    public string ResponseReportPath { get; set; } = @"logs\response_report.json";

    public string FileActivityModelComparisonReportPath { get; set; } = @"logs\file_activity_model_comparison_report.json";

    public string SilradMlDecisionReportPath { get; set; } = @"logs\silrad_ml_decision_report.json";

    public string SysmonEventCoverageReportPath { get; set; } = @"logs\sysmon_event_coverage_report.json";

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

    public SilradModelOptions SilradModel { get; set; } = new();

    public FileActivityModelOptions FileActivityModel { get; set; } = new();

    public TrainingDataOptions TrainingData { get; set; } = new();
}

public sealed class MonitoringOptions
{
    public bool EnableFileActivityMonitor { get; set; } = true;

    public bool EnableSysmonEventMonitor { get; set; } = false;

    public string SysmonLogName { get; set; } = "Microsoft-Windows-Sysmon/Operational";
}

public sealed class MonitoringScopeOptions
{
    public string Mode { get; set; } = "ProtectedPaths";

    public bool LabOnly { get; set; } = false;

    public bool RequireExplicitProfile { get; set; } = true;

    public List<string> ProtectedPaths { get; set; } = [@"C:\RansomwareDefenseTest"];
}

public sealed class ModelOptions
{
    public string InputRepresentation { get; set; } = "legacy_event_features";

    public bool IsSequenceModel => string.Equals(InputRepresentation, Features.ProcessEventSchema.SequenceRepresentation, StringComparison.Ordinal);

    public bool IsProcessEventModel => IsSequenceModel || string.Equals(InputRepresentation, Features.ProcessEventSchema.Representation, StringComparison.Ordinal);

    public string Mode { get; set; } = "MOCK";

    public string RestEndpoint { get; set; } = "http://127.0.0.1:8000/predict";

    public string FeatureColumnsPath { get; set; } = @"ml-python\models\silrad_feature_columns.json";
}

public sealed class SilradModelOptions
{
    public static readonly int[] DefaultScoredEventCodes = [1, 7, 10, 11, 12, 13, 17, 22, 23, 25];

    public bool Enabled { get; set; } = true;

    public string DecisionMode { get; set; } = "ReportingOnly";

    public double WarnThreshold { get; set; } = 0.4;

    public double BlockThreshold { get; set; } = 0.6;

    public bool PrimaryModel { get; set; } = true;

    public List<int> ScoredEventCodes { get; set; } = [.. DefaultScoredEventCodes];

    public SilradRestOptions Rest { get; set; } = new();

    public SilradAggregationOptions Aggregation { get; set; } = new();
}

public sealed class SilradRestOptions
{
    public int MaxConcurrentPredictions { get; set; } = 4;

    public int RequestTimeoutSeconds { get; set; } = 5;

    public int RetryCount { get; set; } = 2;
}

public sealed class SilradAggregationOptions
{
    public bool Enabled { get; set; } = true;

    public bool EnforcementEnabled { get; set; } = false;

    public List<string> EnforcementProfiles { get; set; } = ["ControlledEncryptionDemo"];

    public string BlockAction { get; set; } = "ControlledTestProcessTermination";

    public bool RequireSafetyMarker { get; set; } = true;

    public List<string> AllowedProcessNames { get; set; } =
    [
        "RansomwareDefense.SafeWorker",
        "RansomwareDefense.SafeSimulator"
    ];

    public int WindowSeconds { get; set; } = 5;

    public int EvaluationIntervalMs { get; set; } = 1000;

    public int MinEvents { get; set; } = 20;

    public int MinFileEventsForEarlyBlock { get; set; } = 20;

    public bool EarlyBlockEnabled { get; set; } = false;

    public double WarnScoreThreshold { get; set; } = 0.45;

    public double BlockScoreThreshold { get; set; } = 0.70;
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

    public string AllowedTerminationProcessName { get; set; } = "RansomwareDefense.SafeWorker";

    public List<string> NeverKillProcessNames { get; set; } =
    [
        "System",
        "Idle",
        "Registry",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "winlogon.exe",
        "services.exe",
        "lsass.exe",
        "svchost.exe",
        "explorer.exe",
        "dwm.exe",
        "fontdrvhost.exe",
        "WUDFHost.exe",
        "MsMpEng.exe",
        "SecurityHealthService.exe",
        "powershell.exe",
        "pwsh.exe",
        "cmd.exe"
    ];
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
