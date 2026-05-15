using System.Text.Json.Serialization;

namespace RansomwareDefense.Agent.Attribution;

public sealed record ProcessAttributionResult(
    [property: JsonPropertyName("has_candidate")] bool HasCandidate,
    [property: JsonPropertyName("best_candidate")] ProcessAttributionCandidate? BestCandidate,
    [property: JsonPropertyName("candidates")] IReadOnlyList<ProcessAttributionCandidate> Candidates,
    [property: JsonPropertyName("attribution_method")] string AttributionMethod,
    [property: JsonPropertyName("attribution_confidence")] double AttributionConfidence,
    [property: JsonPropertyName("notes")] string Notes)
{
    public static ProcessAttributionResult None(string notes)
    {
        return new ProcessAttributionResult(false, null, [], "heuristic_v1", 0, notes);
    }
}
