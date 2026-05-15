namespace RansomwareDefense.Agent.Features;

public sealed record FileActivityEvent(
    DateTimeOffset Timestamp,
    string EventType,
    string Path,
    string? OldPath = null);

public sealed record FeatureVector
{
    public DateTimeOffset window_start { get; init; }

    public DateTimeOffset window_end { get; init; }

    public int created_count { get; init; }

    public int changed_count { get; init; }

    public int deleted_count { get; init; }

    public int renamed_count { get; init; }

    public int total_events { get; init; }

    public int unique_extension_count { get; init; }

    public int unique_directory_count { get; init; }

    public double estimated_write_intensity { get; init; }

    public int process_count_started { get; init; }

    public FileActivityContextAnalysis ContextAnalysis { get; init; } = FileActivityContextAnalysis.Empty;

    public DateTimeOffset Timestamp => window_end;

    public double WindowSeconds => Math.Max(1, (window_end - window_start).TotalSeconds);

    public int FileCreateCount => created_count;

    public int FileChangeCount => changed_count;

    public int FileDeleteCount => deleted_count;

    public int FileRenameCount => renamed_count;

    public int TotalFileEvents => total_events;

    public int UniqueExtensionsCount => unique_extension_count;

    public int UniqueDirectoriesCount => unique_directory_count;

    public double EstimatedWriteIntensity => estimated_write_intensity;

    public int ProcessCountStarted => process_count_started;

    public int EncryptedExtensionCount => ContextAnalysis.EncryptedExtensionCount;

    public double EncryptedExtensionRatio => ContextAnalysis.EncryptedExtensionRatio;

    public int HighEntropyWriteIndicator => ContextAnalysis.HighEntropyWriteIndicator;

    public int ExtensionChangeCount => ContextAnalysis.ExtensionChangeCount;

    public double ExtensionChangeRatio => ContextAnalysis.ExtensionChangeRatio;

    public int RapidContentRewriteCount => ContextAnalysis.RapidContentRewriteCount;

    public int CreatedEncryptedFileCount => ContextAnalysis.CreatedEncryptedFileCount;

    public int OriginalToEncryptedRenameCount => ContextAnalysis.OriginalToEncryptedRenameCount;
}
