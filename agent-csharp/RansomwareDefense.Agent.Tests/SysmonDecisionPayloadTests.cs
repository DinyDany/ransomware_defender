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
    public void SysmonFeatureDictionary_ReportsUnavailableModelWithoutFabricatingProbability()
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
        Assert.Contains("\"source\":\"SILRAD_REST_UNAVAILABLE\"", json);
        Assert.Contains("\"primary_detection_model\":\"SILRAD Sysmon ML model\"", json);
        Assert.Contains("\"ml_decision_source\":\"SILRAD_REST_UNAVAILABLE\"", json);
        Assert.Contains("\"final_decision_source\":\"SILRAD_REST_UNAVAILABLE\"", json);
        Assert.Contains("\"model_scorer\":\"REST_UNAVAILABLE\"", json);
        Assert.Contains("\"silrad_model_loaded\":false", json);
        Assert.Contains("\"silrad_using_mock_model\":false", json);
        Assert.Contains("\"ml_probability\":null", json);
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
            "SILRAD REST model decision=block, probability=0.9000, warn_threshold=0.40, block_threshold=0.60",
            "block",
            Source: "SILRAD_ML_MODEL",
            RansomwareProbability: 0.9,
            Threshold: 0.6,
            MissingFeaturesCount: 0,
            ExtraFeaturesCount: 0,
            DecisionSource: "SILRAD_ML_MODEL",
            ModelName: "SILRAD Sysmon ML model",
            ModelType: "Sysmon/SILRAD",
            FeatureCount: 36,
            ModelScorer: "REST",
            RestEndpoint: "http://127.0.0.1:8000/predict",
            WarnThreshold: 0.4,
            BlockThreshold: 0.6);
        var decision = new ResponsePolicy(Options.Create(new AgentOptions { DryRun = true })).Evaluate(score);

        var payload = SysmonDecisionPayloadFactory.Create(record, score, decision);
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Contains("\"source\":\"SILRAD_ML_MODEL\"", json);
        Assert.Contains("\"ransomware_probability\":0.9", json);
        Assert.Contains("\"threshold\":0.6", json);
        Assert.Contains("\"ml_decision\":\"block\"", json);
        Assert.Contains("\"final_decision_source\":\"SILRAD_ML_MODEL\"", json);
        Assert.Contains("\"missing_features_count\":0", json);
        Assert.Contains("\"extra_features_count\":0", json);
        Assert.Contains("\"decision\":\"block\"", json);
    }
}
