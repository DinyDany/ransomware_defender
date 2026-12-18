using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RansomwareDefense.Agent.Reporting;
using Xunit;

namespace RansomwareDefense.Agent.Tests;

public sealed class DetectionReportServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"rd-agent-report-{Guid.NewGuid():N}");

    [Fact]
    public async Task ScenarioIgnoresBackgroundAndReusedPidButKeepsDelayedGuidDecision()
    {
        Directory.CreateDirectory(_tempDirectory);
        var log = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllLinesAsync(log,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"sysmon_event","payload":{"sysmon":{"eventCode":1,"processId":42,"processGuid":"ours","image":"RansomwareDefense.SafeSimulator.exe","commandLine":"sim.exe suspicious-rename"}}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"simulator_scenario_start","payload":{"run_id":"case","scenario":"suspicious-rename","started_at":"2026-05-07T00:00:01Z"}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"SILRAD_PROCESS_EVENT_DECISION","payload":{"model_available":true,"process_id":73,"image":"background.exe","final_decision":"block"}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"SILRAD_PROCESS_EVENT_DECISION","payload":{"model_available":true,"process_id":42,"process_guid":"other","image":"RansomwareDefense.SafeSimulator.exe","final_decision":"block"}}""",
            """{"timestamp":"2026-05-07T00:00:03Z","eventType":"simulator_scenario_end","payload":{"run_id":"case","scenario":"suspicious-rename","finished_at":"2026-05-07T00:00:03Z","summary_path":""}}""",
            """{"timestamp":"2026-05-07T00:00:10Z","eventType":"SILRAD_PROCESS_EVENT_DECISION","payload":{"model_available":true,"process_id":42,"process_guid":"ours","image":"RansomwareDefense.SafeSimulator.exe","final_decision":"allow"}}"""
        ]);
        var service = new DetectionReportService(Options.Create(new AgentOptions
        {
            JsonLogPath = log, ResponseActionsLogPath = Path.Combine(_tempDirectory, "actions.jsonl"),
            AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl")
        }), NullLogger<DetectionReportService>.Instance);
        var result = Assert.Single((await service.BuildTestEvaluationReportAsync()).ScenarioResults);
        Assert.Equal(1, result.TotalDecisions);
        Assert.Equal(1, result.AllowCount);
        Assert.Equal("failed", result.EvaluationStatus);
        Assert.Equal(2, (await service.BuildReportAsync()).BlockCount);
    }

    [Fact]
    public async Task BuildReportAsync_CountsResponseDecisions()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        var reportPath = Path.Combine(_tempDirectory, "detection_report.json");
        var evaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json");
        var alertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl");
        var responseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"response_decision","payload":{"source":"REST_SYSMON","image":"C:\\Windows\\System32\\notepad.exe","processId":100,"eventCode":1,"eventType":"Process Create","ransomware_probability":0.1,"threshold":0.3,"reason":"benign","action":"DryRun allow","decision":"allow"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"source":"REST_SYSMON","image":"C:\\Tools\\demo.exe","processId":200,"eventCode":11,"eventType":"File Create","ransomware_probability":0.95,"risk_score":0.95,"threshold":0.3,"reason":"high probability","action":"DryRun block only logged","decision":"block"}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"response_decision","payload":{"source":"FILE_ACTIVITY_HEURISTIC","risk_score":0.9,"reason":"window activity","action":"DryRun block only logged","decision":"block","features":{"created_count":10,"changed_count":70,"deleted_count":0,"renamed_count":0,"total_events":80,"unique_extension_count":1,"unique_directory_count":1,"estimated_write_intensity":12.5}}}""",
            """{"timestamp":"2026-05-07T00:00:03Z","eventType":"response_decision","payload":{"source":"REST_SYSMON","image":"C:\\Tools\\warn.exe","processId":300,"eventCode":1,"eventType":"Process Create","ransomware_probability":0.65,"threshold":0.3,"reason":"review","action":"DryRun warn","decision":"warn"}}""",
            """{"timestamp":"2026-05-07T00:00:04Z","eventType":"sysmon_event","payload":{"eventCode":1}}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = reportPath,
                TestEvaluationReportPath = evaluationReportPath,
                AlertsLogPath = alertsLogPath,
                ResponseActionsLogPath = responseActionsLogPath
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildReportAsync();

        Assert.Equal("DemoSafe", report.ActiveProfile);
        Assert.False(string.IsNullOrWhiteSpace(report.MeasurementId));
        Assert.Equal("Metadata fallback", report.MeasurementType);
        Assert.Equal(4, report.TotalDecisions);
        Assert.Equal(1, report.AllowCount);
        Assert.Equal(1, report.WarnCount);
        Assert.Equal(2, report.BlockCount);
        Assert.Equal(0.95, report.MaxProbability);
        Assert.Equal(@"C:\Tools\demo.exe", report.TopSuspiciousProcesses[0].Image);
        Assert.Equal(1, report.TopSuspiciousProcesses[0].BlockCount);
        Assert.Equal("block", report.TopSuspiciousProcesses[0].LastDecision);
        Assert.Equal(DateTimeOffset.Parse("2026-05-07T00:00:01Z"), report.TopSuspiciousProcesses[0].LastSeen);
        Assert.Equal(2, report.BlockedEvents.Count);
        Assert.Single(report.WarnEvents);
        Assert.DoesNotContain(report.BlockedEvents, blocked => blocked.Decision == "allow");

        var sysmonBlock = Assert.Single(report.BlockedEvents, blocked => blocked.Source == "REST_SYSMON");
        Assert.Equal(@"C:\Tools\demo.exe", sysmonBlock.Image);
        Assert.Equal(200, sysmonBlock.ProcessId);
        Assert.Equal(11, sysmonBlock.EventCode);
        Assert.Equal("File Create", sysmonBlock.EventType);
        Assert.Equal("high probability", sysmonBlock.Reason);

        var fileActivityBlock = Assert.Single(report.BlockedEvents, blocked => blocked.Source == "FILE_ACTIVITY_HEURISTIC");
        Assert.Equal("file_activity_window", fileActivityBlock.Image);
        Assert.Null(fileActivityBlock.ProcessId);
        Assert.NotNull(fileActivityBlock.Features);
        Assert.Equal(80L, fileActivityBlock.Features!["total_events"]);
        Assert.Equal(12.5, fileActivityBlock.Features["estimated_write_intensity"]);
        Assert.Equal(10L, fileActivityBlock.Features["created_count"]);
        Assert.Equal(70L, fileActivityBlock.Features["changed_count"]);
        Assert.Equal(0L, fileActivityBlock.Features["deleted_count"]);
        Assert.Equal(0L, fileActivityBlock.Features["renamed_count"]);
        Assert.Equal(1L, fileActivityBlock.Features["unique_extension_count"]);
        Assert.Equal(1L, fileActivityBlock.Features["unique_directory_count"]);
    }

    [Fact]
    public async Task Reports_AreScopedToCurrentMeasurementByIdAndTimeWindow()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        var reportPath = Path.Combine(_tempDirectory, "detection_report.json");
        var evaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json");
        var alertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl");
        var responseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl");
        await File.WriteAllTextAsync(
            Path.Combine(_tempDirectory, "run_metadata.json"),
            """
            {
              "measurement_id": "measurement-current",
              "measurement_name": "Current measurement",
              "measurement_type": "Safe scenario validation",
              "active_profile": "DemoSafe",
              "dry_run": true,
              "started_at": "2026-05-07T00:10:00Z",
              "finished_at": "2026-05-07T00:20:00Z"
            }
            """);
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"benign-small","run_id":"old-run","measurement_id":"measurement-old","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"measurement_id":"measurement-old","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","risk_score":0.99}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"benign-small","run_id":"old-run","measurement_id":"measurement-old","finished_at":"2026-05-07T00:00:02Z","summary_path":"logs/simulator_runs/old-run.json"}}""",
            """{"timestamp":"2026-05-07T00:12:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"suspicious-mass-write","run_id":"current-run","measurement_id":"measurement-current","started_at":"2026-05-07T00:12:00Z"}}""",
            """{"timestamp":"2026-05-07T00:12:01Z","eventType":"response_decision","payload":{"measurement_id":"measurement-current","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.75}}""",
            """{"timestamp":"2026-05-07T00:12:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"suspicious-mass-write","run_id":"current-run","measurement_id":"measurement-current","finished_at":"2026-05-07T00:12:02Z","summary_path":"logs/simulator_runs/current-run.json"}}""",
            """{"timestamp":"2026-05-07T00:15:01Z","eventType":"response_decision","payload":{"source":"FILE_ACTIVITY_HEURISTIC","decision":"block","risk_score":0.80}}"""
        ]);
        await File.WriteAllLinesAsync(alertsLogPath,
        [
            """{"timestamp":"2026-05-07T00:00:01Z","measurement_id":"measurement-old","severity":"high","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","risk_score":0.99,"ransomware_probability":null,"reason":"old","action":"old","image":null,"processId":null,"eventCode":null,"eventType":null}""",
            """{"timestamp":"2026-05-07T00:12:01Z","measurement_id":"measurement-current","severity":"medium","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.75,"ransomware_probability":null,"reason":"current","action":"current","image":null,"processId":null,"eventCode":null,"eventType":null}""",
            """{"timestamp":"2026-05-07T00:15:01Z","severity":"high","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","risk_score":0.80,"ransomware_probability":null,"reason":"current-time-window","action":"current","image":null,"processId":null,"eventCode":null,"eventType":null}"""
        ]);
        await File.WriteAllLinesAsync(responseActionsLogPath,
        [
            """{"timestamp":"2026-05-07T00:00:01Z","measurement_id":"measurement-old","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","severity":"high","planned_action":"old","dryRun":true,"attempted_real_action":false,"real_action_result":"dry_run","termination_allowed":false,"termination_reason":"old","target_process_id":null,"target_process_name":null,"target_process_path":null,"reason":"old","image":null,"processId":null,"eventCode":null,"eventType":null,"risk_score":0.99,"ransomware_probability":null,"features":null}""",
            """{"timestamp":"2026-05-07T00:12:01Z","measurement_id":"measurement-current","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","severity":"medium","planned_action":"current","dryRun":true,"attempted_real_action":false,"real_action_result":"dry_run","termination_allowed":false,"termination_reason":"current","target_process_id":null,"target_process_name":null,"target_process_path":null,"reason":"current","image":null,"processId":null,"eventCode":null,"eventType":null,"risk_score":0.75,"ransomware_probability":null,"features":null}""",
            """{"timestamp":"2026-05-07T00:15:01Z","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","severity":"high","planned_action":"current-time-window","dryRun":true,"attempted_real_action":false,"real_action_result":"dry_run","termination_allowed":false,"termination_reason":"current","target_process_id":null,"target_process_name":null,"target_process_path":null,"reason":"current","image":null,"processId":null,"eventCode":null,"eventType":null,"risk_score":0.80,"ransomware_probability":null,"features":null}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = reportPath,
                TestEvaluationReportPath = evaluationReportPath,
                AlertsLogPath = alertsLogPath,
                ResponseActionsLogPath = responseActionsLogPath
            }),
            NullLogger<DetectionReportService>.Instance);

        var detectionReport = await service.BuildReportAsync();
        var alertReport = await service.BuildAlertReportAsync();
        var responseReport = await service.BuildResponseReportAsync();
        var testReport = await service.BuildTestEvaluationReportAsync();

        Assert.Equal("measurement-current", detectionReport.MeasurementId);
        Assert.Equal(2, detectionReport.TotalDecisions);
        Assert.Equal(2, alertReport.AlertCount);
        Assert.Equal(2, responseReport.TotalResponseActions);
        var scenario = Assert.Single(testReport.ScenarioResults);
        Assert.Equal("current-run", scenario.RunId);
        Assert.Equal("measurement-current", scenario.MeasurementId);
    }

    [Fact]
    public async Task WriteReportAsync_WritesDetectionAndEvaluationReports()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        var reportPath = Path.Combine(_tempDirectory, "detection_report.json");
        var evaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json");
        var alertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl");
        var alertReportPath = Path.Combine(_tempDirectory, "alert_report.json");
        var responseReportPath = Path.Combine(_tempDirectory, "response_report.json");
        var comparisonReportPath = Path.Combine(_tempDirectory, "file_activity_model_comparison_report.json");
        await File.WriteAllTextAsync(
            logPath,
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"suspicious-mass-write","run_id":"20260507000000_suspicious-mass-write","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}""" + Environment.NewLine +
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"source":"REST_SYSMON","image":"C:\\Tools\\demo.exe","processId":200,"ransomware_probability":0.95,"decision":"block"}}""" + Environment.NewLine +
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"suspicious-mass-write","run_id":"20260507000000_suspicious-mass-write","finished_at":"2026-05-07T00:00:02Z","summary_path":"logs/simulator_runs/20260507000000_suspicious-mass-write.json"}}""" + Environment.NewLine);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = reportPath,
                TestEvaluationReportPath = evaluationReportPath,
                AlertsLogPath = alertsLogPath,
                AlertReportPath = alertReportPath,
                ResponseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl"),
                ResponseReportPath = responseReportPath,
                FileActivityModelComparisonReportPath = comparisonReportPath
            }),
            NullLogger<DetectionReportService>.Instance);

        await service.WriteReportAsync();

        Assert.True(File.Exists(reportPath));
        Assert.True(File.Exists(evaluationReportPath));
        Assert.True(File.Exists(alertReportPath));
        Assert.True(File.Exists(responseReportPath));
        Assert.True(File.Exists(comparisonReportPath));
        Assert.Contains("\"scenario_results\"", await File.ReadAllTextAsync(evaluationReportPath));
    }

    [Fact]
    public async Task BuildFileActivityModelComparisonReportAsync_CountsAgreementAndDisagreement()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"benign-project-build","run_id":"run-build","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"response_decision","payload":{"run_id":"run-build","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","heuristic_decision":"warn","heuristic_original_decision":"block","heuristic_final_decision":"warn","downgrade_applied":true,"downgrade_reason":"Build/cache-like high file activity detected; downgraded from block to warn.","ml_decision":"block","decision_agreement":false,"decision_disagreement_type":"ml_higher","file_activity_model_available":true,"file_activity_model_probability":0.82,"file_activity_model_decision":"block","file_activity_model_threshold":0.7,"features":{"total_events":90,"estimated_write_intensity":18.0,"renamed_count":0},"reason":"heuristic warn; ML reporting-only"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"run_id":"run-build","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","heuristic_decision":"block","ml_decision":"warn","decision_agreement":false,"decision_disagreement_type":"heuristic_higher","file_activity_model_available":true,"file_activity_model_probability":0.45,"file_activity_model_decision":"warn","file_activity_model_threshold":0.7,"features":{"total_events":180,"estimated_write_intensity":36.0,"renamed_count":55},"reason":"heuristic block; ML reporting-only"}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"response_decision","payload":{"run_id":"run-build","source":"FILE_ACTIVITY_HEURISTIC","decision":"allow","heuristic_decision":"allow","ml_decision":"allow","decision_agreement":true,"decision_disagreement_type":"none","file_activity_model_available":true,"file_activity_model_probability":0.1,"file_activity_model_decision":"allow","file_activity_model_threshold":0.7,"features":{"total_events":5,"estimated_write_intensity":1.0,"renamed_count":0},"reason":"agree"}}""",
            """{"timestamp":"2026-05-07T00:00:03Z","eventType":"response_decision","payload":{"run_id":"run-build","source":"FILE_ACTIVITY_HEURISTIC","decision":"allow","heuristic_decision":"allow","ml_decision":"unavailable","decision_agreement":null,"decision_disagreement_type":"model_unavailable","file_activity_model_available":false,"file_activity_model_error":"HttpRequestException","features":{"total_events":3,"estimated_write_intensity":0.6,"renamed_count":0},"reason":"model unavailable"}}""",
            """{"timestamp":"2026-05-07T00:00:04Z","eventType":"simulator_scenario_end","payload":{"scenario":"benign-project-build","run_id":"run-build","finished_at":"2026-05-07T00:00:04Z","summary_path":"logs/simulator_runs/run-build.json"}}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildFileActivityModelComparisonReportAsync();

        Assert.Equal(4, report.TotalFileActivityDecisions);
        Assert.Equal(3, report.ModelAvailableCount);
        Assert.Equal(1, report.ModelUnavailableCount);
        Assert.Equal(1, report.AgreementCount);
        Assert.Equal(2, report.DisagreementCount);
        Assert.Equal(1, report.MlHigherCount);
        Assert.Equal(1, report.HeuristicHigherCount);
        Assert.Equal(0.82, report.MaxMlProbability);
        Assert.Equal(2, report.LatestDisagreements.Count);
        Assert.Contains(report.LatestDisagreements, item => item.HeuristicDecision == "warn" && item.MlDecision == "block");
        Assert.Contains(report.LatestDisagreements, item =>
            item.Scenario == "benign-project-build"
            && item.ScenarioType == "benign"
            && item.Label == 0
            && item.ExpectedResult == "allow_or_warn"
            && item.RunId == "run-build");
        Assert.Contains(report.LatestDisagreements, item =>
            item.HeuristicOriginalDecision == "block"
            && item.HeuristicFinalDecision == "warn"
            && item.DowngradeApplied == true
            && item.DowngradeReason == "Build/cache-like high file activity detected; downgraded from block to warn.");
        var scenarioBreakdown = Assert.Single(report.ScenarioBreakdown);
        Assert.Equal("benign-project-build", scenarioBreakdown.Scenario);
        Assert.Equal("benign", scenarioBreakdown.ScenarioType);
        Assert.Equal(4, scenarioBreakdown.TotalDecisions);
        Assert.Equal(1, scenarioBreakdown.FinalBlockCount);
    }

    [Fact]
    public async Task BuildTestEvaluationReportAsync_CreatesScenarioResultsWithPassFailStatus()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"benign-small","run_id":"run-benign","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"run_id":"run-benign","source":"REST_SYSMON","image":"C:\\Tools\\benign.exe","processId":100,"ransomware_probability":0.1,"decision":"allow"}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"benign-small","run_id":"run-benign","finished_at":"2026-05-07T00:00:02Z","summary_path":"logs/simulator_runs/run-benign.json"}}""",
            """{"timestamp":"2026-05-07T00:01:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"suspicious-mass-write","run_id":"run-suspicious-block","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:01:00Z"}}""",
            """{"timestamp":"2026-05-07T00:01:01Z","eventType":"response_decision","payload":{"run_id":"run-suspicious-block","source":"FILE_ACTIVITY_HEURISTIC","risk_score":0.95,"decision":"block","features":{"created_count":0,"changed_count":150,"deleted_count":0,"renamed_count":0,"total_events":150,"unique_extension_count":1,"unique_directory_count":1,"estimated_write_intensity":30.0}}}""",
            """{"timestamp":"2026-05-07T00:01:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"suspicious-mass-write","run_id":"run-suspicious-block","finished_at":"2026-05-07T00:01:02Z","summary_path":"logs/simulator_runs/run-suspicious-block.json"}}""",
            """{"timestamp":"2026-05-07T00:02:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"suspicious-rename","run_id":"run-suspicious-allow","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:02:00Z"}}""",
            """{"timestamp":"2026-05-07T00:02:01Z","eventType":"response_decision","payload":{"run_id":"run-suspicious-allow","source":"REST_SYSMON","image":"C:\\Tools\\rename.exe","processId":300,"ransomware_probability":0.1,"decision":"allow"}}""",
            """{"timestamp":"2026-05-07T00:02:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"suspicious-rename","run_id":"run-suspicious-allow","finished_at":"2026-05-07T00:02:02Z","summary_path":"logs/simulator_runs/run-suspicious-allow.json"}}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl")
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildTestEvaluationReportAsync();

        Assert.Equal(3, report.TotalScenarios);
        Assert.Equal(2, report.PassedScenarios);
        Assert.Equal(1, report.FailedScenarios);

        var benign = Assert.Single(report.ScenarioResults, result => result.RunId == "run-benign");
        Assert.Equal(report.MeasurementId, benign.MeasurementId);
        Assert.Equal(@"logs\simulator_runs\run-benign.json", benign.SourceRunFile);
        Assert.Equal("allow", benign.ExpectedResult);
        Assert.True(benign.TestPassed);
        Assert.Equal(0, benign.BlockCount);

        var suspiciousBlock = Assert.Single(report.ScenarioResults, result => result.RunId == "run-suspicious-block");
        Assert.Equal(report.MeasurementId, suspiciousBlock.MeasurementId);
        Assert.Equal(@"logs\simulator_runs\run-suspicious-block.json", suspiciousBlock.SourceRunFile);
        Assert.Equal("warn_or_block", suspiciousBlock.ExpectedResult);
        Assert.True(suspiciousBlock.TestPassed);
        Assert.Equal(1, suspiciousBlock.BlockCount);
        Assert.Single(suspiciousBlock.BlockedEvents);

        var suspiciousAllow = Assert.Single(report.ScenarioResults, result => result.RunId == "run-suspicious-allow");
        Assert.Equal("warn_or_block", suspiciousAllow.ExpectedResult);
        Assert.False(suspiciousAllow.TestPassed);
        Assert.Equal(1, suspiciousAllow.AllowCount);
        Assert.Equal(0, suspiciousAllow.WarnCount);
        Assert.Equal(0, suspiciousAllow.BlockCount);
    }

    [Fact]
    public async Task BuildTestEvaluationReportAsync_MarksControlledRealEncryptionWeakCoveragePartial()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        var lines = new List<string>
        {
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"controlled-real-encryption","run_id":"run-encryption","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}"""
        };
        lines.AddRange(Enumerable.Range(0, 13).Select(index =>
            $"{{\"timestamp\":\"2026-05-07T00:00:{(index + 1):00}Z\",\"eventType\":\"response_decision\",\"payload\":{{\"run_id\":\"run-encryption\",\"source\":\"FILE_ACTIVITY_HEURISTIC\",\"risk_score\":0.10,\"decision\":\"allow\"}}}}"));
        lines.AddRange(Enumerable.Range(0, 5).Select(index =>
            $"{{\"timestamp\":\"2026-05-07T00:00:{(index + 14):00}Z\",\"eventType\":\"response_decision\",\"payload\":{{\"run_id\":\"run-encryption\",\"source\":\"FILE_ACTIVITY_HEURISTIC\",\"risk_score\":0.95,\"decision\":\"block\"}}}}"));
        lines.Add("""{"timestamp":"2026-05-07T00:00:20Z","eventType":"simulator_scenario_end","payload":{"scenario":"controlled-real-encryption","run_id":"run-encryption","finished_at":"2026-05-07T00:00:20Z","summary_path":"logs/simulator_runs/run-encryption.json"}}""");
        await File.WriteAllLinesAsync(logPath, lines);

        var report = await BuildEvaluationReportAsync(logPath);
        var result = Assert.Single(report.ScenarioResults);

        Assert.Equal("partial_pass", result.EvaluationStatus);
        Assert.False(result.TestPassed);
        Assert.Equal(18, result.TotalDecisions);
        Assert.Equal(13, result.AllowCount);
        Assert.Equal(5, result.BlockCount);
        Assert.Equal(5, result.DetectionCount);
        Assert.Equal(0.278, result.DetectionRate);
        Assert.Equal(0.722, result.AllowRate);
        Assert.Contains("most encryption windows were allowed", result.EvaluationReason);
        Assert.Equal(0, report.PassedScenarios);
        Assert.Equal(1, report.PartialScenarios);
        Assert.Equal(0, report.FailedScenarios);
    }

    [Fact]
    public async Task BuildTestEvaluationReportAsync_AppliesStrictScenarioEvaluationRules()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"suspicious-mass-write","run_id":"mass","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"run_id":"mass","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.7}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"response_decision","payload":{"run_id":"mass","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.7}}""",
            """{"timestamp":"2026-05-07T00:00:03Z","eventType":"response_decision","payload":{"run_id":"mass","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.7}}""",
            """{"timestamp":"2026-05-07T00:00:04Z","eventType":"response_decision","payload":{"run_id":"mass","source":"FILE_ACTIVITY_HEURISTIC","decision":"allow","risk_score":0.1}}""",
            """{"timestamp":"2026-05-07T00:00:05Z","eventType":"simulator_scenario_end","payload":{"scenario":"suspicious-mass-write","run_id":"mass","finished_at":"2026-05-07T00:00:05Z","summary_path":"logs/simulator_runs/mass.json"}}""",
            """{"timestamp":"2026-05-07T00:01:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"suspicious-rename","run_id":"rename","started_at":"2026-05-07T00:01:00Z"}}""",
            """{"timestamp":"2026-05-07T00:01:01Z","eventType":"response_decision","payload":{"run_id":"rename","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","risk_score":0.9}}""",
            """{"timestamp":"2026-05-07T00:01:02Z","eventType":"response_decision","payload":{"run_id":"rename","source":"FILE_ACTIVITY_HEURISTIC","decision":"allow","risk_score":0.1}}""",
            """{"timestamp":"2026-05-07T00:01:03Z","eventType":"simulator_scenario_end","payload":{"scenario":"suspicious-rename","run_id":"rename","finished_at":"2026-05-07T00:01:03Z","summary_path":"logs/simulator_runs/rename.json"}}""",
            """{"timestamp":"2026-05-07T00:02:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"benign-small","run_id":"benign-warn","started_at":"2026-05-07T00:02:00Z"}}""",
            """{"timestamp":"2026-05-07T00:02:01Z","eventType":"response_decision","payload":{"run_id":"benign-warn","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.4}}""",
            """{"timestamp":"2026-05-07T00:02:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"benign-small","run_id":"benign-warn","finished_at":"2026-05-07T00:02:02Z","summary_path":"logs/simulator_runs/benign-warn.json"}}"""
        ]);

        var report = await BuildEvaluationReportAsync(logPath);

        var mass = Assert.Single(report.ScenarioResults, result => result.RunId == "mass");
        Assert.Equal("passed", mass.EvaluationStatus);
        Assert.True(mass.TestPassed);
        Assert.Equal(0.75, mass.DetectionRate);

        var rename = Assert.Single(report.ScenarioResults, result => result.RunId == "rename");
        Assert.Equal("passed", rename.EvaluationStatus);
        Assert.True(rename.TestPassed);
        Assert.Equal(0.5, rename.DetectionRate);

        var benign = Assert.Single(report.ScenarioResults, result => result.RunId == "benign-warn");
        Assert.Equal("partial_pass", benign.EvaluationStatus);
        Assert.False(benign.TestPassed);

        Assert.Equal(2, report.PassedScenarios);
        Assert.Equal(1, report.PartialScenarios);
        Assert.Equal(0, report.FailedScenarios);
    }

    [Fact]
    public async Task BuildTestEvaluationReportAsync_MarksControlledTerminationDemoPassed_WhenTerminationSucceeded()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        var responseActionsPath = Path.Combine(_tempDirectory, "response_actions.jsonl");
        var summaryPath = Path.Combine(_tempDirectory, "controlled-summary.json");
        await File.WriteAllTextAsync(
            summaryPath,
            """
            {
              "run_id": "run-controlled",
              "scenario": "controlled-termination-demo",
              "worker_process_id": 4242,
              "worker_process_name": "RansomwareDefense.SafeWorker",
              "worker_was_terminated": true
            }
            """);
        var escapedSummaryPath = summaryPath.Replace("\\", "\\\\");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"controlled-termination-demo","run_id":"run-controlled","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"run_id":"run-controlled","source":"FILE_ACTIVITY_HEURISTIC","risk_score":0.95,"decision":"block","features":{"renamed_count":80}}}""",
            $"{{\"timestamp\":\"2026-05-07T00:00:03Z\",\"eventType\":\"simulator_scenario_end\",\"payload\":{{\"scenario\":\"controlled-termination-demo\",\"run_id\":\"run-controlled\",\"finished_at\":\"2026-05-07T00:00:03Z\",\"summary_path\":\"{escapedSummaryPath}\"}}}}"
        ]);
        await File.WriteAllTextAsync(
            responseActionsPath,
            """{"timestamp":"2026-05-07T00:00:02Z","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","severity":"high","planned_action":"Would pause or block suspicious file activity in non-DryRun mode","dryRun":false,"attempted_real_action":true,"real_action_result":"controlled_test_process_terminated","termination_allowed":true,"termination_reason":"Controlled SafeWorker test termination is allowed.","target_process_id":4242,"target_process_name":"RansomwareDefense.SafeWorker","target_process_path":"C:\\repo\\simulator\\RansomwareDefense.SafeWorker\\bin\\Debug\\net8.0\\RansomwareDefense.SafeWorker.exe","reason":"block","image":"file_activity_window","processId":null,"eventCode":null,"eventType":null,"risk_score":0.95,"ransomware_probability":null,"features":{"renamed_count":80}}""" + Environment.NewLine);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = responseActionsPath
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildTestEvaluationReportAsync();

        var controlled = Assert.Single(report.ScenarioResults);
        Assert.Equal("controlled-termination-demo", controlled.Scenario);
        Assert.Equal("controlled_termination", controlled.ExpectedResult);
        Assert.True(controlled.TestPassed);
        Assert.Equal(4242, controlled.WorkerProcessId);
        Assert.Equal("RansomwareDefense.SafeWorker", controlled.WorkerProcessName);
        Assert.True(controlled.WorkerWasTerminated);
        Assert.Equal(1, controlled.SuccessfulTestTerminations);
        var blockedEvent = Assert.Single(controlled.BlockedEvents);
        Assert.Equal(
            "ControlledTerminationDemo: SafeWorker test process was terminated by the response engine.",
            blockedEvent.Action);
        Assert.DoesNotContain("enforcement is not implemented", blockedEvent.Action, StringComparison.OrdinalIgnoreCase);

        await File.WriteAllTextAsync(responseActionsPath, "");
        var unconfirmed = Assert.Single((await service.BuildTestEvaluationReportAsync()).ScenarioResults);
        Assert.False(unconfirmed.TestPassed);
        Assert.Equal("partial_pass", unconfirmed.EvaluationStatus);
    }

    [Fact]
    public async Task BuildTestEvaluationReportAsync_RecognizesBenignBaselineScenarios()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"benign-document-editing","run_id":"run-doc","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","eventType":"response_decision","payload":{"run_id":"run-doc","source":"FILE_ACTIVITY_HEURISTIC","risk_score":0.1,"decision":"allow","features":{"total_events":10}}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"benign-document-editing","run_id":"run-doc","finished_at":"2026-05-07T00:00:02Z","summary_path":"missing-doc.json"}}""",
            """{"timestamp":"2026-05-07T00:01:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"benign-photo-import","run_id":"run-photo","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:01:00Z"}}""",
            """{"timestamp":"2026-05-07T00:01:01Z","eventType":"response_decision","payload":{"run_id":"run-photo","source":"FILE_ACTIVITY_HEURISTIC","risk_score":0.5,"decision":"warn","features":{"total_events":120}}}""",
            """{"timestamp":"2026-05-07T00:01:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"benign-photo-import","run_id":"run-photo","finished_at":"2026-05-07T00:01:02Z","summary_path":"missing-photo.json"}}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl")
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildTestEvaluationReportAsync();

        var documentEditing = Assert.Single(report.ScenarioResults, result => result.Scenario == "benign-document-editing");
        Assert.Equal("allow", documentEditing.ExpectedResult);
        Assert.True(documentEditing.TestPassed);

        var photoImport = Assert.Single(report.ScenarioResults, result => result.Scenario == "benign-photo-import");
        Assert.Equal("allow_or_warn", photoImport.ExpectedResult);
        Assert.True(photoImport.TestPassed);
        Assert.Equal(1, photoImport.WarnCount);
        Assert.Equal(0, photoImport.BlockCount);
    }

    [Fact]
    public async Task BuildTestEvaluationReportAsync_DoesNotLeaveControlledTerminationDemoAsUnknown()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllLinesAsync(logPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"simulator_scenario_start","payload":{"scenario":"controlled-termination-demo","run_id":"run-controlled","target_directory":"C:\\RansomwareDefenseTest","started_at":"2026-05-07T00:00:00Z"}}""",
            """{"timestamp":"2026-05-07T00:00:02Z","eventType":"simulator_scenario_end","payload":{"scenario":"controlled-termination-demo","run_id":"run-controlled","finished_at":"2026-05-07T00:00:02Z","summary_path":"missing.json"}}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl")
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildTestEvaluationReportAsync();

        var controlled = Assert.Single(report.ScenarioResults);
        Assert.Equal("controlled_termination", controlled.ExpectedResult);
        Assert.NotEqual("unknown", controlled.ExpectedResult);
    }

    [Fact]
    public async Task BuildReportAsync_IncludesAttributionInBlockedEventsAndTopProcesses()
    {
        Directory.CreateDirectory(_tempDirectory);
        var logPath = Path.Combine(_tempDirectory, "events.jsonl");
        await File.WriteAllTextAsync(
            logPath,
            """{"timestamp":"2026-05-07T00:00:00Z","eventType":"response_decision","payload":{"source":"FILE_ACTIVITY_HEURISTIC","risk_score":0.95,"reason":"test","action":"DryRun","decision":"block","features":{"total_events":100},"attribution":{"has_candidate":true,"best_candidate":{"process_id":1234,"process_name":"RansomwareDefense.SafeSimulator","image_path":"C:\\repo\\simulator\\RansomwareDefense.SafeSimulator.exe","command_line":null,"parent_process_id":null,"parent_image_path":null,"first_seen_utc":"2026-05-07T00:00:00Z","last_seen_utc":"2026-05-07T00:00:00Z","attribution_score":0.9,"attribution_reason":"process name matches SafeSimulator","source":"test"},"candidates":[],"attribution_method":"heuristic_v1","attribution_confidence":0.9,"notes":"process name matches SafeSimulator"}}}""" + Environment.NewLine);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl")
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildReportAsync();

        var blocked = Assert.Single(report.BlockedEvents);
        Assert.NotNull(blocked.Attribution);
        Assert.True(blocked.Attribution!.HasCandidate);
        Assert.Equal(1234, blocked.Attribution.BestCandidate?.ProcessId);
        Assert.Equal(@"C:\repo\simulator\RansomwareDefense.SafeSimulator.exe", report.TopSuspiciousProcesses[0].Image);
    }

    [Fact]
    public async Task BuildAlertReportAsync_CountsMediumAndHighAlerts()
    {
        Directory.CreateDirectory(_tempDirectory);
        var alertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl");
        await File.WriteAllLinesAsync(alertsLogPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","severity":"medium","source":"FILE_ACTIVITY_HEURISTIC","decision":"warn","risk_score":0.65,"ransomware_probability":null,"reason":"review","action":"Warn","image":"file_activity_window","processId":null,"eventCode":null,"eventType":null,"features":{"total_events":100},"notification_shown":true,"notification_suppressed":false}""",
            """{"timestamp":"2026-05-07T00:00:01Z","severity":"high","source":"REST_SYSMON","decision":"block","risk_score":0.95,"ransomware_probability":0.9,"reason":"block","action":"DryRun block","image":"C:\\Tools\\demo.exe","processId":200,"eventCode":11,"eventType":"File Create","features":{},"notification_shown":false,"notification_suppressed":true}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = Path.Combine(_tempDirectory, "events.jsonl"),
                AlertsLogPath = alertsLogPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertReportPath = Path.Combine(_tempDirectory, "alert_report.json")
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildAlertReportAsync();

        Assert.Equal("DemoSafe", report.ActiveProfile);
        Assert.False(string.IsNullOrWhiteSpace(report.MeasurementId));
        Assert.Equal("Metadata fallback", report.MeasurementType);
        Assert.Equal(2, report.AlertCount);
        Assert.Equal(1, report.MediumAlertCount);
        Assert.Equal(1, report.HighAlertCount);
        Assert.Equal(1, report.NotificationCount);
        Assert.Equal(1, report.SuppressedNotificationCount);
        Assert.Equal(2, report.LatestAlerts.Count);
        Assert.Contains(report.TopAlertSources, source => source.Source == "REST_SYSMON" && source.HighAlertCount == 1);
        Assert.Contains(report.TopAlertSources, source => source.Source == "FILE_ACTIVITY_HEURISTIC" && source.MediumAlertCount == 1);
    }

    [Fact]
    public async Task BuildResponseReportAsync_CountsResponseActions()
    {
        Directory.CreateDirectory(_tempDirectory);
        var responseActionsPath = Path.Combine(_tempDirectory, "response_actions.jsonl");
        await File.WriteAllLinesAsync(responseActionsPath,
        [
            """{"timestamp":"2026-05-07T00:00:00Z","source":"REST_SYSMON","decision":"block","severity":"high","planned_action":"Would isolate or terminate suspicious process in non-DryRun mode","dryRun":false,"attempted_real_action":true,"real_action_result":"controlled_test_process_terminated","termination_allowed":true,"termination_reason":"Controlled encryption SafeWorker termination is allowed.","target_process_id":200,"target_process_name":"RansomwareDefense.SafeWorker","target_process_path":"C:\\repo\\simulator\\RansomwareDefense.SafeWorker\\bin\\Debug\\net8.0\\RansomwareDefense.SafeWorker.exe","reason":"block","image":"C:\\repo\\simulator\\RansomwareDefense.SafeWorker\\bin\\Debug\\net8.0\\RansomwareDefense.SafeWorker.exe","processId":200,"eventCode":11,"eventType":"File Create","risk_score":0.95,"ransomware_probability":0.9,"features":{}}""",
            """{"timestamp":"2026-05-07T00:00:01Z","source":"FILE_ACTIVITY_HEURISTIC","decision":"block","severity":"high","planned_action":"Would pause or block suspicious file activity in non-DryRun mode","dryRun":true,"attempted_real_action":false,"real_action_result":"not_attempted","termination_allowed":false,"termination_reason":"No valid target process id was provided.","target_process_id":null,"target_process_name":null,"target_process_path":null,"reason":"block","image":"file_activity_window","processId":null,"eventCode":null,"eventType":null,"risk_score":0.95,"ransomware_probability":null,"features":{"renamed_count":80}}"""
        ]);

        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = Path.Combine(_tempDirectory, "events.jsonl"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = responseActionsPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertReportPath = Path.Combine(_tempDirectory, "alert_report.json"),
                ResponseReportPath = Path.Combine(_tempDirectory, "response_report.json")
            }),
            NullLogger<DetectionReportService>.Instance);

        var report = await service.BuildResponseReportAsync();

        Assert.Equal("DemoSafe", report.ActiveProfile);
        Assert.False(string.IsNullOrWhiteSpace(report.MeasurementId));
        Assert.Equal("Metadata fallback", report.MeasurementType);
        Assert.Equal(2, report.TotalResponseActions);
        Assert.Equal(1, report.DryRunActions);
        Assert.Equal(1, report.RealActions);
        Assert.Equal(1, report.AttemptedRealActions);
        Assert.Equal(1, report.SuccessfulTestTerminations);
        Assert.Equal(1, report.SuccessfulControlledEncryptionTerminations);
        Assert.Equal(1, report.DeniedTerminations);
        Assert.Equal(2, report.LatestActions.Count);
        Assert.Contains(report.ActionsBySource, source => source.Source == "REST_SYSMON" && source.ActionCount == 1);
        Assert.Contains(report.ActionsBySource, source => source.Source == "FILE_ACTIVITY_HEURISTIC" && source.ActionCount == 1);
    }

    private async Task<TestEvaluationReport> BuildEvaluationReportAsync(string logPath)
    {
        var service = new DetectionReportService(
            Options.Create(new AgentOptions
            {
                JsonLogPath = logPath,
                DetectionReportPath = Path.Combine(_tempDirectory, "detection_report.json"),
                TestEvaluationReportPath = Path.Combine(_tempDirectory, "test_evaluation_report.json"),
                AlertsLogPath = Path.Combine(_tempDirectory, "alerts.jsonl"),
                ResponseActionsLogPath = Path.Combine(_tempDirectory, "response_actions.jsonl")
            }),
            NullLogger<DetectionReportService>.Instance);

        return await service.BuildTestEvaluationReportAsync();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
