using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Inference;

public sealed class MockModelScorer : IModelScorer
{
    public ModelScore Score(FeatureVector features)
    {
        if (features.total_events > 50 || features.estimated_write_intensity > 10)
        {
            return new ModelScore(0.9, "High file activity volume or write intensity.", Source: "MOCK_FILE_ACTIVITY");
        }

        if (features.total_events >= 10)
        {
            return new ModelScore(0.5, "Medium file activity volume.", Source: "MOCK_FILE_ACTIVITY");
        }

        return new ModelScore(0.1, "Low file activity volume.", Source: "MOCK_FILE_ACTIVITY");
    }
}
