using RansomwareDefense.Agent.Features;

namespace RansomwareDefense.Agent.Inference;

public interface IModelScorer
{
    ModelScore Score(FeatureVector features);
}

public sealed record ModelScore(
    double RiskScore,
    string Reason,
    string? SuggestedDecision = null,
    string Source = "MOCK",
    double? RansomwareProbability = null,
    double? Threshold = null,
    int? MissingFeaturesCount = null,
    int? ExtraFeaturesCount = null,
    string? HeuristicOriginalDecision = null,
    string? HeuristicFinalDecision = null,
    bool? DowngradeApplied = null,
    string? DowngradeReason = null,
    string? HeuristicCategory = null);
