namespace RansomwareDefense.Agent.Monitoring;

public sealed record SysmonEventRecord
{
    public int EventCode { get; init; }

    public string EventType { get; init; } = string.Empty;

    public string Image { get; init; } = string.Empty;

    public string CommandLine { get; init; } = string.Empty;

    public string Company { get; init; } = string.Empty;

    public string CurrentDirectory { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public string Details { get; init; } = string.Empty;

    public string GrantedAccess { get; init; } = string.Empty;

    public string ImageLoaded { get; init; } = string.Empty;

    public string IntegrityLevel { get; init; } = string.Empty;

    public string IsExecutable { get; init; } = string.Empty;

    public string OriginalFileName { get; init; } = string.Empty;

    public string ParentCommandLine { get; init; } = string.Empty;

    public string ParentImage { get; init; } = string.Empty;

    public string ParentProcessGuid { get; init; } = string.Empty;

    public int ParentProcessId { get; init; }

    public string ParentUser { get; init; } = string.Empty;

    public string ProcessGuid { get; init; } = string.Empty;

    public int ProcessId { get; init; }

    public string Product { get; init; } = string.Empty;

    public string RuleName { get; init; } = string.Empty;

    public string Signature { get; init; } = string.Empty;

    public string SignatureStatus { get; init; } = string.Empty;

    public string Signed { get; init; } = string.Empty;

    public int SourceThreadId { get; init; }

    public string SourceUser { get; init; } = string.Empty;

    public string TargetImage { get; init; } = string.Empty;

    public string TargetObject { get; init; } = string.Empty;

    public string TargetProcessGUID { get; init; } = string.Empty;

    public int TargetProcessId { get; init; }

    public string TargetUser { get; init; } = string.Empty;

    public int TerminalSessionId { get; init; }

    public string User { get; init; } = string.Empty;

    public string Task { get; init; } = string.Empty;

    public string CallTrace { get; init; } = string.Empty;

    public DateTimeOffset UtcTime { get; init; } = DateTimeOffset.UtcNow;
}
