using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class RestModelScorerTests
{
    [Fact]
    public void Score_ReturnsHeuristicSource_ForFileActivityFeatures()
    {
        var scorer = new RestModelScorer(
            Options.Create(new AgentOptions
            {
                Model = new ModelOptions
                {
                    Mode = "REST",
                    RestEndpoint = "http://127.0.0.1:1/predict"
                }
            }),
            NullLogger<RestModelScorer>.Instance);

        var score = scorer.Score(new FeatureVector
        {
            total_events = 2,
            estimated_write_intensity = 0.2
        });

        Assert.Equal("allow", score.SuggestedDecision);
        Assert.Equal("FILE_ACTIVITY_HEURISTIC", score.Source);
    }

    [Fact]
    public void ScoreSysmonFeatures_ReportsUnavailableWithoutMock_WhenApiIsUnavailable()
    {
        var scorer = new RestModelScorer(
            Options.Create(new AgentOptions
            {
                Model = new ModelOptions
                {
                    Mode = "REST",
                    RestEndpoint = "http://127.0.0.1:1/predict"
                }
            }),
            NullLogger<RestModelScorer>.Instance);

        var score = scorer.ScoreSysmonFeatures(new Dictionary<string, double>
        {
            ["event.code"] = 1,
            ["Image"] = 123
        });

        Assert.Equal(0.1, score.RiskScore);
        Assert.Equal("allow", score.SuggestedDecision);
        Assert.Equal("SILRAD_REST_UNAVAILABLE", score.Source);
        Assert.Equal("SILRAD_REST_UNAVAILABLE", score.DecisionSource);
        Assert.Equal("REST_UNAVAILABLE", score.ModelScorer);
        Assert.False(score.SilradModelLoaded);
        Assert.False(score.SilradUsingMockModel);
        Assert.Null(score.RansomwareProbability);
        Assert.Null(score.Threshold);
    }
}
