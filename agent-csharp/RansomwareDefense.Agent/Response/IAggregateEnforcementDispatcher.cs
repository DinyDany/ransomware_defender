namespace RansomwareDefense.Agent.Response;

public interface IAggregateEnforcementDispatcher
{
    Task<AggregateEnforcementDispatchResult> DispatchAsync(
        AggregateBlockDecision decision,
        CancellationToken cancellationToken);
}

public sealed record AggregateEnforcementDispatchResult(
    bool DuplicateSuppressed,
    ResponseActionRecord? Action,
    string? SuppressionReason);
