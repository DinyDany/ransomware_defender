using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Inference;

public sealed class FileActivityHeuristicScorer
{
    public const string ControlledEncryptionFastBlockSource = "CONTROLLED_ENCRYPTION_FAST_BLOCK";
    public const string ControlledEncryptionFastBlockReason = "Controlled encryption-like file activity crossed the fast prevention threshold.";
    private readonly AgentOptions _options;

    public FileActivityHeuristicScorer()
        : this(Options.Create(new AgentOptions()))
    {
    }

    public FileActivityHeuristicScorer(IOptions<AgentOptions> options)
    {
        _options = options.Value;
    }

    public ModelScore Score(FeatureVector features)
    {
        var isBackupLikeActivity = IsBackupLikeActivity(features);
        var isBuildLikeActivity = IsBuildLikeActivity(features);

        if (ShouldFastBlockControlledEncryption(features))
        {
            return Block(
                0.99,
                ControlledEncryptionFastBlockReason,
                source: ControlledEncryptionFastBlockSource,
                category: "controlled_encryption_fast_block",
                decisionSource: ControlledEncryptionFastBlockSource);
        }

        if (IsEncryptionLikeActivity(features))
        {
            if (features.ContextAnalysis.OriginalToEncryptedRenameCount >= 10
                || features.ContextAnalysis.CreatedEncryptedFileCount >= 10
                || features.ContextAnalysis.EncryptedExtensionCount >= 25)
            {
                return Block(0.97, "Controlled encryption-like file activity crossed the block threshold.");
            }

            return Warn(0.78, "Controlled encryption-like file activity detected; review recommended.", category: "encryption_like_activity");
        }

        if (isBackupLikeActivity)
        {
            if (features.total_events >= 150 || features.estimated_write_intensity >= 30)
            {
                return Warn(0.65, "Backup-like high file creation activity detected; downgraded to warn.");
            }

            return Allow(0.1, "Backup-like file creation activity remains within benign thresholds.");
        }

        if (features.renamed_count >= 50)
        {
            return Block(0.95, "Mass rename activity crossed the block threshold.");
        }

        if (features.deleted_count >= 50)
        {
            return Block(0.95, "Mass delete activity crossed the block threshold.");
        }

        if (WouldBlockForCreateChangeVolume(features))
        {
            if (isBuildLikeActivity && !IsExtremeSustainedWriteIntensity(features))
            {
                return Warn(
                    0.72,
                    "Build/cache-like high file activity detected; downgraded from block to warn.",
                    originalDecision: "block",
                    downgradeReason: "Build/cache-like high file activity detected; downgraded from block to warn.",
                    category: "benign_build_like_activity");
            }

            return Block(0.95, "Mass file change activity crossed the block threshold.");
        }

        if (features.estimated_write_intensity >= 45 && features.total_events >= 200)
        {
            if (isBuildLikeActivity && !IsExtremeSustainedWriteIntensity(features))
            {
                return Warn(
                    0.72,
                    "Build/cache-like high file activity detected; downgraded from block to warn.",
                    originalDecision: "block",
                    downgradeReason: "Build/cache-like high file activity detected; downgraded from block to warn.",
                    category: "benign_build_like_activity");
            }

            return Block(0.95, "Very high write intensity and total event volume crossed the block threshold.");
        }

        if ((features.total_events >= 80 || features.estimated_write_intensity >= 15)
            && features.renamed_count < 50
            && features.deleted_count < 50
            && features.changed_count < 150)
        {
            return Warn(0.65, "Elevated file activity volume or write intensity; review recommended.");
        }

        return Allow(0.1, "File activity remains within benign heuristic thresholds.");
    }

    private static bool IsBackupLikeActivity(FeatureVector features)
    {
        return features.created_count >= 50
            && features.renamed_count == 0
            && features.deleted_count == 0
            && features.unique_extension_count <= 2
            && features.unique_directory_count <= 5;
    }

    private static bool IsBuildLikeActivity(FeatureVector features)
    {
        var analysis = features.ContextAnalysis;
        var highCreateChangeActivity = features.created_count + features.changed_count >= 150
            || features.changed_count >= 120
            || features.total_events >= 180;
        var lowRenameDelete = features.renamed_count < 20
            && features.deleted_count < 20
            && analysis.RenameRatio < 0.15
            && analysis.DeleteRatio < 0.15
            && analysis.SuspiciousExtensionChangeCount < 5;
        var hasBuildSignal = features.unique_extension_count >= 3
            || analysis.BuildLikePathCount >= 10
            || analysis.TempLikePathCount >= 10
            || analysis.ExecutableOutputCount >= 10;

        return highCreateChangeActivity
            && lowRenameDelete
            && features.unique_directory_count >= 3
            && hasBuildSignal;
    }

    private static bool IsEncryptionLikeActivity(FeatureVector features)
    {
        var analysis = features.ContextAnalysis;
        var encryptedOutputSignal = analysis.EncryptedExtensionCount >= 5
            || analysis.CreatedEncryptedFileCount >= 5
            || analysis.OriginalToEncryptedRenameCount >= 5;
        var rewriteOrRenameSignal = analysis.HighEntropyWriteIndicator == 1
            || analysis.ExtensionChangeCount >= 10
            || analysis.RapidContentRewriteCount >= 20
            || features.renamed_count >= 20;

        return encryptedOutputSignal && rewriteOrRenameSignal;
    }

    private bool ShouldFastBlockControlledEncryption(FeatureVector features)
    {
        if (!string.Equals(_options.Profile, "ControlledEncryptionDemo", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileThreshold = Math.Max(1, _options.ControlledEncryptionFastBlockThresholdFiles);
        var eventThreshold = Math.Max(1, _options.ControlledEncryptionFastBlockThresholdEvents);
        var analysis = features.ContextAnalysis;
        var hasEncryptedOutput = analysis.EncryptedExtensionCount > 0
            || analysis.CreatedEncryptedFileCount > 0
            || analysis.OriginalToEncryptedRenameCount > 0;
        if (!hasEncryptedOutput)
        {
            return false;
        }

        var encryptedFileSignal = Math.Max(
            analysis.EncryptedExtensionCount,
            Math.Max(analysis.CreatedEncryptedFileCount, analysis.OriginalToEncryptedRenameCount));

        return features.total_events >= eventThreshold
            || encryptedFileSignal >= fileThreshold
            || analysis.ExtensionChangeCount >= fileThreshold;
    }

    private static bool WouldBlockForCreateChangeVolume(FeatureVector features)
    {
        return features.changed_count >= 150;
    }

    private static bool IsExtremeSustainedWriteIntensity(FeatureVector features)
    {
        return features.estimated_write_intensity >= 90 && features.total_events >= 350;
    }

    private static ModelScore Allow(double riskScore, string reason)
    {
        return new ModelScore(
            riskScore,
            reason,
            "allow",
            Source: "FILE_ACTIVITY_HEURISTIC",
            HeuristicOriginalDecision: "allow",
            HeuristicFinalDecision: "allow",
            DowngradeApplied: false,
            HeuristicCategory: "benign_low_activity");
    }

    private static ModelScore Warn(
        double riskScore,
        string reason,
        string originalDecision = "warn",
        string? downgradeReason = null,
        string category = "elevated_activity")
    {
        return new ModelScore(
            riskScore,
            reason,
            "warn",
            Source: "FILE_ACTIVITY_HEURISTIC",
            HeuristicOriginalDecision: originalDecision,
            HeuristicFinalDecision: "warn",
            DowngradeApplied: !string.Equals(originalDecision, "warn", StringComparison.OrdinalIgnoreCase),
            DowngradeReason: downgradeReason,
            HeuristicCategory: category);
    }

    private static ModelScore Block(
        double riskScore,
        string reason,
        string source = "FILE_ACTIVITY_HEURISTIC",
        string? category = null,
        string? decisionSource = null)
    {
        category ??= reason.Contains("rename", StringComparison.OrdinalIgnoreCase)
            ? "mass_rename"
            : reason.Contains("delete", StringComparison.OrdinalIgnoreCase)
                ? "mass_delete"
                : reason.Contains("encryption", StringComparison.OrdinalIgnoreCase)
                    ? "encryption_like_activity"
                : reason.Contains("write intensity", StringComparison.OrdinalIgnoreCase)
                    ? "very_high_sustained_write_intensity"
                    : "mass_change";

        return new ModelScore(
            riskScore,
            reason,
            "block",
            Source: source,
            HeuristicOriginalDecision: "block",
            HeuristicFinalDecision: "block",
            DowngradeApplied: false,
            HeuristicCategory: category,
            DecisionSource: decisionSource ?? source);
    }
}
