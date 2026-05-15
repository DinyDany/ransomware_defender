using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class FileActivityModelClientTests
{
    [Fact]
    public async Task PredictAsync_ReturnsNull_WhenFileActivityModelIsDisabled()
    {
        var client = new FileActivityModelClient(
            Options.Create(new AgentOptions
            {
                FileActivityModel = new FileActivityModelOptions
                {
                    EnableFileActivityModel = false,
                    Endpoint = "http://127.0.0.1:9/predict-file-activity"
                }
            }),
            NullLogger<FileActivityModelClient>.Instance);

        var prediction = await client.PredictAsync(new FeatureVector
        {
            window_start = DateTimeOffset.UtcNow.AddSeconds(-5),
            window_end = DateTimeOffset.UtcNow,
            total_events = 100,
            changed_count = 80,
            estimated_write_intensity = 20
        });

        Assert.Null(prediction);
    }
}
