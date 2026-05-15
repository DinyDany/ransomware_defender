using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class ReportFormattingScriptTests
{
    private const string IsoTimestamp = "2026-05-11T15:07:20.7755692Z";

    [Fact]
    public void FormatHumanDateTime_FormatsIsoUtcTimestampAsLocalHumanTime()
    {
        var helper = FindScript("report_formatting.ps1");
        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(helper)}'; Format-HumanDateTime '{IsoTimestamp}'");

        var expected = DateTimeOffset
            .Parse(IsoTimestamp, CultureInfo.InvariantCulture)
            .ToLocalTime()
            .ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        Assert.Equal(expected, output.Trim());
    }

    [Fact]
    public void FormatHumanLocalDateTime_FormatsIsoUtcTimestampAsLocalHumanTime()
    {
        var helper = FindScript("report_formatting.ps1");
        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(helper)}'; Format-HumanLocalDateTime '{IsoTimestamp}'");

        var expected = DateTimeOffset
            .Parse(IsoTimestamp, CultureInfo.InvariantCulture)
            .ToLocalTime()
            .ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        Assert.Equal(expected, output.Trim());
    }

    [Fact]
    public void FormatHumanLocalDateTime_ReturnsUnknownForEmptyValue()
    {
        var helper = FindScript("report_formatting.ps1");
        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(helper)}'; Format-HumanLocalDateTime ''");

        Assert.Equal("unknown", output.Trim());
    }

    [Fact]
    public void FormatHumanDateTime_FormatsLegacyHealthUtcTimestampAsLocalHumanTime()
    {
        var helper = FindScript("report_formatting.ps1");
        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(helper)}'; Format-HumanDateTime '2026-05-11 15:07:13 UTC'");

        var expected = DateTimeOffset
            .Parse("2026-05-11T15:07:13Z", CultureInfo.InvariantCulture)
            .ToLocalTime()
            .ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        Assert.Equal(expected, output.Trim());
    }

    [Fact]
    public void FormatHumanDateTime_LeavesHumanTimestampStable()
    {
        var helper = FindScript("report_formatting.ps1");
        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(helper)}'; Format-HumanDateTime '05/11/2026 17:07:20'");

        Assert.Equal("05/11/2026 17:07:20", output.Trim());
    }

    [Fact]
    public void ExportDashboardScript_GeneratedAtHeaderIsHumanReadable()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "health_status.json"),
            """{"timestamp":"2026-05-11T15:07:13Z","overall_status":"healthy"}""");

        var outputPath = Path.Combine(workspace.OutputDirectory, "dashboard.html");
        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_dashboard.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputFile",
            outputPath);

        var html = File.ReadAllText(outputPath);
        var generatedAt = Regex.Match(html, @"Generated at: (?<value>[^<]+)</span>").Groups["value"].Value;

        Assert.Matches(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}$", generatedAt);
        Assert.DoesNotContain('T', generatedAt);
        Assert.DoesNotContain('Z', generatedAt);
        Assert.Contains("Health check time</div><div class=\"value compact\">05/11/2026", html);
    }

    [Fact]
    public void ExportDashboardScript_HeaderDatesUseHumanLocalFormat()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "run_metadata.json"),
            """
            {
              "measurement_id": "measurement-1",
              "measurement_name": "Timestamp validation",
              "measurement_type": "Metadata validation",
              "status": "completed",
              "created_at": "2026-05-14T20:40:00Z",
              "started_at": "2026-05-14T20:42:33Z",
              "finished_at": "2026-05-14T20:44:13Z",
              "duration_seconds": 100
            }
            """);
        var outputPath = Path.Combine(workspace.OutputDirectory, "dashboard.html");

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_dashboard.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputFile",
            outputPath);

        var html = File.ReadAllText(outputPath);
        Assert.Matches(@"Generated at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", html);
        Assert.Matches(@"Created at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", html);
        Assert.Matches(@"Started at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", html);
        Assert.Matches(@"Finished at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", html);
        Assert.DoesNotContain("T20:42:33Z", html);
    }

    [Fact]
    public void ExportThesisPackageScript_StartedAndFinishedUseSameLocalFormatter()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "run_metadata.json"),
            """
            {
              "measurement_id": "measurement-1",
              "measurement_name": "Timestamp validation",
              "measurement_type": "Metadata validation",
              "status": "completed",
              "created_at": "2026-05-14T20:40:00Z",
              "started_at": "2026-05-14T20:42:33Z",
              "finished_at": "2026-05-14T20:44:13Z",
              "duration_seconds": 100
            }
            """);

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_thesis_package.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputDirectory",
            workspace.OutputDirectory);

        var summary = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "thesis_measurement_summary.md"));
        Assert.Matches(@"- Export ideje: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", summary);
        Assert.Matches(@"- Created at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", summary);
        Assert.Matches(@"- Started at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", summary);
        Assert.Matches(@"- Finished at: \d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}", summary);
        Assert.DoesNotContain("2026-05-14T20:42:33Z", summary);
    }

    [Fact]
    public void ExportDashboardScript_HeaderContainsMeasurementIdAndCreatesRunMetadata()
    {
        using var workspace = TemporaryWorkspace.Create();
        var outputPath = Path.Combine(workspace.OutputDirectory, "dashboard.html");

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_dashboard.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputFile",
            outputPath,
            "-MeasurementName",
            "DemoSafe metadata validation",
            "-MeasurementType",
            "Metadata validation",
            "-MeasurementId",
            "20260514_143000_demosafe_metadata_validation");

        var html = File.ReadAllText(outputPath);
        Assert.Contains("Measurement ID: 20260514_143000_demosafe_metadata_validation", html);
        Assert.Contains("Measurement: DemoSafe metadata validation", html);
        Assert.Contains("Measurement status: initialized", html);
        Assert.True(File.Exists(Path.Combine(workspace.InputDirectory, "run_metadata.json")));
    }

    [Fact]
    public void ExportThesisPackageScript_ExportTimeIsHumanReadable()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "health_status.json"),
            """{"timestamp":"2026-05-11T15:07:13Z","overall_status":"healthy"}""");

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_thesis_package.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputDirectory",
            workspace.OutputDirectory);

        var summary = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "thesis_measurement_summary.md"));
        var exportTime = Regex.Match(summary, @"^- Export ideje: (?<value>.+)$", RegexOptions.Multiline)
            .Groups["value"]
            .Value
            .Trim();

        Assert.Matches(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}$", exportTime);
        Assert.DoesNotContain('T', exportTime);
        Assert.DoesNotContain('Z', exportTime);
        Assert.Contains("- Health timestamp: 05/11/2026", summary);
    }

    [Fact]
    public void ExportThesisPackageScript_WritesMeasurementIdentifiersWithoutRunIdNa()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "test_evaluation_report.json"),
            """
            {
              "generated_at": "2026-05-11T15:07:13Z",
              "total_scenarios": 0,
              "passed_scenarios": 0,
              "failed_scenarios": 0,
              "scenario_results": []
            }
            """);

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_thesis_package.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputDirectory",
            workspace.OutputDirectory,
            "-MeasurementName",
            "DemoSafe metadata validation",
            "-MeasurementType",
            "Metadata validation",
            "-MeasurementId",
            "20260514_143000_demosafe_metadata_validation");

        var summary = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "thesis_measurement_summary.md"));
        Assert.Contains("## Mérési azonosítók", summary);
        Assert.Contains("- Measurement ID: 20260514_143000_demosafe_metadata_validation", summary);
        Assert.Contains("- Measurement status: initialized", summary);
        Assert.Contains("- Started at:", summary);
        Assert.Contains("- Finished at:", summary);
        Assert.Contains("- Duration:", summary);
        Assert.DoesNotContain("Run ID: n/a", summary);
        Assert.True(File.Exists(Path.Combine(workspace.InputDirectory, "run_metadata.json")));
    }

    [Fact]
    public void ExportThesisPackageScript_DefaultOutputDirectoryContainsMeasurementId()
    {
        using var workspace = TemporaryWorkspace.Create();

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_thesis_package.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-MeasurementName",
            "DemoSafe metadata validation",
            "-MeasurementType",
            "Metadata validation",
            "-MeasurementId",
            "20260514_143000_demosafe_metadata_validation");

        var exportDirectory = Path.Combine(FindRepoRoot(), "logs", "thesis_exports", "20260514_143000_demosafe_metadata_validation");
        try
        {
            Assert.True(Directory.Exists(exportDirectory));
        }
        finally
        {
            if (Directory.Exists(exportDirectory))
            {
                Directory.Delete(exportDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public void ExportDashboardScript_DoesNotMarkIrrelevantControlledReportMissing()
    {
        using var workspace = TemporaryWorkspace.Create();
        var outputPath = Path.Combine(workspace.OutputDirectory, "dashboard.html");

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_dashboard.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputFile",
            outputPath,
            "-MeasurementType",
            "Benign baseline",
            "-MeasurementId",
            "20260514_143000_benign_baseline");

        var html = File.ReadAllText(outputPath);
        Assert.Contains("Controlled termination report is not expected for this measurement type.", html);
        Assert.DoesNotContain("Missing report: controlled_termination_report.json", html);
    }

    [Fact]
    public void ExportThesisPackageScript_CopiedJsonTimestampsRemainIso()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "detection_report.json"),
            $$"""
            {
              "generated_at": "{{IsoTimestamp}}",
              "total_decisions": 1,
              "allow_count": 0,
              "warn_count": 0,
              "block_count": 1,
              "blocked_events": [
                {
                  "timestamp": "{{IsoTimestamp}}",
                  "decision": "block"
                }
              ]
            }
            """);

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_thesis_package.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputDirectory",
            workspace.OutputDirectory);

        var copiedJson = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "detection_report.json"));

        Assert.Contains($"\"timestamp\": \"{IsoTimestamp}\"", copiedJson);
        Assert.Contains($"\"generated_at\": \"{IsoTimestamp}\"", copiedJson);
    }

    [Fact]
    public void MeasurementMetadataScript_WritesIsoUtcCreatedAtAndHumanLocalCreatedAt()
    {
        using var workspace = TemporaryWorkspace.Create();
        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(FindScript("report_formatting.ps1"))}'; . '{EscapePowerShellPath(FindScript("measurement_metadata.ps1"))}'; $m = Get-MeasurementMetadata -SourceDirectory '{EscapePowerShellPath(workspace.InputDirectory)}' -LogsDirectory '{EscapePowerShellPath(workspace.InputDirectory)}' -MeasurementName 'Metadata timestamp validation' -MeasurementType 'Metadata validation' -MeasurementId 'measurement-iso' -ActiveProfile 'DemoSafe' -DryRun $true -Status 'running' -StartedAt '2026-05-14T20:42:33Z' -CreateIfMissing; $m | ConvertTo-Json -Depth 8");

        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;
        var createdAt = root.GetProperty("created_at").GetString()!;
        var startedAt = root.GetProperty("started_at").GetString()!;
        var createdAtLocal = root.GetProperty("created_at_local").GetString()!;

        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T", createdAt);
        Assert.Equal(TimeSpan.Zero, DateTimeOffset.Parse(createdAt, CultureInfo.InvariantCulture).Offset);
        Assert.Equal("2026-05-14T20:42:33.0000000Z", DateTimeOffset.Parse(startedAt, CultureInfo.InvariantCulture).ToUniversalTime().UtcDateTime.ToString("o"));
        Assert.Matches(@"^\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2}$", createdAtLocal);
    }

    [Fact]
    public void MeasurementMetadataScript_ScopesScenarioRunsToCurrentMeasurement()
    {
        using var workspace = TemporaryWorkspace.Create();
        var simulatorRuns = Path.Combine(workspace.InputDirectory, "simulator_runs");
        Directory.CreateDirectory(simulatorRuns);
        var oldRunPath = Path.Combine(simulatorRuns, "old.json");
        File.WriteAllText(
            oldRunPath,
            """{"run_id":"old-run","scenario":"benign-small","started_at":"2026-05-14T19:00:00Z"}""");
        File.SetCreationTimeUtc(oldRunPath, DateTime.Parse("2026-05-14T19:00:00Z", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal));
        File.SetLastWriteTimeUtc(oldRunPath, DateTime.Parse("2026-05-14T19:00:00Z", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal));
        var touchedOldRunPath = Path.Combine(simulatorRuns, "touched-old.json");
        File.WriteAllText(
            touchedOldRunPath,
            """{"run_id":"touched-old-run","scenario":"benign-editor","started_at":"2026-05-14T19:30:00Z"}""");
        File.SetLastWriteTimeUtc(touchedOldRunPath, DateTime.UtcNow);
        File.WriteAllText(
            Path.Combine(simulatorRuns, "new.json"),
            """{"run_id":"new-run","scenario":"benign-small","started_at":"2026-05-14T20:45:00Z"}""");
        File.WriteAllText(
            Path.Combine(simulatorRuns, "matching-measurement.json"),
            """{"run_id":"matching-run","measurement_id":"measurement-scope","scenario":"benign-small","started_at":"2026-05-14T19:00:00Z"}""");

        var output = RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            $". '{EscapePowerShellPath(FindScript("report_formatting.ps1"))}'; . '{EscapePowerShellPath(FindScript("measurement_metadata.ps1"))}'; $m = Get-MeasurementMetadata -SourceDirectory '{EscapePowerShellPath(workspace.InputDirectory)}' -LogsDirectory '{EscapePowerShellPath(workspace.InputDirectory)}' -MeasurementName 'Metadata scope validation' -MeasurementType 'Metadata validation' -MeasurementId 'measurement-scope' -ActiveProfile 'DemoSafe' -DryRun $true -Status 'running' -StartedAt '2026-05-14T20:42:33Z' -CreateIfMissing; $m | ConvertTo-Json -Depth 8");

        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;
        var runIds = root.GetProperty("scenario_run_ids")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToArray();

        Assert.Equal(2, root.GetProperty("scenario_run_count").GetInt32());
        Assert.Contains("new-run", runIds);
        Assert.Contains("matching-run", runIds);
        Assert.DoesNotContain("old-run", runIds);
        Assert.DoesNotContain("touched-old-run", runIds);
    }

    [Fact]
    public void ExportDashboardScript_FiltersStaleScenarioResultsToMeasurementScope()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "run_metadata.json"),
            """
            {
              "measurement_id": "measurement-current",
              "measurement_name": "Scope validation",
              "measurement_type": "DemoSafe safe test",
              "status": "completed",
              "started_at": "2026-05-14T20:42:33Z",
              "finished_at": "2026-05-14T20:44:13Z",
              "scenario_run_count": 1,
              "scenario_run_ids": ["current-run"]
            }
            """);
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "test_evaluation_report.json"),
            """
            {
              "total_scenarios": 2,
              "passed_scenarios": 2,
              "failed_scenarios": 0,
              "scenario_results": [
                {
                  "measurement_id": "measurement-old",
                  "scenario": "old-benign",
                  "run_id": "old-run",
                  "started_at": "2026-05-14T19:00:00Z",
                  "finished_at": "2026-05-14T19:00:03Z",
                  "expected_result": "allow",
                  "test_passed": true,
                  "allow_count": 1,
                  "warn_count": 0,
                  "block_count": 0
                },
                {
                  "measurement_id": "measurement-current",
                  "scenario": "benign-small",
                  "run_id": "current-run",
                  "started_at": "2026-05-14T20:43:00Z",
                  "finished_at": "2026-05-14T20:43:03Z",
                  "expected_result": "allow",
                  "test_passed": true,
                  "allow_count": 1,
                  "warn_count": 0,
                  "block_count": 0
                }
              ]
            }
            """);
        var outputPath = Path.Combine(workspace.OutputDirectory, "dashboard.html");

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_dashboard.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputFile",
            outputPath);

        var html = File.ReadAllText(outputPath);
        Assert.Contains("Total scenarios</div><div class=\"value\">1</div>", html);
        Assert.Contains("benign-small", html);
        Assert.DoesNotContain("old-benign", html);
    }

    [Fact]
    public void ExportThesisPackageScript_FiltersStaleScenarioResultsToMeasurementScope()
    {
        using var workspace = TemporaryWorkspace.Create();
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "run_metadata.json"),
            """
            {
              "measurement_id": "measurement-current",
              "measurement_name": "Scope validation",
              "measurement_type": "DemoSafe safe test",
              "status": "completed",
              "started_at": "2026-05-14T20:42:33Z",
              "finished_at": "2026-05-14T20:44:13Z",
              "scenario_run_count": 1,
              "scenario_run_ids": ["current-run"]
            }
            """);
        File.WriteAllText(
            Path.Combine(workspace.InputDirectory, "test_evaluation_report.json"),
            """
            {
              "total_scenarios": 2,
              "passed_scenarios": 1,
              "failed_scenarios": 1,
              "scenario_results": [
                {
                  "measurement_id": "measurement-old",
                  "scenario": "old-suspicious",
                  "run_id": "old-run",
                  "started_at": "2026-05-14T19:00:00Z",
                  "finished_at": "2026-05-14T19:00:03Z",
                  "expected_result": "warn_or_block",
                  "test_passed": false,
                  "allow_count": 1,
                  "warn_count": 0,
                  "block_count": 0
                },
                {
                  "measurement_id": "measurement-current",
                  "scenario": "benign-small",
                  "run_id": "current-run",
                  "started_at": "2026-05-14T20:43:00Z",
                  "finished_at": "2026-05-14T20:43:03Z",
                  "expected_result": "allow",
                  "test_passed": true,
                  "allow_count": 1,
                  "warn_count": 0,
                  "block_count": 0
                }
              ]
            }
            """);

        RunPowerShell(
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            FindScript("export_thesis_package.ps1"),
            "-InputDirectory",
            workspace.InputDirectory,
            "-OutputDirectory",
            workspace.OutputDirectory);

        var summary = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "thesis_measurement_summary.md"));
        Assert.Contains("- Osszes forgatokonyv: 1", summary);
        Assert.Contains("benign-small", summary);
        Assert.DoesNotContain("old-suspicious", summary);
    }

    private static string RunPowerShell(params string[] arguments)
    {
        var executable = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start PowerShell.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(
            process.ExitCode == 0,
            $"PowerShell exited with {process.ExitCode}.{Environment.NewLine}STDOUT:{Environment.NewLine}{stdout}{Environment.NewLine}STDERR:{Environment.NewLine}{stderr}");

        return stdout;
    }

    private static string EscapePowerShellPath(string path)
    {
        return path.Replace("'", "''", StringComparison.Ordinal);
    }

    private static string FindScript(string scriptName)
    {
        var candidate = Path.Combine(FindRepoRoot(), "scripts", scriptName);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new FileNotFoundException($"Could not locate scripts/{scriptName}.");
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "scripts");
            if (Directory.Exists(candidate))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private sealed class TemporaryWorkspace : IDisposable
    {
        private readonly string _rootDirectory;

        private TemporaryWorkspace(string rootDirectory)
        {
            _rootDirectory = rootDirectory;
            InputDirectory = Path.Combine(rootDirectory, "input");
            OutputDirectory = Path.Combine(rootDirectory, "output");
            Directory.CreateDirectory(InputDirectory);
            Directory.CreateDirectory(OutputDirectory);
        }

        public string InputDirectory { get; }

        public string OutputDirectory { get; }

        public static TemporaryWorkspace Create()
        {
            var rootDirectory = Path.Combine(Path.GetTempPath(), "ransomware-defender-tests", Guid.NewGuid().ToString("N"));
            return new TemporaryWorkspace(rootDirectory);
        }

        public void Dispose()
        {
            if (Directory.Exists(_rootDirectory))
            {
                Directory.Delete(_rootDirectory, recursive: true);
            }
        }
    }
}
