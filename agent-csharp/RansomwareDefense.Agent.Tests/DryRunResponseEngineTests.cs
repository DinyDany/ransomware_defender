using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Alerts;
using RansomwareDefense.Agent.Response;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class DryRunResponseEngineTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-response-engine-{Guid.NewGuid():N}");

    [Fact]
    public async Task HandleAsync_DoesNotWriteAction_ForAllowAlert()
    {
        var engine = CreateEngine(out var actionsPath);

        await engine.HandleAsync(CreateAlert("allow", "low"), CancellationToken.None);

        Assert.False(File.Exists(actionsPath));
    }

    [Fact]
    public async Task HandleAsync_DoesNotWriteAction_ForWarnAlert()
    {
        var engine = CreateEngine(out var actionsPath);

        await engine.HandleAsync(CreateAlert("warn", "medium"), CancellationToken.None);

        Assert.False(File.Exists(actionsPath));
    }

    [Fact]
    public async Task HandleAsync_WritesDryRunAction_ForBlockHighAlert()
    {
        var engine = CreateEngine(out var actionsPath);

        await engine.HandleAsync(CreateAlert("block", "high"), CancellationToken.None);

        Assert.True(File.Exists(actionsPath));
        var json = await File.ReadAllTextAsync(actionsPath);
        Assert.Contains("\"source\":\"REST_SYSMON\"", json);
        Assert.Contains("\"decision\":\"block\"", json);
        Assert.Contains("\"dryRun\":true", json);
        Assert.Contains("\"attempted_real_action\":false", json);
        Assert.Contains("\"termination_allowed\":false", json);
        Assert.Contains("\"real_action_result\":\"not_attempted\"", json);
        Assert.Contains("Would isolate or terminate suspicious process in non-DryRun mode", json);
    }

    [Fact]
    public async Task HandleAsync_RecordsDryRun_WhenProcessTerminationIsNotAllowed()
    {
        var engine = CreateEngine(
            out var actionsPath,
            new ResponseOptions
            {
                DryRun = false,
                EnableResponseEngine = true,
                AllowProcessTermination = false
            });

        await engine.HandleAsync(CreateAlert("block", "high"), CancellationToken.None);

        var json = await File.ReadAllTextAsync(actionsPath);
        Assert.Contains("\"dryRun\":true", json);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private DryRunResponseEngine CreateEngine(
        out string actionsPath,
        ResponseOptions? responseOptions = null)
    {
        actionsPath = Path.Combine(_tempDirectory, "logs", "response_actions.jsonl");
        return new DryRunResponseEngine(
            Options.Create(new AgentOptions
            {
                ResponseActionsLogPath = actionsPath,
                Response = responseOptions ?? new ResponseOptions
                {
                    DryRun = true,
                    EnableResponseEngine = true,
                    AllowProcessTermination = false
                }
            }),
            new ControlledProcessTerminator(
                Options.Create(new AgentOptions
                {
                    Response = responseOptions ?? new ResponseOptions
                    {
                        DryRun = true,
                        EnableResponseEngine = true,
                        AllowProcessTermination = false
                    }
                }),
                NullLogger<ControlledProcessTerminator>.Instance),
            NullLogger<DryRunResponseEngine>.Instance);
    }

    private static AlertRecord CreateAlert(string decision, string severity)
    {
        return new AlertRecord(
            DateTimeOffset.UtcNow,
            severity,
            "REST_SYSMON",
            decision,
            0.95,
            0.9,
            "test reason",
            "DryRun action",
            @"C:\Tools\demo.exe",
            1234,
            11,
            "File Create",
            new Dictionary<string, object?> { ["event.code"] = 11 });
    }
}
