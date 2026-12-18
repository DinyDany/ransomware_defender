using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

[Trait("Category", "Integration")]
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

    private const string MeasurementId = "20260511_150700_demosafe_metadata_validation";
    private const string MeasurementName = "DemoSafe metadata validation";
    private const string CreatedAt = "2026-05-11T15:06:55Z";
    private const string StartedAt = "2026-05-11T15:07:00Z";
    private const string FinishedAt = "2026-05-11T15:08:40Z";

    private static string LocalTime(string iso, string format = "MM/dd/yyyy HH:mm:ss") =>
        DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).ToLocalTime().ToString(format, CultureInfo.InvariantCulture);

    [Fact]
    public void ExportDashboardScript_RecordsExportTimeInManifestAndShowsMeasurementTime()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteReport("health_status.json", new { timestamp = IsoTimestamp, overall_status = "healthy" });

        var before = DateTimeOffset.UtcNow;
        var html = workspace.ExportDashboard();
        var after = DateTimeOffset.UtcNow;

        var generated = workspace.Manifest.GetProperty("generated_at").GetDateTimeOffset();
        Assert.Equal(TimeSpan.Zero, generated.Offset);
        Assert.InRange(generated, before, after);
        Assert.Equal("included", workspace.ReportStatus("health_status.json"));
        Assert.Contains(LocalTime(StartedAt), html);
        Assert.DoesNotContain("Generated at:", html);
    }

    [Fact]
    public void ExportDashboardScript_HeaderDatesUseHumanLocalFormat()
    {
        using var workspace = TemporaryWorkspace.Measurement();

        var html = workspace.ExportDashboard();

        Assert.Contains($"<span>{LocalTime(StartedAt)} – {LocalTime(FinishedAt, "HH:mm:ss")}</span>", html);
        Assert.Contains("<span>(100s)</span>", html);
        Assert.DoesNotContain(StartedAt, html);
        Assert.DoesNotContain(FinishedAt, html);
    }

    [Fact]
    public void ExportThesisPackageScript_StartedAndFinishedUseSameLocalFormatter()
    {
        using var workspace = TemporaryWorkspace.Measurement();

        var summary = workspace.ExportPackage();

        Assert.Equal(CreatedAt, JsonSerializer.Deserialize<JsonElement>(
            File.ReadAllBytes(Path.Combine(workspace.OutputDirectory, "run_metadata.json"))).GetProperty("created_at").GetString());
        Assert.Contains($"- Kezdés – {LocalTime(StartedAt)}", summary);
        Assert.Contains($"- Befejezés – {LocalTime(FinishedAt)}", summary);
        Assert.DoesNotContain(StartedAt, summary);
    }

    [Fact]
    public void ExportDashboardScript_UsesArchivedMetadataWithoutChangingSource()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        var metadata = File.ReadAllBytes(workspace.MetadataPath);

        var html = workspace.ExportDashboard();

        Assert.Contains($"<h1>{MeasurementName}</h1>", html);
        Assert.Contains($"Export source: logs/runs/{MeasurementId}", html.Replace('\\', '/'));
        Assert.Equal(MeasurementId, workspace.Manifest.GetProperty("measurement_id").GetString());
        Assert.Equal(metadata, File.ReadAllBytes(workspace.MetadataPath));
    }

    [Fact]
    public void ExportThesisPackageScript_SeparatesExportAndHealthTimesFromMeasurement()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteReport("health_status.json", new { timestamp = IsoTimestamp, overall_status = "healthy" });

        var before = DateTimeOffset.UtcNow;
        var summary = workspace.ExportPackage();
        var generated = workspace.Manifest.GetProperty("generated_at").GetDateTimeOffset();
        Assert.InRange(generated, before, DateTimeOffset.UtcNow);
        Assert.Equal("included", workspace.ReportStatus("health_status.json"));
        var snapshot = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(workspace.OutputDirectory, "health_status.json")));
        Assert.Equal(IsoTimestamp, snapshot.GetProperty("timestamp").GetString());
        Assert.DoesNotContain("Export ideje", summary);
        Assert.DoesNotContain(LocalTime(IsoTimestamp), summary);
    }

    [Fact]
    public void ExportThesisPackageScript_WritesMeasurementIdentifiersWithoutRunIdNa()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        var metadata = File.ReadAllBytes(workspace.MetadataPath);

        var summary = workspace.ExportPackage();

        Assert.Contains("## Mérés", summary);
        Assert.Contains($"- Azonosító – {MeasurementId}", summary);
        Assert.StartsWith($"# {MeasurementName}", summary);
        Assert.Contains("- Állapot – completed", summary);
        Assert.Contains("- Időtartam – 100s", summary);
        Assert.DoesNotContain("Run ID: n/a", summary);
        Assert.Equal(metadata, File.ReadAllBytes(Path.Combine(workspace.OutputDirectory, "run_metadata.json")));
        Assert.Equal(metadata, File.ReadAllBytes(workspace.MetadataPath));
    }

    [Fact]
    public void ExportThesisPackageScript_SeparateOutputDirectoryContainsMeasurementId()
    {
        using var workspace = TemporaryWorkspace.Measurement();

        workspace.Export("export_thesis_package.ps1", "-CreateSeparateThesisExport");

        var exportDirectory = Path.Combine(workspace.LogsDirectory, "thesis_exports", MeasurementId);
        Assert.True(File.Exists(Path.Combine(exportDirectory, "thesis_measurement_summary.md")));
        Assert.True(File.Exists(Path.Combine(exportDirectory, "dashboard.html")));
        Assert.False(File.Exists(Path.Combine(workspace.InputDirectory, "dashboard.html")));
    }

    [Fact]
    public void ExportDashboardScript_DoesNotMarkIrrelevantControlledReportMissing()
    {
        using var workspace = TemporaryWorkspace.Measurement("Benign baseline");

        var html = workspace.ExportDashboard();

        Assert.Contains($"<h1>{MeasurementName}</h1>", html);
        Assert.DoesNotContain("Missing report: controlled_termination_report.json", html);
        Assert.DoesNotContain("Controlled Termination Summary", html);
        Assert.DoesNotContain("Controlled termination report is not expected", html);
    }

    [Fact]
    public void ExportThesisPackageScript_CopiedJsonTimestampsRemainIso()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteReport("detection_report.json", new
        {
            measurement_id = MeasurementId,
            generated_at = IsoTimestamp,
            total_decisions = 1,
            blocked_events = new[] { new { timestamp = IsoTimestamp } }
        });
        var original = File.ReadAllBytes(Path.Combine(workspace.InputDirectory, "detection_report.json"));

        workspace.ExportPackage();

        var copy = File.ReadAllBytes(Path.Combine(workspace.OutputDirectory, "detection_report.json"));
        Assert.Equal(original, copy);
        using var document = JsonDocument.Parse(copy);
        Assert.Equal(IsoTimestamp, document.RootElement.GetProperty("generated_at").GetString());
        Assert.Equal(IsoTimestamp, document.RootElement.GetProperty("blocked_events")[0].GetProperty("timestamp").GetString());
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
    public void ExportDashboardScript_ShowsOnlyBoundReports()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteScenarios();
        workspace.WriteCounters();

        var html = workspace.ExportDashboard();

        Assert.Equal("included", workspace.ReportStatus("test_evaluation_report.json"));
        Assert.Contains("<dt>Test cases</dt><dd>1</dd>", html);
        Assert.Contains("benign-small", html);
        Assert.Contains("<dt>Alerts</dt><dd>1</dd>", html);
        Assert.Contains("<dt>Proposed actions</dt><dd>1</dd>", html);
        Assert.Contains("<dt>Real actions</dt><dd>0</dd>", html);
        Assert.DoesNotContain("old-benign", html);
    }

    [Fact]
    public void ExportThesisPackageScript_ShowsOnlyBoundReports()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteScenarios();
        workspace.WriteCounters();
        workspace.WriteReport("benign_baseline_report.json", new { measurement_id = "other", total_benign_scenarios = 99 });

        var summary = workspace.ExportPackage();

        Assert.Contains("- Összes forgatókönyv – 1", summary);
        Assert.Contains("| benign-small | 1 | 0 | 0 | passed |", summary);
        Assert.DoesNotContain("old-benign", summary);
        Assert.Contains("- Döntések a teljes mérésben – 1", summary);
        Assert.Contains("- Riasztások – 1", summary);
        Assert.Contains("- Összes válaszművelet – 1", summary);
        Assert.Equal("excluded", workspace.ReportStatus("benign_baseline_report.json"));
        Assert.DoesNotContain("Jóindulatú tesztek", summary);
    }

    [Fact]
    public void ExportThesisPackageScript_FlagsRealActionInDryRunInBothOutputs()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteScenarios();
        workspace.WriteReport("response_report.json", new { measurement_id = MeasurementId, real_actions = 1 });
        var summary = workspace.ExportPackage();
        var html = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "dashboard.html"));
        const string warning = "A naplózott beavatkozás ellentmond a megfigyelő profilnak.";
        Assert.Contains(warning, summary);
        Assert.Contains(warning, System.Net.WebUtility.HtmlDecode(html));
        Assert.Equal("incomplete", workspace.Manifest.GetProperty("data_quality").GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Export_RejectsMixedScenariosForeignIdsAndUnboundCounters(bool package)
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteScenarios(includeForeign: true);
        workspace.WriteReport("alert_report.json", new { measurement_id = "other", alert_count = 421 });
        workspace.WriteReport("response_report.json", new { generated_at = IsoTimestamp, total_response_actions = 160, dry_run_actions = 160 });
        workspace.WriteReport("detection_report.json", new
        {
            measurement_id = MeasurementId,
            total_decisions = 186,
            blocked_events = new[] { new { timestamp = "2026-05-10T12:00:00Z" } }
        });

        var result = package ? workspace.ExportPackage() : workspace.ExportDashboard();

        foreach (var file in new[] { "test_evaluation_report.json", "alert_report.json", "response_report.json", "detection_report.json" })
        {
            Assert.Equal("excluded", workspace.ReportStatus(file));
            Assert.False(File.Exists(Path.Combine(workspace.OutputDirectory, file)));
        }
        Assert.DoesNotContain("old-benign", result);
        Assert.DoesNotContain("benign-small", result);
        Assert.DoesNotContain("- Döntések a teljes mérésben – 186", result);
        Assert.DoesNotContain("- Riasztások – 421", result);
        Assert.DoesNotContain("- Összes válaszművelet – 160", result);
        Assert.DoesNotContain("<dt>Alerts</dt><dd>421</dd>", result);
        Assert.DoesNotContain("<dt>Proposed actions</dt><dd>160</dd>", result);
        Assert.DoesNotContain(@"Total evaluations (ML + heuristic)</div><div class=""value"">186</div>", result);
    }

    [Fact]
    public void ExportTestReportScript_FiltersStaleScenarioResultsToMeasurementScope()
    {
        using var workspace = TemporaryWorkspace.Measurement();
        workspace.WriteScenarios(includeForeign: true);

        workspace.Export("export_test_report.ps1", "-OutputDirectory", workspace.OutputDirectory);

        var summary = File.ReadAllText(Path.Combine(workspace.OutputDirectory, "test_evaluation_summary.md"));
        Assert.Contains("- Total scenarios: 1", summary);
        Assert.Contains("- Passed scenarios: 1", summary);
        Assert.Contains("benign-small", summary);
        Assert.DoesNotContain("old-benign", summary);
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(workspace.InputDirectory, "test_evaluation_report.json")));
        var row = Assert.Single(report.RootElement.GetProperty("scenario_results").EnumerateArray());
        Assert.Equal("current-run", row.GetProperty("run_id").GetString());

        var html = workspace.ExportDashboard();
        Assert.Contains("benign-small", html);
        Assert.DoesNotContain("old-benign", html);
        Assert.Equal("included", workspace.ReportStatus("test_evaluation_report.json"));
    }

    [Theory]
    [InlineData("export_dashboard.ps1", "-OutputFile", "dashboard.html")]
    [InlineData("export_thesis_package.ps1", "-OutputDirectory", "package")]
    public void Export_RequiresMetadataWithoutModifyingSource(string script, string option, string name)
    {
        using var workspace = TemporaryWorkspace.Create();
        var output = Path.Combine(workspace.OutputDirectory, name);

        var error = Assert.Throws<InvalidOperationException>(() => workspace.Export(script, option, output));

        Assert.Contains("Measurement export requires run_metadata.json", error.Message);
        Assert.False(File.Exists(workspace.MetadataPath));
        Assert.False(Path.Exists(output));
    }

    private static string RunPowerShell(params string[] arguments)
    {
        const string executable = "pwsh";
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
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();

        var output = stdout.GetAwaiter().GetResult();
        var errors = stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"PowerShell exited with {process.ExitCode}.{Environment.NewLine}{output}{Environment.NewLine}{errors}");

        return output;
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
            InputDirectory = Path.Combine(LogsDirectory, "runs", MeasurementId);
            OutputDirectory = Path.Combine(rootDirectory, "output");
            Directory.CreateDirectory(InputDirectory);
            Directory.CreateDirectory(OutputDirectory);

            // Exporters resolve logs and default output locations relative to their scripts.
            var scripts = Directory.CreateDirectory(Path.Combine(rootDirectory, "scripts"));
            foreach (var name in new[]
            {
                "report_formatting.ps1", "measurement_metadata.ps1", "measurement_export_scope.ps1",
                "export_dashboard.ps1", "export_thesis_package.ps1", "export_test_report.ps1"
            })
                File.Copy(FindScript(name), Path.Combine(scripts.FullName, name));
        }

        public string LogsDirectory => Path.Combine(_rootDirectory, "logs");
        public string InputDirectory { get; }
        public string OutputDirectory { get; }
        public string MetadataPath => Path.Combine(InputDirectory, "run_metadata.json");
        public JsonElement Manifest =>
            JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(OutputDirectory, "export_manifest.json")));

        public string ReportStatus(string fileName) =>
            Manifest.GetProperty("files").GetProperty(fileName).GetProperty("status").GetString()!;

        public static TemporaryWorkspace Measurement(string measurementType = "Metadata validation")
        {
            var workspace = Create();
            workspace.WriteReport("run_metadata.json", new
            {
                measurement_id = MeasurementId,
                measurement_name = MeasurementName,
                measurement_type = measurementType,
                status = "completed",
                active_profile = "DemoSafe",
                dry_run = true,
                created_at = CreatedAt,
                started_at = StartedAt,
                finished_at = FinishedAt,
                duration_seconds = 100,
                scenario_run_ids = new[] { "current-run" },
                scenario_run_count = 1
            });
            return workspace;
        }

        public void WriteReport(string name, object report) =>
            File.WriteAllText(Path.Combine(InputDirectory, name), JsonSerializer.Serialize(report));

        public void WriteScenarios(bool includeForeign = false)
        {
            var scenarios = new List<object>
            {
                new
                {
                    measurement_id = MeasurementId, run_id = "current-run", scenario = "benign-small",
                    started_at = IsoTimestamp, expected_result = "allow", total_decisions = 1,
                    allow_count = 1, warn_count = 0, block_count = 0, max_probability = 0.1,
                    evaluation_status = "passed", test_passed = true
                }
            };
            if (includeForeign)
                scenarios.Add(new
                {
                    measurement_id = "old-measurement", run_id = "old-run", scenario = "old-benign",
                    started_at = "2026-05-10T12:00:00Z", expected_result = "allow", total_decisions = 185,
                    allow_count = 185, warn_count = 0, block_count = 0, test_passed = true
                });
            WriteReport("test_evaluation_report.json", new
            {
                measurement_id = MeasurementId, generated_at = IsoTimestamp, scenario_results = scenarios,
                total_scenarios = scenarios.Count, passed_scenarios = scenarios.Count, failed_scenarios = 0
            });
        }

        public void WriteCounters()
        {
            File.WriteAllText(Path.Combine(LogsDirectory, "test_evaluation_report.json"),
                """{"scenario_results":[{"scenario":"old-benign","run_id":"old-run"}]}""");
            WriteReport("detection_report.json", new { measurement_id = MeasurementId, total_decisions = 1 });
            WriteReport("alert_report.json", new { measurement_id = MeasurementId, alert_count = 1 });
            WriteReport("response_report.json", new
            {
                measurement_id = MeasurementId, total_response_actions = 1, dry_run_actions = 1, real_actions = 0
            });
        }

        public void Export(string script, params string[] options) =>
            RunPowerShell(["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                Path.Combine(_rootDirectory, "scripts", script), "-InputDirectory", InputDirectory, .. options]);

        public string ExportDashboard()
        {
            var output = Path.Combine(OutputDirectory, "dashboard.html");
            Export("export_dashboard.ps1", "-OutputFile", output);
            return File.ReadAllText(output);
        }

        public string ExportPackage()
        {
            Export("export_thesis_package.ps1", "-OutputDirectory", OutputDirectory);
            return File.ReadAllText(Path.Combine(OutputDirectory, "thesis_measurement_summary.md"));
        }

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
