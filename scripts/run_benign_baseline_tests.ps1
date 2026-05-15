param(
    [bool]$CleanLogs = $false,
    [int]$DelayBetweenScenariosSeconds = 2,
    [int]$EvaluationWaitSeconds = 35
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$targetDirectory = "C:\RansomwareDefenseTest"
$logsDirectory = Join-Path $repoRoot "logs"
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$reportPath = Join-Path $logsDirectory "benign_baseline_report.json"
$measurementContextPath = Join-Path $logsDirectory "current_measurement_context.json"
$agentAppsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"

$scenarios = @(
    "benign-small",
    "benign-editor",
    "benign-backup",
    "benign-document-editing",
    "benign-photo-import",
    "benign-project-build",
    "benign-package-restore",
    "benign-log-rotation",
    "benign-backup-large"
)

function Read-OptionalJson {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        Write-Warning "Invalid JSON skipped: $Path"
        return $null
    }
}

function Get-ExpectedResult {
    param([string]$Scenario)

    switch ($Scenario) {
        "benign-small" { return "allow" }
        "benign-editor" { return "allow" }
        "benign-document-editing" { return "allow" }
        default { return "allow_or_warn" }
    }
}

function Get-FeatureValue {
    param(
        $Event,
        [string[]]$Names
    )

    if (-not $Event -or -not $Event.features) {
        return 0.0
    }

    foreach ($name in $Names) {
        if ($Event.features.PSObject.Properties.Name -contains $name) {
            $value = $Event.features.$name
            if ($null -ne $value) {
                return [double]$value
            }
        }
    }

    return 0.0
}

function Get-LikelyFalsePositiveCategory {
    param(
        [string]$Scenario,
        $Events
    )

    switch ($Scenario) {
        "benign-project-build" { return "build_or_cache_activity" }
        "benign-package-restore" { return "build_or_cache_activity" }
        "benign-backup" { return "backup_like_activity" }
        "benign-backup-large" { return "backup_like_activity" }
        "benign-log-rotation" { return "log_rotation_like_activity" }
        "benign-photo-import" { return "media_import_like_activity" }
        "benign-small" { return "document_editing_like_activity" }
        "benign-editor" { return "document_editing_like_activity" }
        "benign-document-editing" { return "document_editing_like_activity" }
        default { return "unknown_benign_high_activity" }
    }
}

function New-FalsePositiveAnalysis {
    param($ScenarioResults)

    $failed = @($ScenarioResults | Where-Object { -not [bool]$_["test_passed"] })
    $failedDetails = @()
    $allReasons = @()
    $recommendations = [System.Collections.Generic.List[string]]::new()

    foreach ($scenarioResult in $failed) {
        $scenario = [string]$scenarioResult["scenario"]
        $evaluationItem = if ($evaluation -and $evaluation.scenario_results) {
            @($evaluation.scenario_results | Where-Object { $_.scenario -eq $scenario } | Select-Object -Last 1)
        } else {
            @()
        }

        $blockedEvents = if ($evaluationItem.Count -gt 0 -and $evaluationItem[0].blocked_events) {
            @($evaluationItem[0].blocked_events)
        } else {
            @()
        }

        $heuristicReasons = @($blockedEvents | ForEach-Object { $_.reason } | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Select-Object -Unique)
        $mlProbabilities = @($blockedEvents | ForEach-Object { $_.file_activity_model_probability } | Where-Object { $null -ne $_ })
        $mlDecisions = @($blockedEvents | ForEach-Object { $_.file_activity_model_decision } | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Select-Object -Unique)
        $downgradedEvents = @($blockedEvents | Where-Object { $_.downgrade_applied -eq $true })
        $originalDecisions = @($blockedEvents | ForEach-Object { $_.heuristic_original_decision } | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Select-Object -Unique)
        $finalDecisions = @($blockedEvents | ForEach-Object { if ($_.heuristic_final_decision) { $_.heuristic_final_decision } else { $_.decision } } | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Select-Object -Unique)
        $downgradeReasons = @($blockedEvents | ForEach-Object { $_.downgrade_reason } | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | Select-Object -Unique)
        $allReasons += $heuristicReasons

        if ([string]::Equals($scenario, "benign-project-build", [StringComparison]::OrdinalIgnoreCase)) {
            $message = "Collect more benign build/cache activity samples before changing block policy."
            if (-not $recommendations.Contains($message)) {
                $recommendations.Add($message)
            }
        }

        $failedDetails += [ordered]@{
            scenario = $scenario
            expected_result = $scenarioResult["expected_result"]
            allow_count = [int]$scenarioResult["allow_count"]
            warn_count = [int]$scenarioResult["warn_count"]
            block_count = [int]$scenarioResult["block_count"]
            max_total_events = if ($blockedEvents.Count -gt 0) { [int](($blockedEvents | ForEach-Object { Get-FeatureValue $_ @("total_events", "total_file_events") } | Measure-Object -Maximum).Maximum) } else { 0 }
            max_estimated_write_intensity = if ($blockedEvents.Count -gt 0) { [double](($blockedEvents | ForEach-Object { Get-FeatureValue $_ @("estimated_write_intensity") } | Measure-Object -Maximum).Maximum) } else { 0.0 }
            max_file_rename_count = if ($blockedEvents.Count -gt 0) { [int](($blockedEvents | ForEach-Object { Get-FeatureValue $_ @("renamed_count", "file_rename_count") } | Measure-Object -Maximum).Maximum) } else { 0 }
            max_file_create_count = if ($blockedEvents.Count -gt 0) { [int](($blockedEvents | ForEach-Object { Get-FeatureValue $_ @("created_count", "file_create_count") } | Measure-Object -Maximum).Maximum) } else { 0 }
            max_file_change_count = if ($blockedEvents.Count -gt 0) { [int](($blockedEvents | ForEach-Object { Get-FeatureValue $_ @("changed_count", "file_change_count") } | Measure-Object -Maximum).Maximum) } else { 0 }
            heuristic_reasons = @($heuristicReasons)
            ml_probabilities = @($mlProbabilities)
            ml_decisions = @($mlDecisions)
            downgrade_applied = $downgradedEvents.Count -gt 0
            original_decision = if ($originalDecisions.Count -gt 0) { $originalDecisions[0] } else { "block" }
            final_decision = if ($finalDecisions.Count -gt 0) { $finalDecisions[0] } else { "block" }
            downgrade_reason = if ($downgradeReasons.Count -gt 0) { $downgradeReasons[0] } else { $null }
            likely_false_positive_category = Get-LikelyFalsePositiveCategory -Scenario $scenario -Events $blockedEvents
        }
    }

    if ($failedDetails.Count -gt 0) {
        $generalRecommendation = "Use the false positive details as additional labeled benign training data before changing global block thresholds."
        if (-not $recommendations.Contains($generalRecommendation)) {
            $recommendations.Add($generalRecommendation)
        }
    }

    $topReasons = @($allReasons |
        Group-Object |
        Sort-Object Count -Descending |
        Select-Object -First 5 |
        ForEach-Object {
            [ordered]@{
                reason = $_.Name
                count = $_.Count
            }
        })

    return [ordered]@{
        false_positive_block_count = @($ScenarioResults | Where-Object { [int]$_["block_count"] -gt 0 }).Count
        false_positive_warning_count = @($ScenarioResults | Where-Object { [int]$_["warn_count"] -gt 0 }).Count
        failed_benign_scenarios = $failedDetails
        top_false_positive_reasons = $topReasons
        recommendations = @($recommendations)
    }
}

function Write-BenignBaselineReport {
    param(
        [string]$EvaluationReportPath,
        [string]$OutputPath,
        [int]$TrainingRowsAdded,
        [bool]$FileActivityModelAvailable,
        [string]$FileActivityModelNotes
    )

    $evaluation = Read-OptionalJson $EvaluationReportPath
    $scenarioResults = @()

    foreach ($scenario in $scenarios) {
        $result = if ($evaluation -and $evaluation.scenario_results) {
            @($evaluation.scenario_results | Where-Object { $_.scenario -eq $scenario } | Select-Object -Last 1)
        } else {
            @()
        }

        if ($result.Count -gt 0) {
            $item = $result[0]
            $blockCount = [int]$item.block_count
            $warnCount = [int]$item.warn_count
            $expected = if ($item.expected_result) { [string]$item.expected_result } else { Get-ExpectedResult $scenario }
            $passed = if ($expected -eq "allow") {
                $blockCount -eq 0
            } else {
                $blockCount -eq 0
            }

            $scenarioResults += [ordered]@{
                scenario = $scenario
                expected_result = $expected
                total_decisions = [int]$item.total_decisions
                allow_count = [int]$item.allow_count
                warn_count = $warnCount
                block_count = $blockCount
                max_probability = [double]$item.max_probability
                test_passed = [bool]$passed
            }
        } else {
            $scenarioResults += [ordered]@{
                scenario = $scenario
                expected_result = Get-ExpectedResult $scenario
                total_decisions = 0
                allow_count = 0
                warn_count = 0
                block_count = 0
                max_probability = 0.0
                test_passed = $false
            }
        }
    }

    $falsePositiveBlocks = @($scenarioResults | Where-Object { [int]$_["block_count"] -gt 0 }).Count
    $falsePositiveWarnings = @($scenarioResults | Where-Object { [int]$_["warn_count"] -gt 0 }).Count
    $passed = @($scenarioResults | Where-Object { [bool]$_["test_passed"] }).Count

    $report = [ordered]@{
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        total_benign_scenarios = $scenarioResults.Count
        passed_benign_scenarios = $passed
        failed_benign_scenarios = $scenarioResults.Count - $passed
        false_positive_blocks = $falsePositiveBlocks
        false_positive_warnings = $falsePositiveWarnings
        false_positive_analysis = New-FalsePositiveAnalysis -ScenarioResults $scenarioResults
        file_activity_training_rows_added = $TrainingRowsAdded
        file_activity_model_available = $FileActivityModelAvailable
        file_activity_model_notes = $FileActivityModelNotes
        scenario_results = $scenarioResults
    }

    $directory = Split-Path -Parent $OutputPath
    if (-not [string]::IsNullOrWhiteSpace($directory)) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $OutputPath -Encoding UTF8
}

$activeProfile = "unknown"
if (Test-Path -LiteralPath $agentAppsettingsPath) {
    $settings = Read-OptionalJson $agentAppsettingsPath
    if ($settings -and $settings.Profile) {
        $activeProfile = [string]$settings.Profile
    }
}

Write-Host "RansomwareDefense benign baseline run"
Write-Host "Active profile: $activeProfile"
Write-Host "Target directory: $targetDirectory"
Write-Host "Safety notice: only benign SafeSimulator scenarios are executed; no malware, encryption, destructive file operations, or process termination are used."

if (-not [string]::Equals($activeProfile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase)) {
    Write-Warning "Benign baseline is intended for DemoSafe. Current appsettings profile is '$activeProfile'. The script will not change it automatically."
}

if (-not (Test-Path -LiteralPath $targetDirectory)) {
    New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
}

New-Item -ItemType Directory -Force -Path $logsDirectory | Out-Null
$measurementId = Get-Date -Format "yyyyMMdd_HHmmss"
$measurementContext = [ordered]@{
    measurement_name = "Benign baseline"
    measurement_type = "Benign baseline"
    measurement_id = $measurementId
    active_profile = $activeProfile
    dry_run = $true
    started_at = (Get-Date).ToUniversalTime().ToString("o")
    finished_at = $null
    scenario_group = "benign_baseline"
}
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8

$trainingCsvPath = Join-Path $logsDirectory "training\file_activity_training_windows.csv"
$trainingRowsBefore = if (Test-Path -LiteralPath $trainingCsvPath) {
    [math]::Max(0, @((Get-Content -LiteralPath $trainingCsvPath)).Count - 1)
} else {
    0
}

if ($CleanLogs) {
    Write-Host "Cleaning previous logs..."
    $pathsToRemove = @(
        "events.jsonl",
        "features.csv",
        "detection_report.json",
        "test_evaluation_report.json",
        "alerts.jsonl",
        "alert_report.json",
        "response_actions.jsonl",
        "response_report.json",
        "health_status.json",
        "test_evaluation_summary.md",
        "test_evaluation_summary.csv",
        "benign_baseline_report.json"
    )

    foreach ($relativePath in $pathsToRemove) {
        $path = Join-Path $logsDirectory $relativePath
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Force
        }
    }

    $simulatorRuns = Join-Path $logsDirectory "simulator_runs"
    if (Test-Path -LiteralPath $simulatorRuns) {
        Remove-Item -LiteralPath $simulatorRuns -Recurse -Force
    }
}

New-Item -ItemType Directory -Force -Path (Join-Path $logsDirectory "simulator_runs") | Out-Null

foreach ($scenario in $scenarios) {
    Write-Host ""
    Write-Host "Running benign baseline scenario: $scenario"
    dotnet run --project $simulatorProject -- $scenario

    if ($LASTEXITCODE -ne 0) {
        throw "SafeSimulator benign baseline scenario failed: $scenario"
    }

    if ($DelayBetweenScenariosSeconds -gt 0) {
        Start-Sleep -Seconds $DelayBetweenScenariosSeconds
    }
}

if ($EvaluationWaitSeconds -gt 0) {
    Write-Host ""
    Write-Host "Waiting $EvaluationWaitSeconds seconds for the agent to refresh evaluation reports..."
    Start-Sleep -Seconds $EvaluationWaitSeconds
}

$trainingRowsAfter = if (Test-Path -LiteralPath $trainingCsvPath) {
    [math]::Max(0, @((Get-Content -LiteralPath $trainingCsvPath)).Count - 1)
} else {
    0
}
$trainingRowsAdded = [math]::Max(0, $trainingRowsAfter - $trainingRowsBefore)
$fileActivityModelAvailable = Test-Path -LiteralPath (Join-Path $repoRoot "ml-python\models\file_activity_window_model.joblib")

Write-BenignBaselineReport `
    -EvaluationReportPath (Join-Path $logsDirectory "test_evaluation_report.json") `
    -OutputPath $reportPath `
    -TrainingRowsAdded $trainingRowsAdded `
    -FileActivityModelAvailable $fileActivityModelAvailable `
    -FileActivityModelNotes "Benign baseline remains a false-positive measurement. The file-activity ML model is trained separately from accumulated labeled windows and does not replace the safety heuristic in this version."

Write-Host ""
Write-Host "Benign baseline report written:"
Write-Host "  $reportPath"
Write-Host "Tip: run .\scripts\export_dashboard.ps1 to include the Benign Baseline Summary in dashboard.html."

$measurementContext.finished_at = (Get-Date).ToUniversalTime().ToString("o")
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8
