using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RansomwareDefense.Agent.Inference;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ModelScorerRegistrationTests
{
    [Fact]
    public void AddRansomwareDefenseAgentServices_RegistersRestModelScorer_WhenModeIsRest()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DryRun"] = "true",
                ["EnableFileActivityMonitor"] = "false",
                ["EnableSysmonEventMonitor"] = "false",
                ["Model:Mode"] = "REST",
                ["Model:RestEndpoint"] = "http://127.0.0.1:8000/predict"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());

        services.AddRansomwareDefenseAgentServices(configuration);
        using var provider = services.BuildServiceProvider();

        var scorer = provider.GetRequiredService<IModelScorer>();

        Assert.IsType<RestModelScorer>(scorer);
    }

    [Fact]
    public void AddRansomwareDefenseAgentServices_RegistersMockModelScorer_WhenModeIsMock()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DryRun"] = "true",
                ["EnableFileActivityMonitor"] = "false",
                ["EnableSysmonEventMonitor"] = "false",
                ["Model:Mode"] = "MOCK"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());

        services.AddRansomwareDefenseAgentServices(configuration);
        using var provider = services.BuildServiceProvider();

        var scorer = provider.GetRequiredService<IModelScorer>();

        Assert.IsType<MockModelScorer>(scorer);
    }
}
