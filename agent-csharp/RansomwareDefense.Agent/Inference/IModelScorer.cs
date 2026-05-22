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
    string? HeuristicCategory = null,
    string? DecisionSource = null,
    string? ModelName = null,
    string? ModelType = null,
    int? FeatureCount = null,
    string? ModelScorer = null,
    string? RestEndpoint = null,
    double? WarnThreshold = null,
    double? BlockThreshold = null,
    int? ExpectedFeatureCount = null,
    int? NonZeroFeatureCount = null,
    IReadOnlyList<string>? MissingFeatures = null,
    IReadOnlyList<string>? ExtraFeatures = null,
    IReadOnlyList<string>? ExpectedFeatureColumns = null,
    IReadOnlyList<string>? ReceivedFeatureColumns = null,
    bool? AllExpectedFeaturesPresent = null,
    bool? SilradModelLoaded = null,
    bool? SilradUsingMockModel = null);
