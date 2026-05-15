using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class SysmonDecisionPayloadTests
{
    [Fact]
    public void SysmonFeatureDictionary_CanProduceMockFallbackDecisionPayload()
    {
        var mapper = new SysmonFeatureMapper(new FeatureColumnProvider(
            Options.Create(new AgentOptions()),
            NullLogger<FeatureColumnProvider>.Instance));
        var record = new SysmonEventRecord
        {
            EventCode = 1,
            EventType = "Process Create",
            Image = @"C:\Tools\demo.exe",
            ProcessId = 1234,
            CommandLine = "demo.exe"
        };

        var features = mapper.Map(record, ["event.code", "Image", "CommandLine", "ProcessId", "class"]);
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
        var score = scorer.ScoreSysmonFeatures(features);
        var decision = new ResponsePolicy(Options.Create(new AgentOptions { DryRun = true })).Evaluate(score);

        var payload = SysmonDecisionPayloadFactory.Create(record, score, decision);
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(4, features.Count);
        Assert.DoesNotContain("class", features.Keys);
        Assert.Contains("\"source\":\"MOCK_FALLBACK_SYSMON\"", json);
        Assert.Contains("\"eventCode\":1", json);
        Assert.Contains("\"eventType\":\"Process Create\"", json);
        Assert.Contains("\"image\":\"C:\\\\Tools\\\\demo.exe\"", json);
        Assert.Contains("\"processId\":1234", json);
        Assert.Contains("\"dryRun\":true", json);
        Assert.Contains("\"decision\":\"allow\"", json);
    }

    [Fact]
    public void SysmonDecisionPayload_CanCarryRestSysmonSource()
    {
        var record = new SysmonEventRecord
        {
            EventCode = 13,
            EventType = "Registry Value Set",
            Image = @"C:\Tools\demo.exe",
            ProcessId = 5678
        };
        var score = new ModelScore(
            0.9,
            "REST model decision=block, probability=0.9000, threshold=0.30",
            "block",
            Source: "REST_SYSMON",
            RansomwareProbability: 0.9,
            Threshold: 0.3,
            MissingFeaturesCount: 0,
            ExtraFeaturesCount: 0);
        var decision = new ResponsePolicy(Options.Create(new AgentOptions { DryRun = true })).Evaluate(score);

        var payload = SysmonDecisionPayloadFactory.Create(record, score, decision);
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Contains("\"source\":\"REST_SYSMON\"", json);
        Assert.Contains("\"ransomware_probability\":0.9", json);
        Assert.Contains("\"threshold\":0.3", json);
        Assert.Contains("\"missing_features_count\":0", json);
        Assert.Contains("\"extra_features_count\":0", json);
        Assert.Contains("\"decision\":\"block\"", json);
    }
}
