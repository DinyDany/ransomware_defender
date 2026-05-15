param(
    [bool]$ClearTrainingData = $false
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
$resolvedLogsDirectory = [System.IO.Path]::GetFullPath($logsDirectory).TrimEnd('\')

function Remove-LogFileIfExists {
    param([string]$RelativePath)

    $target = [System.IO.Path]::GetFullPath((Join-Path $logsDirectory $RelativePath))
    if (-not $target.StartsWith($resolvedLogsDirectory + "\", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove path outside logs directory: $target"
    }

    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Force
        Write-Host "Removed: $RelativePath"
    }
}

New-Item -ItemType Directory -Force -Path $logsDirectory | Out-Null

$filesToRemove = @(
    "events.jsonl",
    "alerts.jsonl",
    "alert_report.json",
    "response_actions.jsonl",
    "response_report.json",
    "file_activity_model_comparison_report.json",
    "detection_report.json",
    "test_evaluation_report.json",
    "benign_baseline_report.json",
    "controlled_termination_report.json",
    "controlled_worker_state.json",
    "dashboard.html",
    "current_measurement_context.json",
    "current_scenario_context.json",
    "test_evaluation_summary.md",
    "test_evaluation_summary.csv"
)

foreach ($relativePath in $filesToRemove) {
    Remove-LogFileIfExists $relativePath
}

$simulatorRunsDirectory = [System.IO.Path]::GetFullPath((Join-Path $logsDirectory "simulator_runs"))
if ($simulatorRunsDirectory.StartsWith($resolvedLogsDirectory + "\", [System.StringComparison]::OrdinalIgnoreCase) -and
    (Test-Path -LiteralPath $simulatorRunsDirectory)) {
    Get-ChildItem -LiteralPath $simulatorRunsDirectory -Filter "*.json" -File |
        Remove-Item -Force
    Write-Host "Removed simulator run JSON files."
}

if ($ClearTrainingData) {
    Remove-LogFileIfExists "training\file_activity_training_windows.csv"
} else {
    Write-Host "Training dataset preserved: logs\training\file_activity_training_windows.csv"
}

Write-Host "Measurement logs cleared. Archives under logs\runs, logs\thesis_exports, and logs\final_measurements were preserved."
