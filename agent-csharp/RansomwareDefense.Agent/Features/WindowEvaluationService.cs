using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Attribution;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Response;

namespace RansomwareDefense.Agent.Features;

public sealed class WindowEvaluationService(
    IOptions<AgentOptions> options,
    SlidingWindowAggregator aggregator,
    FileActivityHeuristicScorer scorer,
    FileActivityModelClient fileActivityModelClient,
    ResponsePolicy responsePolicy,
    AlertService alertService,
    CsvFeatureLogger csvFeatureLogger,
    FileActivityTrainingLogger trainingLogger,
    ProcessAttributionService attributionService,
    ILogger<WindowEvaluationService> logger) : BackgroundService
{
    private readonly AgentOptions _options = options.Value;
    private readonly SemaphoreSlim _evaluation = new(1, 1);
    private int _finalized;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.MonitoringWindowSeconds));
        logger.LogInformation("Feature evaluation window is {Seconds} seconds.", interval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(interval, stoppingToken);

            await EvaluatePendingAsync(stoppingToken);
        }
    }

    public async Task EvaluatePendingAsync(CancellationToken token)
    {
        await _evaluation.WaitAsync(token);
        try
        {
            var stoppingToken = token;
            var features = aggregator.TakeSnapshot(DateTimeOffset.UtcNow);
            features = features with
            {
                process_count_started = attributionService.CountProcessStarts(
                    features.window_start,
                    features.window_end)
            };
            if (features.total_events == 0)
            {
                return;
            }

            await csvFeatureLogger.WriteAsync(features, stoppingToken);

            var score = scorer.Score(features);
            var fileActivityModelPrediction = await fileActivityModelClient.PredictAsync(features, stoppingToken);
            var decision = responsePolicy.Evaluate(score);
            await trainingLogger.WriteAsync(features, score, decision, stoppingToken);
            await alertService.PublishDecisionAsync(
                features,
                score,
                decision,
                fileActivityModelPrediction,
                stoppingToken);
        }
        finally { _evaluation.Release(); }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (Interlocked.Exchange(ref _finalized, 1) == 0) await EvaluatePendingAsync(cancellationToken);
    }
}
