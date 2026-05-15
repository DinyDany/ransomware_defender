using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class MockModelScorerTests
{
    [Fact]
    public void Score_ReturnsLowRisk_ForSmallEventCounts()
    {
        var scorer = new MockModelScorer();
        var features = new FeatureVector
        {
            created_count = 1,
            changed_count = 1,
            renamed_count = 0,
            deleted_count = 0,
            total_events = 2
        };

        var score = scorer.Score(features);

        Assert.Equal(0.1, score.RiskScore);
        Assert.Equal("MOCK_FILE_ACTIVITY", score.Source);
    }

    [Fact]
    public void Score_ReturnsMediumRisk_ForModerateActivity()
    {
        var scorer = new MockModelScorer();
        var features = new FeatureVector
        {
            created_count = 4,
            changed_count = 10,
            renamed_count = 1,
            deleted_count = 0,
            total_events = 15,
            estimated_write_intensity = 3.0
        };

        var score = scorer.Score(features);

        Assert.Equal(0.5, score.RiskScore);
        Assert.Equal("MOCK_FILE_ACTIVITY", score.Source);
    }

    [Fact]
    public void Score_ReturnsHighRisk_ForManyChangesAndRenames()
    {
        var scorer = new MockModelScorer();
        var features = new FeatureVector
        {
            created_count = 5,
            changed_count = 35,
            renamed_count = 15,
            deleted_count = 0,
            total_events = 55,
            estimated_write_intensity = 11.0
        };

        var score = scorer.Score(features);

        Assert.Equal(0.9, score.RiskScore);
        Assert.Equal("MOCK_FILE_ACTIVITY", score.Source);
    }
}
