using System.Text.Json.Serialization;

namespace RansomwareDefense.Agent.Attribution;

public sealed record ProcessAttributionCandidate(
    [property: JsonPropertyName("process_id")] int? ProcessId,
    [property: JsonPropertyName("process_name")] string? ProcessName,
    [property: JsonPropertyName("image_path")] string? ImagePath,
    [property: JsonPropertyName("command_line")] string? CommandLine,
    [property: JsonPropertyName("parent_process_id")] int? ParentProcessId,
    [property: JsonPropertyName("parent_image_path")] string? ParentImagePath,
    [property: JsonPropertyName("first_seen_utc")] DateTimeOffset? FirstSeenUtc,
    [property: JsonPropertyName("last_seen_utc")] DateTimeOffset? LastSeenUtc,
    [property: JsonPropertyName("attribution_score")] double AttributionScore,
    [property: JsonPropertyName("attribution_reason")] string AttributionReason,
    [property: JsonPropertyName("source")] string Source);
