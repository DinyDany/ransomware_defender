using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FileActivityDecisionComparisonTests
{
    [Fact]
    public void From_ReturnsMlHigher_WhenModelBlockAndHeuristicWarn()
    {
        var comparison = FileActivityDecisionComparison.From(
            ResponseDecision.Warn,
            Prediction("block"));

        Assert.Equal("warn", comparison.HeuristicDecision);
        Assert.Equal("block", comparison.MlDecision);
        Assert.False(comparison.DecisionAgreement);
        Assert.Equal("ml_higher", comparison.DecisionDisagreementType);
    }

    [Fact]
    public void From_ReturnsHeuristicHigher_WhenHeuristicBlockAndModelWarn()
    {
        var comparison = FileActivityDecisionComparison.From(
            ResponseDecision.Block,
            Prediction("warn"));

        Assert.Equal("block", comparison.HeuristicDecision);
        Assert.Equal("warn", comparison.MlDecision);
        Assert.False(comparison.DecisionAgreement);
        Assert.Equal("heuristic_higher", comparison.DecisionDisagreementType);
    }

    [Fact]
    public void From_ReturnsUnavailable_WhenModelIsUnavailable()
    {
        var comparison = FileActivityDecisionComparison.From(
            ResponseDecision.Warn,
            FileActivityModelPrediction.Unavailable("model missing", "http://127.0.0.1:8000/predict-file-activity"));

        Assert.Equal("warn", comparison.HeuristicDecision);
        Assert.Equal("unavailable", comparison.MlDecision);
        Assert.Null(comparison.DecisionAgreement);
        Assert.Equal("model_unavailable", comparison.DecisionDisagreementType);
    }

    private static FileActivityModelPrediction Prediction(string decision)
    {
        return new FileActivityModelPrediction(
            true,
            decision == "block" ? 0.9 : 0.4,
            0.7,
            decision,
            "file_activity_window_model",
            null,
            true,
            "http://127.0.0.1:8000/predict-file-activity");
    }
}
