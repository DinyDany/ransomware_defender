using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace RansomwareDefense.Agent.Reporting;

/// <summary>Rebuilds summaries from preserved evidence without running monitors or models.</summary>
public static class MeasurementReportReplay
{
    public static async Task RebuildAsync(string sourceDirectory, string outputDirectory)
    {
        var source = Path.GetFullPath(sourceDirectory);
        var output = Path.GetFullPath(outputDirectory);
        if (source == output || Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new InvalidOperationException("Reconstruction requires a new, empty output directory.");
        Directory.CreateDirectory(output);
        foreach (var path in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(path);
            if (Path.GetExtension(path) == ".json" || name is "events.jsonl" or "simulator_events.jsonl")
                File.Copy(path, Path.Combine(output, name));
        }
        var scenarios = Path.Combine(source, "simulator_runs");
        if (Directory.Exists(scenarios))
        {
            Directory.CreateDirectory(Path.Combine(output, "simulator_runs"));
            foreach (var path in Directory.EnumerateFiles(scenarios, "*.json")) File.Copy(path, Path.Combine(output, "simulator_runs", Path.GetFileName(path)));
        }
        var metadataPath = Path.Combine(output, "run_metadata.json");
        var metadata = JsonNode.Parse(await File.ReadAllTextAsync(metadataPath))!.AsObject();
        var quality = "unknown";
        var shutdownPath = Path.Combine(output, "measurement_shutdown.json");
        if (File.Exists(shutdownPath)) quality = JsonNode.Parse(await File.ReadAllTextAsync(shutdownPath))?["data_quality"]?.GetValue<string>() ?? quality;
        var diagnostics = Path.Combine(output, "logger_diagnostics.json");
        if (File.Exists(diagnostics) && JsonNode.Parse(await File.ReadAllTextAsync(diagnostics))?["logging_write_failures"]?.GetValue<long>() > 0) quality = "incomplete";
        metadata["data_quality"] = quality;
        metadata["reconstructed_from_existing_logs"] = true;
        metadata["reconstruction_note"] = "Missing events cannot be reconstructed; original evidence was not modified.";
        await File.WriteAllTextAsync(metadataPath, metadata.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        var options = new AgentOptions
        {
            Profile = metadata["active_profile"]?.GetValue<string>() ?? "DemoSafe",
            TargetDirectory = metadata["target_directory"]?.GetValue<string>()
                ?? RansomwareDefense.Measurements.MeasurementTestDirectory.DefaultPath,
            JsonLogPath = Path.Combine(output, "events.jsonl"),
            DetectionReportPath = Path.Combine(output, "detection_report.json"),
            TestEvaluationReportPath = Path.Combine(output, "test_evaluation_report.json"),
            AlertsLogPath = Path.Combine(source, "alerts.jsonl"),
            AlertReportPath = Path.Combine(output, "alert_report.json"),
            ResponseActionsLogPath = Path.Combine(source, "response_actions.jsonl"),
            ResponseReportPath = Path.Combine(output, "response_report.json"),
            FileActivityModelComparisonReportPath = Path.Combine(output, "file_activity_model_comparison_report.json"),
            SilradMlDecisionReportPath = Path.Combine(output, "silrad_ml_decision_report.json"),
            SysmonEventCoverageReportPath = Path.Combine(output, "sysmon_event_coverage_report.json")
        };
        if (File.Exists(Path.Combine(source, "controller_measurement.json")))
            options.Model.InputRepresentation = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(source, "controller_measurement.json")))?["representation"]?.GetValue<string>() ?? "legacy_event_features";
        var reports = new DetectionReportService(Options.Create(options), NullLogger<DetectionReportService>.Instance);
        await reports.WriteReportAsync();
        if (!File.Exists(options.TestEvaluationReportPath)) throw new InvalidOperationException("Report reconstruction failed.");
    }
}
