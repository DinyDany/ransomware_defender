using System.Text.Json.Serialization;

namespace RansomwareDefense.Agent.Health;

public sealed record HealthCheckRecord(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("overall_status")] string OverallStatus,
    [property: JsonPropertyName("active_profile")] string ActiveProfile,
    [property: JsonPropertyName("profile_warnings")] IReadOnlyList<string> ProfileWarnings,
    [property: JsonPropertyName("python_api_available")] bool PythonApiAvailable,
    [property: JsonPropertyName("python_api_health_status")] string PythonApiHealthStatus,
    [property: JsonPropertyName("model_mode")] string ModelMode,
    [property: JsonPropertyName("rest_endpoint")] string RestEndpoint,
    [property: JsonPropertyName("sysmon_log_available")] bool SysmonLogAvailable,
    [property: JsonPropertyName("enable_sysmon_event_monitor")] bool EnableSysmonEventMonitor,
    [property: JsonPropertyName("enable_file_activity_monitor")] bool EnableFileActivityMonitor,
    [property: JsonPropertyName("dry_run")] bool DryRun,
    [property: JsonPropertyName("response_engine_enabled")] bool ResponseEngineEnabled,
    [property: JsonPropertyName("allow_process_termination")] bool AllowProcessTermination,
    [property: JsonPropertyName("process_attribution_enabled")] bool ProcessAttributionEnabled,
    [property: JsonPropertyName("process_cache_size")] int ProcessCacheSize,
    [property: JsonPropertyName("attribution_mode")] string AttributionMode,
    [property: JsonPropertyName("feature_columns_loaded")] bool FeatureColumnsLoaded,
    [property: JsonPropertyName("feature_column_count")] int FeatureColumnCount,
    [property: JsonPropertyName("logs_directory_writable")] bool LogsDirectoryWritable,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings)
{
    [JsonPropertyName("collection_health")]
    public object? CollectionHealth { get; init; }
}
