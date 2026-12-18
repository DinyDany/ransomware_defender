using Xunit;

namespace RansomwareDefense.Agent.Tests;

[Trait("Category", "Integration")]
public sealed class ScriptArchiveTests
{
    [Fact]
    public void RunSafeTestsScript_CreatesRunArchiveAndMetadata()
    {
        var script = File.ReadAllText(FindScript("run_safe_tests.ps1"));

        Assert.Contains("logs", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("runs", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$runDirectory", script, StringComparison.Ordinal);
        Assert.Contains("run_metadata.json", script, StringComparison.Ordinal);
        Assert.Contains("Run archive created", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RunSafeTestsScript_ArchivesSummaryFiles()
    {
        var script = File.ReadAllText(FindScript("run_safe_tests.ps1"));

        Assert.Contains("export_test_report.ps1", script, StringComparison.Ordinal);
        Assert.Contains("export_dashboard.ps1", script, StringComparison.Ordinal);
        Assert.Contains("test_evaluation_summary.md", script, StringComparison.Ordinal);
        Assert.Contains("test_evaluation_summary.csv", script, StringComparison.Ordinal);
        Assert.Contains("dashboard.html", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportTestReportScript_SupportsOutputDirectory()
    {
        var script = File.ReadAllText(FindScript("export_test_report.ps1"));

        Assert.Contains("[string]$OutputDirectory", script, StringComparison.Ordinal);
        Assert.Contains("$resolvedOutputDirectory", script, StringComparison.Ordinal);
        Assert.Contains("test_evaluation_summary.md", script, StringComparison.Ordinal);
        Assert.Contains("test_evaluation_summary.csv", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ListTestRunsScript_HandlesMissingRunsDirectory()
    {
        var script = File.ReadAllText(FindScript("list_test_runs.ps1"));

        Assert.Contains("No run archives found", script, StringComparison.Ordinal);
        Assert.Contains("return", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_SupportsInputDirectoryAndOutputFile()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("[string]$InputDirectory", script, StringComparison.Ordinal);
        Assert.Contains("[string]$OutputFile", script, StringComparison.Ordinal);
        Assert.Contains("[string]$MeasurementName", script, StringComparison.Ordinal);
        Assert.Contains("[string]$MeasurementType", script, StringComparison.Ordinal);
        Assert.Contains("[string]$MeasurementId", script, StringComparison.Ordinal);
        Assert.Contains("health_status.json", script, StringComparison.Ordinal);
        Assert.Contains("test_evaluation_report.json", script, StringComparison.Ordinal);
        Assert.Contains("detection_report.json", script, StringComparison.Ordinal);
        Assert.Contains("alert_report.json", script, StringComparison.Ordinal);
        Assert.Contains("response_report.json", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_ShowsMeasurementIdentityAndMixedWarning()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("<h1>$(HtmlEncode $MeasurementName)</h1>", script, StringComparison.Ordinal);
        Assert.Contains("Export source: ", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Raw source directory: ", script, StringComparison.Ordinal);
        Assert.Contains("profile_measurement_metadata.json", script, StringComparison.Ordinal);
        Assert.Contains("Get-MeasurementExportQuality", script, StringComparison.Ordinal);
        Assert.Contains("HtmlEncode $reason", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_IncludesOptionalBenignBaselineSection()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("benign_baseline_report.json", script, StringComparison.Ordinal);
        Assert.Contains("Benign Baseline Summary", script, StringComparison.Ordinal);
        Assert.Contains("false_positive_blocks", script, StringComparison.Ordinal);
        Assert.Contains("Missing report: benign_baseline_report.json", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_IncludesFileActivityMlComparisonSection()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("file_activity_model_comparison_report.json", script, StringComparison.Ordinal);
        Assert.Contains("File Activity ML Comparison", script, StringComparison.Ordinal);
        Assert.Contains("Model available count", script, StringComparison.Ordinal);
        Assert.Contains("Disagreement count", script, StringComparison.Ordinal);
        Assert.Contains("Scenario breakdown", script, StringComparison.Ordinal);
        Assert.Contains("Heuristic original", script, StringComparison.Ordinal);
        Assert.Contains("Downgrade", script, StringComparison.Ordinal);
        Assert.Contains("No heuristic/ML disagreements recorded yet.", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_IncludesFalsePositiveAnalysisSection()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("False Positive Analysis", script, StringComparison.Ordinal);
        Assert.Contains("likely_false_positive_category", script, StringComparison.Ordinal);
        Assert.Contains("downgrade_reason", script, StringComparison.Ordinal);
        Assert.Contains("Original decision", script, StringComparison.Ordinal);
        Assert.Contains("recommendations", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RunBenignBaselineTestsScript_CreatesBaselineReport()
    {
        var script = File.ReadAllText(FindScript("run_benign_baseline_tests.ps1"));

        Assert.Contains("benign-document-editing", script, StringComparison.Ordinal);
        Assert.Contains("benign-photo-import", script, StringComparison.Ordinal);
        Assert.Contains("benign-package-restore", script, StringComparison.Ordinal);
        Assert.Contains("benign_baseline_report.json", script, StringComparison.Ordinal);
        Assert.Contains("false_positive_blocks", script, StringComparison.Ordinal);
        Assert.Contains("false_positive_warnings", script, StringComparison.Ordinal);
        Assert.Contains("false_positive_analysis", script, StringComparison.Ordinal);
        Assert.Contains("build_or_cache_activity", script, StringComparison.Ordinal);
        Assert.Contains("downgrade_applied", script, StringComparison.Ordinal);
        Assert.Contains("original_decision", script, StringComparison.Ordinal);
        Assert.Contains("final_decision", script, StringComparison.Ordinal);
        Assert.Contains("Collect more benign build/cache activity samples before changing block policy.", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_training_rows_added", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_available", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtendedTrainingDataCollectionScript_ExcludesControlledTerminationDemo()
    {
        var script = File.ReadAllText(FindScript("run_training_data_collection_extended.ps1"));

        Assert.Contains("[int]$Repetitions = 10", script, StringComparison.Ordinal);
        Assert.Contains("training_data_collection_summary.json", script, StringComparison.Ordinal);
        Assert.Contains("benign-package-restore", script, StringComparison.Ordinal);
        Assert.Contains("[bool]$ClearTrainingData = $false", script, StringComparison.Ordinal);
        Assert.Contains("ControlledTerminationDemo must not be part", script, StringComparison.Ordinal);
        Assert.Contains("if ($allScenarios -contains \"controlled-termination-demo\")", script, StringComparison.Ordinal);
    }

    [Fact]
    public void TrainFileActivityModelScript_RunsTrainAndEvaluateScripts()
    {
        var script = File.ReadAllText(FindScript("train_file_activity_model.ps1"));

        Assert.Contains("train_file_activity_model.py", script, StringComparison.Ordinal);
        Assert.Contains("evaluate_file_activity_model.py", script, StringComparison.Ordinal);
        Assert.Contains(".venv", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityTraining_UsesGroupedValidationMetadata()
    {
        var source = File.ReadAllText(FindRepoFile("ml-python", "src", "train_file_activity_model.py"));

        Assert.Contains("GroupShuffleSplit", source, StringComparison.Ordinal);
        Assert.Contains("\"group_shuffle_split_by_run_id\"", source, StringComparison.Ordinal);
        Assert.Contains("\"group_shuffle_split_by_scenario\"", source, StringComparison.Ordinal);
        Assert.Contains("\"random_row_split_no_group_available\"", source, StringComparison.Ordinal);
        Assert.Contains("\"split_strategy\"", source, StringComparison.Ordinal);
        Assert.Contains("\"possible_leakage_warning\"", source, StringComparison.Ordinal);
        Assert.Contains("train_groups = set(groups.iloc[train_index])", source, StringComparison.Ordinal);
        Assert.Contains("test_groups = set(groups.iloc[test_index])", source, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutEvaluationScript_WritesHoldoutReport()
    {
        var script = File.ReadAllText(FindScript("evaluate_file_activity_holdout.ps1"));
        var source = File.ReadAllText(FindRepoFile("ml-python", "src", "evaluate_file_activity_holdout.py"));

        Assert.Contains("file_activity_model_holdout_report.json", script, StringComparison.Ordinal);
        Assert.Contains("evaluate_file_activity_holdout.py", script, StringComparison.Ordinal);
        Assert.Contains("\"generated_at\"", source, StringComparison.Ordinal);
        Assert.Contains("\"confusion_matrix\"", source, StringComparison.Ordinal);
        Assert.Contains("\"threshold\"", source, StringComparison.Ordinal);
        Assert.Contains("\"scenario_breakdown\"", source, StringComparison.Ordinal);
        Assert.Contains("\"train_holdout_run_id_overlap_count\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_ShowsFileActivityValidationHardening()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("Split strategy", script, StringComparison.Ordinal);
        Assert.Contains("Group column", script, StringComparison.Ordinal);
        Assert.Contains("Train groups", script, StringComparison.Ordinal);
        Assert.Contains("possible_leakage_warning", script, StringComparison.Ordinal);
        Assert.Contains("Validation is grouped by run_id", script, StringComparison.Ordinal);
        Assert.Contains("File Activity ML Holdout Validation", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_holdout_report.json", script, StringComparison.Ordinal);
        Assert.Contains("Holdout validation report is not available yet.", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_UsesHoldoutCsvAndSafeScenarios()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("[int]$Repetitions = 5", script, StringComparison.Ordinal);
        Assert.Contains("[bool]$StartAgent = $false", script, StringComparison.Ordinal);
        Assert.Contains("holdout_collection_summary.json", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_holdout.csv", script, StringComparison.Ordinal);
        Assert.Contains("benign-project-build", script, StringComparison.Ordinal);
        Assert.Contains("suspicious-rename", script, StringComparison.Ordinal);
        Assert.Contains("ControlledTerminationDemo must not be part", script, StringComparison.Ordinal);
        Assert.DoesNotContain("file_activity_training_windows.csv", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_VerifiesAgentIsRunning()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("Test-AgentRunning", script, StringComparison.Ordinal);
        Assert.Contains("http://127.0.0.1:5000/health", script, StringComparison.Ordinal);
        Assert.Contains("Agent is not running", script, StringComparison.Ordinal);
        Assert.Contains("dotnet run --project", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_DiagnosticsInSummary()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("collection_successful", script, StringComparison.Ordinal);
        Assert.Contains("agent_was_running", script, StringComparison.Ordinal);
        Assert.Contains("agent_process_id", script, StringComparison.Ordinal);
        Assert.Contains("agent_process_name", script, StringComparison.Ordinal);
        Assert.Contains("agent_detection_method", script, StringComparison.Ordinal);
        Assert.Contains("agent_command_line", script, StringComparison.Ordinal);
        Assert.Contains("training_data_mode_requested", script, StringComparison.Ordinal);
        Assert.Contains("training_data_mode_effective", script, StringComparison.Ordinal);
        Assert.Contains("holdout_csv_exists", script, StringComparison.Ordinal);
        Assert.Contains("error_message", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_FailsIfNoRowsCollected()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("$rowsAdded -gt 0", script, StringComparison.Ordinal);
        Assert.Contains("No holdout feature rows were collected", script, StringComparison.Ordinal);
        Assert.Contains("if (-not $collectionSuccessful)", script, StringComparison.Ordinal);
        Assert.Contains("exit 1", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutEvaluationScript_GivesHelpfulErrorIfCsvMissing()
    {
        var script = File.ReadAllText(FindScript("evaluate_file_activity_holdout.ps1"));

        Assert.Contains("Holdout CSV not found", script, StringComparison.Ordinal);
        Assert.Contains("run_file_activity_holdout_collection.ps1", script, StringComparison.Ordinal);
        Assert.Contains("-StartAgent", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_DetectsDuplicateAgent()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("Get-AgentProcessDetections", script, StringComparison.Ordinal);
        Assert.Contains("Get-AgentProcessCandidates", script, StringComparison.Ordinal);
        Assert.Contains("RansomwareDefense.Agent", script, StringComparison.Ordinal);
        Assert.Contains("already running", script, StringComparison.Ordinal);
        Assert.Contains("reusing PID", script, StringComparison.Ordinal);
        Assert.Contains("Multiple agent processes detected. Stop duplicates before running holdout collection.", script, StringComparison.Ordinal);
        Assert.Contains("RansomwareDefense.Agent.csproj", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_HandlesAgentLogging()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("agent_startup_stdout.log", script, StringComparison.Ordinal);
        Assert.Contains("agent_startup_stderr.log", script, StringComparison.Ordinal);
        Assert.Contains("RedirectStandardOutput", script, StringComparison.Ordinal);
        Assert.Contains("RedirectStandardError", script, StringComparison.Ordinal);
    }

    [Fact]
    public void FileActivityHoldoutCollectionScript_TrackAgentState()
    {
        var script = File.ReadAllText(FindScript("run_file_activity_holdout_collection.ps1"));

        Assert.Contains("agent_start_requested", script, StringComparison.Ordinal);
        Assert.Contains("agent_started_by_script", script, StringComparison.Ordinal);
        Assert.Contains("agent_reused_existing", script, StringComparison.Ordinal);
        Assert.Contains("agent_process_id", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RunMeasurementScript_OrchestratesMetadataAndExports()
    {
        var script = File.ReadAllText(FindScript("run_measurement.ps1"));

        Assert.Contains("[string]$MeasurementName", script, StringComparison.Ordinal);
        Assert.Contains("[string]$MeasurementType", script, StringComparison.Ordinal);
        Assert.Contains("[string]$Profile = \"DemoSafe\"", script, StringComparison.Ordinal);
        Assert.Contains("[int]$Repetitions = 1", script, StringComparison.Ordinal);
        Assert.Contains("[bool]$RunSafeTests = $true", script, StringComparison.Ordinal);
        Assert.Contains("run_metadata.json", script, StringComparison.Ordinal);
        Assert.Contains("Save-MeasurementMetadata -Status \"running\"", script, StringComparison.Ordinal);
        Assert.Contains("Save-MeasurementMetadata -Status \"completed\"", script, StringComparison.Ordinal);
        Assert.Contains("Save-MeasurementMetadata -Status \"failed\"", script, StringComparison.Ordinal);
        Assert.Contains("Save-MeasurementMetadata -Status \"cancelled\"", script, StringComparison.Ordinal);
        Assert.Contains("-FailedStep $Name", script, StringComparison.Ordinal);
        Assert.Contains("-ErrorMessage $message", script, StringComparison.Ordinal);
        Assert.Contains("finally", script, StringComparison.Ordinal);
        Assert.Contains("Stop-StartedMeasurementAgent", script, StringComparison.Ordinal);
        Assert.Contains("export_dashboard.ps1", script, StringComparison.Ordinal);
        Assert.Contains("export_thesis_package.ps1", script, StringComparison.Ordinal);
        Assert.Contains("export_test_report.ps1", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RunMeasurementScript_UsesSafeAgentDetectionAndNoDuplicateStart()
    {
        var script = File.ReadAllText(FindScript("run_measurement.ps1"));

        Assert.Contains("AgentReadyTimeoutSeconds", script, StringComparison.Ordinal);
        Assert.Contains("Test-AgentReadyFromStdout", script, StringComparison.Ordinal);
        Assert.Contains("Application started", script, StringComparison.Ordinal);
        Assert.Contains("health_status=healthy", script, StringComparison.Ordinal);
        Assert.Contains("Health status healthy", script, StringComparison.Ordinal);
        Assert.Contains("Write-AgentReadinessDiagnostics", script, StringComparison.Ordinal);
        Assert.Contains("last 30 stdout lines", script, StringComparison.Ordinal);
        Assert.Contains("last 30 stderr lines", script, StringComparison.Ordinal);
        Assert.Contains("Get-AgentProcessCandidates", script, StringComparison.Ordinal);
        Assert.Contains("RansomwareDefense.Agent.csproj", script, StringComparison.Ordinal);
        Assert.Contains("Agent already running; reusing PID", script, StringComparison.Ordinal);
        Assert.Contains("Existing agent was reused; leaving it running.", script, StringComparison.Ordinal);
        Assert.Contains("agentStartedByScript", script, StringComparison.Ordinal);
        Assert.Contains("agentReusedExisting", script, StringComparison.Ordinal);
        Assert.Contains("agentStoppedByScript", script, StringComparison.Ordinal);
        Assert.Contains("agentStopResult", script, StringComparison.Ordinal);
        Assert.Contains("measurement_agent_stdout.log", script, StringComparison.Ordinal);
        Assert.Contains("measurement_agent_stderr.log", script, StringComparison.Ordinal);
        Assert.Contains("Multiple agent processes detected. Stop duplicates before running measurement.", script, StringComparison.Ordinal);
        Assert.Contains("$script:startedAgent = $process", script, StringComparison.Ordinal);
        Assert.Contains("\"drained\"", script, StringComparison.Ordinal);
        Assert.Contains("\"drain_incomplete\"", script, StringComparison.Ordinal);
        Assert.Contains("\"killed\"", script, StringComparison.Ordinal);
        Assert.Contains("\"not_running\"", script, StringComparison.Ordinal);
        Assert.Contains("\"failed_to_stop\"", script, StringComparison.Ordinal);
        Assert.Contains("reused_existing_left_running", script, StringComparison.Ordinal);
    }

    [Fact]
    public void RunMeasurementScript_ContainsControlledEncryptionPreventionWorkflow()
    {
        var script = File.ReadAllText(FindScript("run_measurement.ps1"));

        Assert.Contains("RunControlledEncryptionPrevention", script, StringComparison.Ordinal);
        Assert.Contains("controlled_encryption_prevention_report.json", script, StringComparison.Ordinal);
        Assert.Contains("ControlledEncryptionDemo", script, StringComparison.Ordinal);
        Assert.Contains("controlled-real-encryption-restore", script, StringComparison.Ordinal);
        Assert.Contains("prevention_successful", script, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_termination", script, StringComparison.Ordinal);
        Assert.Contains("ControlledEncryptionWorkerDelayMs", script, StringComparison.Ordinal);
        Assert.Contains("--delay-ms $ControlledEncryptionWorkerDelayMs", script, StringComparison.Ordinal);
        Assert.Contains("restore_successful", script, StringComparison.Ordinal);
        Assert.Contains("prevention_target_met", script, StringComparison.Ordinal);
        Assert.Contains("prevention_target_files_before_termination", script, StringComparison.Ordinal);
        Assert.Contains("$filesBeforeTermination -le $preventionTargetFilesBeforeTermination", script, StringComparison.Ordinal);
        Assert.Matches(@"\$effectiveFinalDecisionSource = if \(\$aggregateActionSuccessful\) \{\s*""SILRAD_PROCESS_WINDOW_AGGREGATION""\s*\} elseif \(\$blockDecisionSource\) \{\s*\$blockDecisionSource", script);
        Assert.Matches(@"(?m)^\s*decision_source = \$effectiveFinalDecisionSource\s*$", script);
        Assert.Matches(@"(?m)^\s*final_decision_source = \$effectiveFinalDecisionSource\s*$", script);
    }

    [Fact]
    public void MeasurementMetadataScript_ContainsAgentLifecycleFields()
    {
        var script = File.ReadAllText(FindScript("measurement_metadata.ps1"));

        Assert.Contains("Convert-ToIsoUtcDateTimeString", script, StringComparison.Ordinal);
        Assert.Contains("Get-ScenarioRunIds", script, StringComparison.Ordinal);
        Assert.Contains("[string]$MeasurementId", script, StringComparison.Ordinal);
        Assert.Contains("[string]$StartedAt", script, StringComparison.Ordinal);
        Assert.Contains("MeasurementId", script, StringComparison.Ordinal);
        Assert.Contains("CreationTimeUtc", script, StringComparison.Ordinal);
        Assert.Contains("LastWriteTimeUtc", script, StringComparison.Ordinal);
        Assert.Contains("agent_started_by_script", script, StringComparison.Ordinal);
        Assert.Contains("agent_reused_existing", script, StringComparison.Ordinal);
        Assert.Contains("agent_process_id", script, StringComparison.Ordinal);
        Assert.Contains("agent_stopped_by_script", script, StringComparison.Ordinal);
        Assert.Contains("agent_stop_result", script, StringComparison.Ordinal);
        Assert.Contains("agent_stdout_log", script, StringComparison.Ordinal);
        Assert.Contains("agent_stderr_log", script, StringComparison.Ordinal);
        Assert.Contains("created_at_local", script, StringComparison.Ordinal);
        Assert.Contains("started_at_local", script, StringComparison.Ordinal);
        Assert.Contains("finished_at_local", script, StringComparison.Ordinal);
    }

    [Fact]
    public void DashboardAndThesisExports_ShowControlledEncryptionPrevention()
    {
        var dashboard = File.ReadAllText(FindScript("export_dashboard.ps1"));
        var thesis = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("Controlled Real Encryption Prevention", dashboard, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_first_warn", dashboard, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_first_block", dashboard, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_termination", dashboard, StringComparison.Ordinal);
        Assert.Contains("prevention_target_met", dashboard, StringComparison.Ordinal);
        Assert.Contains("decision_source", dashboard, StringComparison.Ordinal);
        Assert.Contains("restore_successful", dashboard, StringComparison.Ordinal);
        Assert.Contains("Szimuláció és beavatkozás", thesis, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_first_warn", thesis, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_first_block", thesis, StringComparison.Ordinal);
        Assert.Contains("files_encrypted_before_termination", thesis, StringComparison.Ordinal);
        Assert.Contains("prevention_target_met", thesis, StringComparison.Ordinal);
        Assert.Contains("prevention_target_files_before_termination", thesis, StringComparison.Ordinal);
        Assert.Contains("prevention_events", dashboard, StringComparison.Ordinal);
    }

    [Fact]
    public void RunMeasurementScript_EnforcesSafetyBoundaries()
    {
        var script = File.ReadAllText(FindScript("run_measurement.ps1"));

        Assert.Contains(@"$isIsolatedLabEnforcedProfile = $activeProfile -in @(""IsolatedLabEnforced"", ""SilradProcessEventsEnforced"")", script, StringComparison.Ordinal);
        Assert.Contains("if (-not $dryRun -and", script, StringComparison.Ordinal);
        Assert.Contains(@"-not [string]::Equals($activeProfile, ""ControlledTerminationDemo"", [StringComparison]::OrdinalIgnoreCase) -and", script, StringComparison.Ordinal);
        Assert.Contains(@"-not [string]::Equals($activeProfile, ""ControlledEncryptionDemo"", [StringComparison]::OrdinalIgnoreCase) -and", script, StringComparison.Ordinal);
        Assert.Matches(@"-not \$isIsolatedLabEnforcedProfile\) \{\s*throw ""DryRun=false is only allowed", script);
        Assert.Contains("RunControlledTerminationDemo requires -Profile ControlledTerminationDemo.", script, StringComparison.Ordinal);
        Assert.Contains("Active appsettings profile must be ControlledTerminationDemo", script, StringComparison.Ordinal);
        Assert.Contains("RunControlledEncryptionPrevention requires -Profile ControlledEncryptionDemo.", script, StringComparison.Ordinal);
        Assert.Contains("Python API is required for ML/holdout measurements.", script, StringComparison.Ordinal);
        Assert.Contains("logs\\simulator_runs\\*.json", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Remove-Item -LiteralPath $repoRoot", script, StringComparison.Ordinal);
    }

    [Fact]

    public void InferenceApi_ExposesFileActivityPredictionEndpoint()
    {
        var source = File.ReadAllText(FindRepoFile("ml-python", "src", "inference_api.py"));

        Assert.Contains("@app.post(\"/predict-file-activity\")", source, StringComparison.Ordinal);
        Assert.Contains("\"model_available\": False", source, StringComparison.Ordinal);
        Assert.Contains("\"decision\": \"unavailable\"", source, StringComparison.Ordinal);
        Assert.Contains("suspicious_probability", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_ReportsMissingJsonFiles()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("Missing report", script, StringComparison.Ordinal);
        Assert.Contains("health_status.json", script, StringComparison.Ordinal);
        Assert.Contains("$missingReports", script, StringComparison.Ordinal);
        Assert.Contains("dashboard.html", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDashboardScript_ShowsCoverageWithoutRepeatingHealthMetadata()
    {
        var script = File.ReadAllText(FindScript("export_dashboard.ps1"));

        Assert.Contains("Events received by agent", script, StringComparison.Ordinal);
        Assert.Contains("$sysmonReadinessReport.log_error", script, StringComparison.Ordinal);
        Assert.Contains("$health.warnings", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Age (seconds)", script, StringComparison.Ordinal);
        Assert.DoesNotContain("last checked:", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_UsesLogsAsDefaultInput()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("[string]$InputDirectory", script, StringComparison.Ordinal);
        Assert.Contains("[string]$OutputDirectory", script, StringComparison.Ordinal);
        Assert.Contains("$logsDirectory", script, StringComparison.Ordinal);
        Assert.Contains("thesis_exports", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_UsesExplicitInputDirectoryWithoutAutoFinalSelection()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("if (-not [string]::IsNullOrWhiteSpace($InputDirectory))", script, StringComparison.Ordinal);
        Assert.Contains("return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $InputDirectory))", script, StringComparison.Ordinal);
        Assert.Contains("Using input directory:", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_DoesNotUseThesisExportsAsInputFallback()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.DoesNotContain("Get-LatestDirectory (Join-Path $LogsDirectory \"thesis_exports\")", script, StringComparison.Ordinal);
        Assert.DoesNotContain("return $latestThesis", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_RejectsEmptyFinalMeasurementProfileFolders()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("Get-FinalMeasurementProfileScore", script, StringComparison.Ordinal);
        Assert.Contains("profile_measurement_metadata.json", script, StringComparison.Ordinal);
        Assert.Contains("$hasMeaningfulReport", script, StringComparison.Ordinal);
        Assert.Contains("$score -ge 3", script, StringComparison.Ordinal);
        Assert.Contains("Get-LatestCompleteFinalMeasurementProfileDirectory", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_WritesSummaryEvenWhenReportsAreMissing()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("Write-Warning", script, StringComparison.Ordinal);
        Assert.Contains("thesis_measurement_summary.md", script, StringComparison.Ordinal);
        Assert.Contains("Hiányzó riportok", script, StringComparison.Ordinal);
        Assert.Contains("$expectedReports -contains $fileName", script, StringComparison.Ordinal);
        Assert.Contains("foreach ($missing in $missingFiles)", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_WarnsAboutMixedDemoSafeData()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("Get-MeasurementExportQuality", script, StringComparison.Ordinal);
        Assert.Contains("$exportQuality.reasons", script, StringComparison.Ordinal);
        var scope = File.ReadAllText(FindScript("measurement_export_scope.ps1"));
        Assert.Contains("$Metadata.active_profile -eq \"DemoSafe\"", scope, StringComparison.Ordinal);
        Assert.Contains("$response.real_actions -gt 0", scope, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_IncludesMlHeuristicComparisonSection()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("file_activity_model_comparison_report.json", script, StringComparison.Ordinal);
        Assert.Contains("$fileActivityComparison.model_available_count -gt 0", script, StringComparison.Ordinal);
        Assert.Contains("$fileActivityComparison.agreement_count", script, StringComparison.Ordinal);
        Assert.Contains("$fileActivityComparison.disagreement_count", script, StringComparison.Ordinal);
        Assert.DoesNotContain("decision fusion", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_IncludesMlValidationReliabilitySection()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("$fileActivityHoldout.train_holdout_run_id_overlap_count", script, StringComparison.Ordinal);
        Assert.Contains("$fileActivityHoldout.possible_holdout_leakage_warning", script, StringComparison.Ordinal);
        Assert.Contains("$fileActivityHoldout.holdout_sha256", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_holdout_report.json", script, StringComparison.Ordinal);
        Assert.DoesNotContain("split_strategy", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_IncludesMeasuredFalsePositivesWithoutDevelopmentNotes()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("$benignBaseline.total_benign_scenarios", script, StringComparison.Ordinal);
        Assert.Contains("$benignBaseline.false_positive_warnings", script, StringComparison.Ordinal);
        Assert.Contains("$benignBaseline.false_positive_blocks", script, StringComparison.Ordinal);
        Assert.DoesNotContain("kovetkezo fejlesztesi celpont", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportFinalMeasurementPackageScript_WritesMeasurementIdentityMetadata()
    {
        var script = File.ReadAllText(FindScript("export_final_measurement_package.ps1"));

        Assert.Contains("profile_measurement_metadata.json", script, StringComparison.Ordinal);
        Assert.Contains("measurement_type", script, StringComparison.Ordinal);
        Assert.Contains("measurement_id", script, StringComparison.Ordinal);
        Assert.Contains("contains_controlled_termination_data", script, StringComparison.Ordinal);
        Assert.Contains("contains_benign_baseline_data", script, StringComparison.Ordinal);
        Assert.Contains("contains_file_activity_ml_metrics", script, StringComparison.Ordinal);
        Assert.Contains("mixed_data_warning", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportFinalMeasurementPackageScript_IncludesFileActivityMlComparisonSummary()
    {
        var script = File.ReadAllText(FindScript("export_final_measurement_package.ps1"));

        Assert.Contains("file_activity_model_comparison_report.json", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_agreement_count", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_disagreement_count", script, StringComparison.Ordinal);
        Assert.Contains("File activity ML comparison", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_holdout_report.json", script, StringComparison.Ordinal);
        Assert.Contains("file_activity_model_split_strategy", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ClearMeasurementLogsScript_PreservesArchivesAndTrainingDataByDefault()
    {
        var script = File.ReadAllText(FindScript("clear_measurement_logs.ps1"));

        Assert.Contains("[bool]$ClearTrainingData = $false", script, StringComparison.Ordinal);
        Assert.Contains("current_measurement_context.json", script, StringComparison.Ordinal);
        Assert.Contains("controlled_termination_report.json", script, StringComparison.Ordinal);
        Assert.Contains("Training dataset preserved", script, StringComparison.Ordinal);
        Assert.Contains("logs\\runs, logs\\thesis_exports, and logs\\final_measurements were preserved", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_UsesValidatedSourceMetadata()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("$runMetadata = Initialize-MeasurementExportScope -SourceDirectory $sourceDirectory -RequestedMeasurementId $MeasurementId", script, StringComparison.Ordinal);
        Assert.Contains("$MeasurementId = [string]$runMetadata.measurement_id", script, StringComparison.Ordinal);
        Assert.DoesNotContain("-CreateIfMissing", script, StringComparison.Ordinal);
        Assert.Contains("Measurement ID:", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Run ID will be n/a", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportThesisPackageScript_IncludesScenarioTableWhenEvaluationReportExists()
    {
        var script = File.ReadAllText(FindScript("export_thesis_package.ps1"));

        Assert.Contains("scenario_results", script, StringComparison.Ordinal);
        Assert.Contains("| Forgatókönyv | Engedélyezés | Figyelmeztetés | Blokkolási döntés | Eredmény |", script, StringComparison.Ordinal);
        Assert.Contains("$row.evaluation_status", script, StringComparison.Ordinal);
    }

    private static string FindScript(string scriptName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "scripts", scriptName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate scripts/{scriptName}.");
    }

    private static string FindRepoFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var parts = new[] { directory.FullName }.Concat(relativeParts).ToArray();
            var candidate = Path.Combine(parts);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate {Path.Combine(relativeParts)}.");
    }
}
