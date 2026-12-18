using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Detection;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Inference;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ControllerSessionTests
{
    private static readonly string Hash = new('a', 64);
    private static ControllerSession Start(bool enforce = true) => ControllerSession.Parse(enforce
        ? ["--controller-session", Guid.NewGuid().ToString("N"), "enforce", Hash, "0.8"]
        : ["--controller-session", Guid.NewGuid().ToString("N"), "observe"]);

    private static IConfiguration Configuration(ControllerSession session) => new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json")
        .AddJsonFile($"appsettings.{session.Profile}.json").Build();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EffectiveConfigurationMustMatchTheSelectedMode(bool enforce)
    {
        var session = Start(enforce);
        var config = Configuration(session);
        var services = new ServiceCollection().AddLogging().AddRansomwareDefenseAgentServices(config, session);
        using var provider = services.BuildServiceProvider();
        Assert.Same(session, provider.GetRequiredService<ControllerSession>());
        Assert.NotNull(provider.GetRequiredService<SilradProcessEventDetector>());
        var options = provider.GetRequiredService<IOptions<AgentOptions>>().Value;
        Assert.Equal(!enforce, options.Response.DryRun);
        Assert.Equal(enforce, options.Response.AllowControlledTestTermination);
        Assert.False(options.Response.AllowProcessTermination);
        Assert.Throws<InvalidOperationException>(() => Start(!enforce).Validate(options));
        options.MonitoringScope.LabOnly = false;
        Assert.Throws<InvalidOperationException>(() => session.Validate(options));
    }

    [Fact]
    public void MissingSysmonTimeCannotIdentifyAProcess()
    {
        var windows = new ProcessEventWindowBuilder(schema: ProcessEventSchema.Sequence);
        ProcessEventSnapshot? window = null;
        for (int i = 0; i < ProcessEventSchema.Sequence.MinEvents; i++)
            window = windows.Observe(new SysmonEventRecord
            {
                ProcessId = 123, ProcessGuid = "test", EventCode = i == 0 ? 1 : 11,
                UtcTime = i == 0 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow
            }, DateTimeOffset.UtcNow);
        Assert.NotNull(window);
        Assert.Null(window.ProcessStartedAt);
    }

    [Fact]
    public void RejectsUnknownModesAndModelDrift()
    {
        var session = Start();
        Assert.Throws<ArgumentException>(() => ControllerSession.Parse(["--controller-session", "../", "observe"]));
        Assert.Throws<ArgumentException>(() => ControllerSession.Parse(["--controller-session", session.Id, "enforce"]));
        Assert.Throws<ArgumentException>(() => ControllerSession.Parse(["--controller-session", session.Id, "enforce", Hash, "NaN"]));
        var prediction = new ProcessEventPrediction(true, .99, .7, .8, ModelHash: Hash);
        Assert.True(session.Accepts(prediction));
        Assert.False(session.Accepts(prediction with { ModelHash = null }));
        Assert.False(session.Accepts(prediction with { BlockThreshold = .2 }));
        Assert.False(session.Accepts(prediction with { ModelHash = new string('b', 64) }));
    }

    [Fact]
    public void LiveCountersSeparateWindowsFromConfirmedTerminationsAndResetOnRestart()
    {
        var session = Start();
        var runtime = new MonitoringRuntimeStatus { SysmonListening = true };
        for (var i = 0; i < 32; i++) runtime.Received("sysmon");
        var record = new SysmonEventRecord { ProcessId = 123, Image = Path.Combine("lab","sample.exe") };
        session.RecordDecision(record, "warn", .7);
        session.RecordDecision(record, "block", .9);
        session.RecordDecision(record, "unavailable", 0);
        session.RecordDecision(record, "allow", .1);
        var target = TerminationEvaluation.Allowed(123, "sample", record.Image, "test");
        session.RecordResponse(TerminationAttemptResult.NotAttempted(target with { TerminationAllowed = false }));
        session.RecordResponse(TerminationAttemptResult.Attempted(target, "worker_already_exited"));
        session.RecordResponse(TerminationAttemptResult.Attempted(target, "controlled_test_process_termination_requested"));
        var success = TerminationAttemptResult.Attempted(target, "controlled_test_process_terminated");
        session.RecordResponse(success);
        var state = JsonSerializer.SerializeToElement(session.Snapshot(runtime));
        Assert.Equal(32, state.GetProperty("received").GetInt32());
        Assert.Equal(3, state.GetProperty("scored").GetInt32());
        Assert.Equal(1, state.GetProperty("warnings").GetInt32());
        Assert.Equal(1, state.GetProperty("blocks").GetInt32());
        Assert.Equal(1, state.GetProperty("unavailable").GetInt32());
        Assert.Equal(1, state.GetProperty("terminated").GetInt32());
        Assert.Equal(3, state.GetProperty("unconfirmed").GetInt32());
        Assert.Equal("sample.exe", state.GetProperty("last_detection").GetProperty("name").GetString());
        Assert.Equal("block", state.GetProperty("last_detection").GetProperty("decision").GetString());
        Assert.Collection(state.GetProperty("recent_detections").EnumerateArray(),
            item => Assert.Equal("block", item.GetProperty("decision").GetString()),
            item => Assert.Equal("warn", item.GetProperty("decision").GetString()));
        Assert.Equal(123, state.GetProperty("last_termination").GetProperty("pid").GetInt32());
        var observer = Start(false);
        observer.RecordResponse(success);
        var next = JsonSerializer.SerializeToElement(observer.Snapshot(new MonitoringRuntimeStatus()));
        Assert.Equal(0, next.GetProperty("terminated").GetInt32());
        Assert.Equal(0, next.GetProperty("received").GetInt32());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("last_detection").ValueKind);
        Assert.Empty(next.GetProperty("recent_detections").EnumerateArray());
    }

    [Fact]
    public void DetectionHistoryKeepsTenNewestAlertsWithoutTruncatingCounters()
    {
        var session = Start(false);
        var runtime = new MonitoringRuntimeStatus();
        for (var pid = 1; pid <= 12; pid++)
        {
            var record = new SysmonEventRecord { ProcessId = pid, Image = Path.Combine("lab", $"sample{pid}.exe") };
            session.RecordDecision(record, pid % 2 == 0 ? "block" : "warn", pid % 2 == 0 ? .9 : .7);
        }

        var snapshot = session.Snapshot(runtime);
        session.RecordDecision(new SysmonEventRecord { ProcessId = 13 }, "warn", .7);
        var state = JsonSerializer.SerializeToElement(snapshot);
        var recent = state.GetProperty("recent_detections");
        Assert.Equal(10, recent.GetArrayLength());
        Assert.Equal(Enumerable.Range(3, 10).Reverse(), recent.EnumerateArray().Select(item => item.GetProperty("pid").GetInt32()));
        Assert.Equal(state.GetProperty("last_detection").GetRawText(), recent[0].GetRawText());
        Assert.Equal("sample12.exe", recent[0].GetProperty("name").GetString());
        Assert.Equal(.9, recent[0].GetProperty("probability").GetDouble());
        Assert.Equal(6, state.GetProperty("warnings").GetInt32());
        Assert.Equal(6, state.GetProperty("blocks").GetInt32());
    }

    [Theory]
    [InlineData("MsMpEng.exe")]
    [InlineData("python.exe")]
    [InlineData("dotnet.exe")]
    [InlineData("lsass.exe")]
    public void ProtectedProcessesCannotBeTargetsEvenOnAHighScoringBlock(string fileName)
    {
        var session = Start();
        using var services = new ServiceCollection().AddLogging()
            .AddRansomwareDefenseAgentServices(Configuration(session), session).BuildServiceProvider();
        var terminator = services.GetRequiredService<ControlledProcessTerminator>();
        var evaluation = terminator.Evaluate(SilradProcessEventDetector.Source, 123, Path.Combine("lab", fileName),
            new Dictionary<string, object?>
            {
                ["schema_hash"] = ProcessEventSchema.Sequence.Hash, ["event_count"] = 8,
                ["ransomware_probability"] = .99, ["block_threshold"] = .8
            });
        Assert.False(evaluation.TerminationAllowed);
        Assert.Contains("denylist", evaluation.TerminationReason);
    }
}
