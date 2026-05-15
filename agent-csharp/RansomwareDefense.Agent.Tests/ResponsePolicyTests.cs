using Microsoft.Extensions.Options;
using RansomwareDefense.Agent;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ResponsePolicyTests
{
    [Fact]
    public void Evaluate_ReturnsAllow_WhenScoreIsBelowWarnThreshold()
    {
        var policy = CreatePolicy();

        var result = policy.Evaluate(new ModelScore(0.50, "test"));

        Assert.Equal(ResponseDecision.Allow, result.Decision);
        Assert.True(result.DryRun);
    }

    [Fact]
    public void Evaluate_ReturnsWarn_WhenScoreIsAtWarnThreshold()
    {
        var policy = CreatePolicy();

        var result = policy.Evaluate(new ModelScore(0.75, "test"));

        Assert.Equal(ResponseDecision.Warn, result.Decision);
    }

    [Fact]
    public void Evaluate_ReturnsBlock_WhenScoreIsAtBlockThreshold()
    {
        var policy = CreatePolicy();

        var result = policy.Evaluate(new ModelScore(0.90, "test"));

        Assert.Equal(ResponseDecision.Block, result.Decision);
        Assert.Contains("would block", result.Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_UsesControlledTerminationText_ForControlledTerminationDemoBlock()
    {
        var policy = new ResponsePolicy(Options.Create(new AgentOptions
        {
            Profile = "ControlledTerminationDemo",
            DryRun = false,
            RiskThresholdWarn = 0.75,
            RiskThresholdBlock = 0.90
        }));

        var result = policy.Evaluate(new ModelScore(0.90, "test"));

        Assert.Equal(ResponseDecision.Block, result.Decision);
        Assert.Contains("SafeWorker", result.Action, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("enforcement is not implemented", result.Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_KeepsHeuristicWarn_WhenFileActivityModelWouldBlockInReportingOnlyMode()
    {
        var policy = CreatePolicy();
        var heuristicScore = new ModelScore(
            0.80,
            "heuristic warn",
            SuggestedDecision: "warn",
            Source: "FILE_ACTIVITY_HEURISTIC");
        var modelPrediction = new FileActivityModelPrediction(
            true,
            0.95,
            0.7,
            "block",
            "file_activity_window_model",
            null,
            ReportingOnly: true,
            Endpoint: "http://127.0.0.1:8000/predict-file-activity");

        var result = policy.Evaluate(heuristicScore);
        var comparison = FileActivityDecisionComparison.From(result.Decision, modelPrediction);

        Assert.Equal(ResponseDecision.Warn, result.Decision);
        Assert.Equal("block", comparison.MlDecision);
        Assert.Equal("ml_higher", comparison.DecisionDisagreementType);
    }

    [Fact]
    public void Evaluate_UsesControlledEncryptionDryRunText_ForEncryptionLikeBlock()
    {
        var policy = CreatePolicy();
        var score = new ModelScore(
            0.97,
            "Controlled encryption-like file activity crossed the block threshold.",
            SuggestedDecision: "block",
            Source: "FILE_ACTIVITY_HEURISTIC",
            HeuristicCategory: "encryption_like_activity");

        var result = policy.Evaluate(score);

        Assert.Equal(ResponseDecision.Block, result.Decision);
        Assert.Contains("Would stop controlled encryption worker.", result.Action);
        Assert.Contains("Would block controlled encryption-like activity.", result.Action);
    }

    private static ResponsePolicy CreatePolicy()
    {
        return new ResponsePolicy(Options.Create(new AgentOptions
        {
            DryRun = true,
            RiskThresholdWarn = 0.75,
            RiskThresholdBlock = 0.90
        }));
    }
}
