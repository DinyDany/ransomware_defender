using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using Microsoft.Extensions.Options;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FileActivityHeuristicScorerTests
{
    private readonly FileActivityHeuristicScorer _scorer = new();

    [Fact]
    public void Score_ReturnsAllow_ForSmallBenignActivity()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 10,
            changed_count = 5,
            deleted_count = 0,
            renamed_count = 0,
            total_events = 15,
            estimated_write_intensity = 3
        });

        Assert.Equal("allow", score.SuggestedDecision);
        Assert.Equal("FILE_ACTIVITY_HEURISTIC", score.Source);
    }

    [Fact]
    public void Score_DoesNotBlock_ForEditorLikeMediumActivity()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 20,
            changed_count = 60,
            deleted_count = 0,
            renamed_count = 0,
            total_events = 80,
            estimated_write_intensity = 12
        });

        Assert.NotEqual("block", score.SuggestedDecision);
        Assert.True(score.SuggestedDecision is "allow" or "warn");
    }

    [Fact]
    public void Score_ReturnsWarn_ForBackupLikeCreateCopyActivity()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 82,
            changed_count = 219,
            deleted_count = 0,
            renamed_count = 0,
            total_events = 301,
            unique_extension_count = 1,
            unique_directory_count = 3,
            estimated_write_intensity = 60.2
        });

        Assert.Equal("warn", score.SuggestedDecision);
        Assert.Equal("Backup-like high file creation activity detected; downgraded to warn.", score.Reason);
    }

    [Fact]
    public void Score_ReturnsBlock_ForMassWriteWithMultipleExtensions()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 80,
            changed_count = 180,
            deleted_count = 0,
            renamed_count = 0,
            total_events = 260,
            unique_extension_count = 4,
            unique_directory_count = 2,
            estimated_write_intensity = 52
        });

        Assert.Equal("block", score.SuggestedDecision);
    }

    [Fact]
    public void Score_DowngradesBuildCacheLikeHighCreateChangeActivity_ToWarn()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 90,
            changed_count = 170,
            deleted_count = 0,
            renamed_count = 0,
            total_events = 260,
            unique_extension_count = 5,
            unique_directory_count = 8,
            estimated_write_intensity = 52,
            ContextAnalysis = new FileActivityContextAnalysis
            {
                BuildLikePathCount = 80,
                TempLikePathCount = 20,
                ExecutableOutputCount = 30,
                RenameRatio = 0,
                DeleteRatio = 0,
                ChangeRatio = 0.65
            }
        });

        Assert.Equal("warn", score.SuggestedDecision);
        Assert.Equal("block", score.HeuristicOriginalDecision);
        Assert.Equal("warn", score.HeuristicFinalDecision);
        Assert.True(score.DowngradeApplied);
        Assert.Equal("benign_build_like_activity", score.HeuristicCategory);
        Assert.Equal(
            "Build/cache-like high file activity detected; downgraded from block to warn.",
            score.DowngradeReason);
    }

    [Fact]
    public void Score_ReturnsBlock_ForMassRename()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 90,
            changed_count = 170,
            renamed_count = 50,
            total_events = 310,
            unique_extension_count = 5,
            unique_directory_count = 8,
            estimated_write_intensity = 62,
            ContextAnalysis = new FileActivityContextAnalysis
            {
                BuildLikePathCount = 80,
                ExecutableOutputCount = 30,
                RenameRatio = 0.16,
                ChangeRatio = 0.55
            }
        });

        Assert.Equal("block", score.SuggestedDecision);
        Assert.False(score.DowngradeApplied);
    }

    [Fact]
    public void Score_ReturnsBlock_ForMassDelete()
    {
        var score = _scorer.Score(new FeatureVector
        {
            deleted_count = 50,
            total_events = 100,
            estimated_write_intensity = 10
        });

        Assert.Equal("block", score.SuggestedDecision);
    }

    [Fact]
    public void Score_ReturnsBlock_ForMassChange()
    {
        var score = _scorer.Score(new FeatureVector
        {
            changed_count = 150,
            total_events = 160,
            estimated_write_intensity = 30
        });

        Assert.Equal("block", score.SuggestedDecision);
    }

    [Fact]
    public void Score_DoesNotDowngradeSuspiciousRenameExtensionChanges()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 80,
            changed_count = 170,
            renamed_count = 30,
            total_events = 280,
            unique_extension_count = 5,
            unique_directory_count = 8,
            estimated_write_intensity = 56,
            ContextAnalysis = new FileActivityContextAnalysis
            {
                BuildLikePathCount = 80,
                ExecutableOutputCount = 20,
                SuspiciousExtensionChangeCount = 20,
                RenameRatio = 0.107,
                DeleteRatio = 0,
                ChangeRatio = 0.607
            }
        });

        Assert.Equal("block", score.SuggestedDecision);
        Assert.False(score.DowngradeApplied);
    }

    [Fact]
    public void Score_ReturnsBlock_ForControlledEncryptionLikeActivity()
    {
        var score = _scorer.Score(new FeatureVector
        {
            created_count = 100,
            changed_count = 100,
            renamed_count = 100,
            total_events = 300,
            unique_extension_count = 2,
            unique_directory_count = 1,
            estimated_write_intensity = 60,
            ContextAnalysis = new FileActivityContextAnalysis
            {
                EncryptedExtensionCount = 100,
                ExtensionChangeCount = 100,
                OriginalToEncryptedRenameCount = 100,
                RapidContentRewriteCount = 100,
                HighEntropyWriteIndicator = 1,
                RenameRatio = 0.333,
                ChangeRatio = 0.333
            }
        });

        Assert.Equal("block", score.SuggestedDecision);
        Assert.Equal("encryption_like_activity", score.HeuristicCategory);
    }

    [Fact]
    public void Score_ActivatesControlledEncryptionFastBlock_ForEncTestExtensionChanges()
    {
        var scorer = new FileActivityHeuristicScorer(Options.Create(new AgentOptions
        {
            Profile = "ControlledEncryptionDemo",
            ControlledEncryptionFastBlockThresholdFiles = 5,
            ControlledEncryptionFastBlockThresholdEvents = 10
        }));

        var score = scorer.Score(new FeatureVector
        {
            created_count = 5,
            changed_count = 2,
            renamed_count = 5,
            total_events = 10,
            unique_extension_count = 2,
            unique_directory_count = 1,
            estimated_write_intensity = 2,
            ContextAnalysis = new FileActivityContextAnalysis
            {
                EncryptedExtensionCount = 5,
                CreatedEncryptedFileCount = 5,
                OriginalToEncryptedRenameCount = 5,
                ExtensionChangeCount = 5
            }
        });

        Assert.Equal("block", score.SuggestedDecision);
        Assert.Equal(FileActivityHeuristicScorer.ControlledEncryptionFastBlockSource, score.Source);
        Assert.Equal(FileActivityHeuristicScorer.ControlledEncryptionFastBlockSource, score.DecisionSource);
        Assert.Equal(FileActivityHeuristicScorer.ControlledEncryptionFastBlockReason, score.Reason);
    }

    [Fact]
    public void Score_DoesNotUseControlledEncryptionFastBlock_InDemoSafeProfile()
    {
        var scorer = new FileActivityHeuristicScorer(Options.Create(new AgentOptions
        {
            Profile = "DemoSafe",
            ControlledEncryptionFastBlockThresholdFiles = 5,
            ControlledEncryptionFastBlockThresholdEvents = 10
        }));

        var score = scorer.Score(new FeatureVector
        {
            created_count = 5,
            changed_count = 2,
            renamed_count = 5,
            total_events = 10,
            unique_extension_count = 2,
            unique_directory_count = 1,
            estimated_write_intensity = 2,
            ContextAnalysis = new FileActivityContextAnalysis
            {
                EncryptedExtensionCount = 5,
                CreatedEncryptedFileCount = 5,
                OriginalToEncryptedRenameCount = 5,
                ExtensionChangeCount = 5
            }
        });

        Assert.NotEqual(FileActivityHeuristicScorer.ControlledEncryptionFastBlockSource, score.DecisionSource);
    }
}
