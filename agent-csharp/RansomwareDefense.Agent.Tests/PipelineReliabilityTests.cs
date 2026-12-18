using System.Text.Json;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Features;
using RansomwareDefense.Agent.Logging;
using RansomwareDefense.Agent.Monitoring;
using RansomwareDefense.Agent.Reporting;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class PipelineReliabilityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rd-pipeline-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task BurstIsCollectedAndDrainedWithoutLosingCreatedFiles()
    {
        var watch = Path.Combine(_root, "watch");
        var options = Options.Create(new AgentOptions { WatchDirectories = [watch], JsonLogPath = Path.Combine(_root, "events.jsonl"), LoggerDiagnosticsPath = Path.Combine(_root, "diagnostics.json") });
        var status = new MonitoringRuntimeStatus();
        await using var events = new JsonEventLogger(options, status);
        var monitor = new FileActivityMonitor(options, new SlidingWindowAggregator(TimeSpan.FromSeconds(5)), events, NullLogger<FileActivityMonitor>.Instance, status);
        await monitor.StartAsync(CancellationToken.None);
        // Wait for the startup log, then create an actual filesystem burst.
        await events.FlushAsync();
        const int count = 3000;
        for (var index = 0; index < count; index++) File.WriteAllText(Path.Combine(watch, $"sample-{index}.txt"), "benign test content");
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await events.FlushAsync();
            var seen = await CreatedFilesAsync(options.Value.JsonLogPath);
            if (seen.Count == count) break;
            await Task.Delay(50);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await monitor.DrainAsync(timeout.Token);
        await events.FlushAsync(timeout.Token);
        Assert.Equal(count, (await CreatedFilesAsync(options.Value.JsonLogPath)).Count);
        Assert.False(status.HasFailures, string.Join("; ", status.Failures));
        using var snapshot = JsonDocument.Parse(JsonSerializer.Serialize(status.Snapshot()));
        Assert.All(snapshot.RootElement.GetProperty("sources").EnumerateObject(), item => Assert.Equal(0, item.Value.GetProperty("pending").GetInt64()));
        await monitor.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task LoggerFlushIncludesAllPreviouslyEnqueuedLines()
    {
        var options = Options.Create(new AgentOptions { JsonLogPath = Path.Combine(_root, "events.jsonl") });
        await using var events = new JsonEventLogger(options);
        await Task.WhenAll(Enumerable.Range(0, 10000).Select(index => events.EnqueueAsync("queued", new { index })));
        await events.FlushAsync();
        var lines = await File.ReadAllLinesAsync(options.Value.JsonLogPath);
        Assert.Equal(10000, lines.Length);
        Assert.Equal(10000, lines.Select(line => JsonDocument.Parse(line).RootElement.GetProperty("payload").GetProperty("index").GetInt32()).Distinct().Count());
    }

    [Fact]
    public async Task WriteFailureIsVisibleInCollectionHealth()
    {
        Directory.CreateDirectory(_root);
        var blocker = Path.Combine(_root, "not-a-directory");
        await File.WriteAllTextAsync(blocker, "fixture");
        var options = Options.Create(new AgentOptions { JsonLogPath = Path.Combine(blocker, "events.jsonl"), LoggerDiagnosticsPath = Path.Combine(_root, "diagnostics.json") });
        var status = new MonitoringRuntimeStatus();
        await using var events = new JsonEventLogger(options, status);
        await events.WriteAsync("must_not_disappear_silently", new { value = 1 });
        await events.FlushAsync();
        Assert.True(status.HasFailures);
        Assert.Equal(1, events.InstanceWriteFailureCount);
        Assert.True(File.Exists(options.Value.LoggerDiagnosticsPath));
    }

    [Fact]
    public async Task RebuildIncludesCompletedScenarioAndDoesNotDoubleCountPredictionAndResponse()
    {
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        var start = DateTimeOffset.UtcNow.AddMinutes(-1);
        var finish = start.AddSeconds(10);
        await File.WriteAllTextAsync(Path.Combine(source, "run_metadata.json"), JsonSerializer.Serialize(new
        {
            measurement_id = "case", active_profile = "DemoSafe", started_at = start, finished_at = finish,
            measurement_name = "case", measurement_type = "test", dry_run = true, status = "completed",
            scenario_run_ids = new[] { "own" }
        }));
        await File.WriteAllTextAsync(Path.Combine(source, "events.jsonl"), string.Join(Environment.NewLine, new[] {
            JsonSerializer.Serialize(new { timestamp = start.AddSeconds(1), eventType = "SILRAD_ML_DECISION", payload = new { source="SILRAD_ML_MODEL", ml_decision="allow", ml_probability=.1 } }),
            JsonSerializer.Serialize(new { timestamp = start.AddSeconds(1), eventType = "response_decision", payload = new { source="SILRAD_ML_MODEL", decision="allow", ransomware_probability=.1 } })
        }));
        await File.WriteAllTextAsync(Path.Combine(source, "simulator_events.jsonl"), string.Join(Environment.NewLine, new[] {
            JsonSerializer.Serialize(new { timestamp = start, eventType = "simulator_scenario_start", payload = new { scenario="benign-small", run_id="own", started_at=start, target_directory=_root, measurement_id="case" } }),
            JsonSerializer.Serialize(new { timestamp = finish, eventType = "simulator_scenario_end", payload = new { scenario="benign-small", run_id="own", finished_at=finish, measurement_id="case", summary_path="" } })
        }));
        var original = await File.ReadAllTextAsync(Path.Combine(source, "run_metadata.json"));
        var output = Path.Combine(_root, "rebuilt");
        await MeasurementReportReplay.RebuildAsync(source, output);
        using var detection = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "detection_report.json")));
        Assert.Equal(1, detection.RootElement.GetProperty("total_decisions").GetInt32());
        using var test = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "test_evaluation_report.json")));
        Assert.Equal(1, test.RootElement.GetProperty("total_scenarios").GetInt32());
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(source, "run_metadata.json")));
    }

    [Fact]
    public async Task ActualAgentAcknowledgesDrainedShutdownAndWritesAllSixScenarioResults()
    {
        var executableDirectory = Path.Combine(_root, "host");
        var logs = Path.Combine(_root, "logs");
        var watch = Path.Combine(_root, "watch");
        Directory.CreateDirectory(executableDirectory);
        Directory.CreateDirectory(logs);
        Directory.CreateDirectory(watch);
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !Directory.Exists(Path.Combine(repository.FullName, "agent-csharp/RansomwareDefense.Agent/bin/Debug/net8.0"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var buildDirectory = Path.Combine(repository!.FullName, "agent-csharp/RansomwareDefense.Agent/bin/Debug/net8.0");
        foreach (var path in Directory.EnumerateFiles(buildDirectory, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(executableDirectory, Path.GetRelativePath(buildDirectory, path));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(path, destination);
        }
        var options = new AgentOptions
        {
            Profile = "DemoSafe", WatchDirectories = [watch], TargetDirectory = watch,
            MeasurementStopRequestPath = Path.Combine(logs, "measurement_stop.request"),
            JsonLogPath = Path.Combine(logs, "events.jsonl"), CsvFeaturePath = Path.Combine(logs, "features.csv"),
            DetectionReportPath = Path.Combine(logs, "detection_report.json"),
            TestEvaluationReportPath = Path.Combine(logs, "test_evaluation_report.json"),
            AlertsLogPath = Path.Combine(logs, "alerts.jsonl"), AlertReportPath = Path.Combine(logs, "alert_report.json"),
            ResponseActionsLogPath = Path.Combine(logs, "response_actions.jsonl"), ResponseReportPath = Path.Combine(logs, "response_report.json"),
            LoggerDiagnosticsPath = Path.Combine(logs, "logger_diagnostics.json"),
            FileActivityModelComparisonReportPath = Path.Combine(logs, "file_activity_model_comparison_report.json"),
            SilradMlDecisionReportPath = Path.Combine(logs, "silrad_ml_decision_report.json"),
            SysmonEventCoverageReportPath = Path.Combine(logs, "sysmon_event_coverage_report.json"),
            HealthStatusPath = Path.Combine(logs, "health_status.json")
        };
        options.Model.Mode = "Mock";
        options.Model.FeatureColumnsPath = Path.Combine(repository.FullName, "ml-python/models/silrad_feature_columns.json");
        options.Monitoring.EnableSysmonEventMonitor = false;
        options.Monitoring.EnableFileActivityMonitor = true;
        options.TrainingData.Mode = "Disabled";
        var config = JsonSerializer.Serialize(options);
        await File.WriteAllTextAsync(Path.Combine(executableDirectory, "appsettings.json"), config);
        await File.WriteAllTextAsync(Path.Combine(executableDirectory, "appsettings.DemoSafe.json"), config);
        var start = DateTimeOffset.UtcNow;
        await File.WriteAllTextAsync(Path.Combine(logs, "run_metadata.json"), JsonSerializer.Serialize(new
        {
            measurement_id = "host_case", active_profile = "DemoSafe", started_at = start, measurement_name = "host test",
            measurement_type = "test", dry_run = true, status = "running", scenario_run_ids = Enumerable.Range(0, 6).Select(i => "run" + i).ToArray()
        }));
        var processInfo = new ProcessStartInfo("dotnet") { WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        processInfo.ArgumentList.Add(Path.Combine(executableDirectory, "RansomwareDefense.Agent.dll"));
        using var process = Process.Start(processInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            var readyBy = DateTime.UtcNow.AddSeconds(15);
            var ready = false;
            while (DateTime.UtcNow < readyBy && !process.HasExited)
            {
                if (File.Exists(options.JsonLogPath))
                {
                    await using var shared = new FileStream(options.JsonLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(shared);
                    if ((await reader.ReadToEndAsync()).Contains("watch_directory_started")) { ready = true; break; }
                }
                await Task.Delay(50);
            }
            Assert.True(ready, "The actual watcher did not start. " + (process.HasExited ? await stdout + await stderr : "Process still running."));
            var markerLines = new List<string>();
            for (var index = 0; index < 6; index++)
            {
                var now = DateTimeOffset.UtcNow;
                markerLines.Add(JsonSerializer.Serialize(new { timestamp=now, eventType="simulator_scenario_start", payload=new { run_id="run"+index, scenario="benign-small", started_at=now, target_directory=watch, measurement_id="host_case" } }));
                for (var file = 0; file < 100; file++) File.WriteAllText(Path.Combine(watch, $"run-{index}-{file}.txt"), "benign test data");
                var end = DateTimeOffset.UtcNow;
                markerLines.Add(JsonSerializer.Serialize(new { timestamp=end, eventType="simulator_scenario_end", payload=new { run_id="run"+index, scenario="benign-small", finished_at=end, summary_path="", measurement_id="host_case" } }));
            }
            await File.WriteAllLinesAsync(Path.Combine(logs, "simulator_events.jsonl"), markerLines);
            await Task.Delay(250); // Allow the OS to deliver the final filesystem notifications.
            await File.WriteAllTextAsync(options.MeasurementStopRequestPath, "stop");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
            using var ack = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(logs, "measurement_shutdown.json")));
            Assert.True(ack.RootElement.GetProperty("drain_completed").GetBoolean(), await stderr);
            Assert.Equal("complete", ack.RootElement.GetProperty("data_quality").GetString());
            Assert.Equal(600, (await CreatedFilesAsync(options.JsonLogPath)).Count);
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(options.TestEvaluationReportPath));
            Assert.Equal(6, report.RootElement.GetProperty("total_scenarios").GetInt32());
            var inconclusive = report.RootElement.GetProperty("scenario_results").EnumerateArray().Where(row => row.GetProperty("evaluation_status").GetString() == "inconclusive").ToArray();
            Assert.NotEmpty(inconclusive);
            Assert.All(inconclusive, row => Assert.Equal(JsonValueKind.Null, row.GetProperty("detection_rate").ValueKind));
        }
        finally
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); }
            await stdout; await stderr;
        }
    }

    private static async Task<HashSet<string>> CreatedFilesAsync(string path)
    {
        if (!File.Exists(path)) return [];
        var result = new HashSet<string>();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync() is { } line)
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                if (json.RootElement.GetProperty("eventType").GetString() != "file_activity") continue;
                var payload = json.RootElement.GetProperty("payload");
                if (payload.GetProperty("activity").GetString() == "created") result.Add(payload.GetProperty("path").GetString()!);
            }
            catch (JsonException) { }
        }
        return result;
    }

    public void Dispose()
    {
        var path = Path.GetFullPath(_root);
        if (!path.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe cleanup path");
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
}
