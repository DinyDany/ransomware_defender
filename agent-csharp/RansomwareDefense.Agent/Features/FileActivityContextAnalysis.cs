namespace RansomwareDefense.Agent.Features;

public sealed record FileActivityContextAnalysis
{
    public static FileActivityContextAnalysis Empty { get; } = new();

    public int BuildLikePathCount { get; init; }

    public int TempLikePathCount { get; init; }

    public int ExecutableOutputCount { get; init; }

    public int SuspiciousExtensionChangeCount { get; init; }

    public int EncryptedExtensionCount { get; init; }

    public double EncryptedExtensionRatio { get; init; }

    public int HighEntropyWriteIndicator { get; init; }

    public int ExtensionChangeCount { get; init; }

    public double ExtensionChangeRatio { get; init; }

    public int RapidContentRewriteCount { get; init; }

    public int CreatedEncryptedFileCount { get; init; }

    public int OriginalToEncryptedRenameCount { get; init; }

    public double RenameRatio { get; init; }

    public double DeleteRatio { get; init; }

    public double ChangeRatio { get; init; }
}
