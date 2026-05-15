param(
    [int]$Repetitions = 10,
    [bool]$CleanTestDirectory = $true,
    [bool]$ClearTrainingData = $false,
    [int]$DelayBetweenScenariosSeconds = 2
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$targetDirectory = "C:\RansomwareDefenseTest"
$logsDirectory = Join-Path $repoRoot "logs"
$trainingDirectory = Join-Path $logsDirectory "training"
$trainingCsv = Join-Path $trainingDirectory "file_activity_training_windows.csv"
$summaryPath = Join-Path $trainingDirectory "training_data_collection_summary.json"
$measurementContextPath = Join-Path $logsDirectory "current_measurement_context.json"
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$appsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"

$benignScenarios = @(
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

$suspiciousScenarios = @(
    "suspicious-mass-write",
    "suspicious-rename",
    "controlled-real-encryption"
)

$allScenarios = @($benignScenarios + $suspiciousScenarios)

function Get-CsvDataRowCount {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return 0
    }

    return [math]::Max(0, @((Get-Content -LiteralPath $Path)).Count - 1)
}

$profile = "unknown"
if (Test-Path -LiteralPath $appsettingsPath) {
    try {
        $settings = Get-Content -LiteralPath $appsettingsPath -Raw | ConvertFrom-Json
        if ($settings.Profile) {
            $profile = [string]$settings.Profile
        }
    } catch {
        Write-Warning "Could not read appsettings profile."
    }
}

Write-Host "RansomwareDefense extended file-activity training data collection"
Write-Host "Active profile: $profile"
Write-Host "Target directory: $targetDirectory"
Write-Host "Repetitions: $Repetitions"
Write-Host "Training CSV: $trainingCsv"
Write-Host "Safety notice: only SafeSimulator scenarios are executed; controlled-real-encryption uses real AES only on simulator-created test files with restore metadata. No malware, ransomware, destructive operations on user files, or general process termination are used."

if (-not [string]::Equals($profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase)) {
    Write-Warning "Extended training data collection is intended for DemoSafe. The script will not change appsettings.json automatically."
}

if ($allScenarios -contains "controlled-termination-demo") {
    throw "Safety check failed: ControlledTerminationDemo must not be part of file-activity training data collection."
}

New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
New-Item -ItemType Directory -Force -Path $trainingDirectory | Out-Null
dotnet run --project $simulatorProject -- init-test-directory
if ($LASTEXITCODE -ne 0) {
    throw "SafeSimulator init-test-directory failed."
}

if ($ClearTrainingData -and (Test-Path -LiteralPath $trainingCsv)) {
    Write-Host "Clearing training CSV because -ClearTrainingData was requested."
    Remove-Item -LiteralPath $trainingCsv -Force
}

$rowsBefore = Get-CsvDataRowCount $trainingCsv
$measurementId = Get-Date -Format "yyyyMMdd_HHmmss"
$startedAt = (Get-Date).ToUniversalTime().ToString("o")
$measurementContext = [ordered]@{
    measurement_name = "Extended file activity training data collection"
    measurement_type = "File activity ML training/evaluation"
    measurement_id = $measurementId
    active_profile = $profile
    dry_run = $true
    started_at = $startedAt
    finished_at = $null
    scenario_group = "training_data_collection"
}
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8

$totalRuns = 0
$benignRuns = 0
$suspiciousRuns = 0

for ($iteration = 1; $iteration -le $Repetitions; $iteration++) {
    Write-Host ""
    Write-Host "Extended collection iteration $iteration of $Repetitions"

    foreach ($scenario in $allScenarios) {
        if ($CleanTestDirectory) {
            $simulatorDirectory = Join-Path $targetDirectory "SafeSimulator"
            if (Test-Path -LiteralPath $simulatorDirectory) {
                Remove-Item -LiteralPath $simulatorDirectory -Recurse -Force
            }
        }

        Write-Host "Running scenario: $scenario"
        dotnet run --project $simulatorProject -- $scenario
        if ($LASTEXITCODE -ne 0) {
            throw "SafeSimulator scenario failed: $scenario"
        }

        $totalRuns++
        if ($benignScenarios -contains $scenario) {
            $benignRuns++
        } elseif ($suspiciousScenarios -contains $scenario) {
            $suspiciousRuns++
        }

        if ($DelayBetweenScenariosSeconds -gt 0) {
            Start-Sleep -Seconds $DelayBetweenScenariosSeconds
        }
    }
}

$rowsAfter = Get-CsvDataRowCount $trainingCsv
$finishedAt = (Get-Date).ToUniversalTime().ToString("o")

$summary = [ordered]@{
    generated_at = $finishedAt
    repetitions = $Repetitions
    total_runs = $totalRuns
    benign_runs = $benignRuns
    suspicious_runs = $suspiciousRuns
    rows_before = $rowsBefore
    rows_after = $rowsAfter
    rows_added = [math]::Max(0, $rowsAfter - $rowsBefore)
    scenarios = @($allScenarios)
}

$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
$measurementContext.finished_at = $finishedAt
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8

Write-Host ""
Write-Host "Extended training data collection finished."
Write-Host "Rows before: $rowsBefore"
Write-Host "Rows after: $rowsAfter"
Write-Host "Rows added: $($summary.rows_added)"
Write-Host "Summary written:"
Write-Host "  $summaryPath"
