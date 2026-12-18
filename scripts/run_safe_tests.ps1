param(
    [bool]$ExportReports = $true,
    [bool]$CleanLogs = $false,
    [int]$DelayBetweenScenariosSeconds = 2,
    [int]$Repetitions = 1,
    [string]$MeasurementName,
    [string]$MeasurementType,
    [string]$MeasurementId
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "measurement_progress.ps1")
. (Join-Path $PSScriptRoot "measurement_test_directory.ps1")

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$targetDirectory = Get-MeasurementTestDirectory -Workspace $repoRoot
$logsDirectory = Join-Path $repoRoot "logs"
$runsDirectory = Join-Path $logsDirectory "runs"
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$agentAppsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"
$activeProfile = "DemoSafe"
if (Test-Path -LiteralPath $agentAppsettingsPath) {
    $agentSettings = Get-Content -LiteralPath $agentAppsettingsPath -Raw | ConvertFrom-Json
    if ($agentSettings.Profile) {
        $activeProfile = [string]$agentSettings.Profile
    }
}

$runTimestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$safeProfileName = $activeProfile -replace '[^A-Za-z0-9_.-]', '_'
$runId = if (-not [string]::IsNullOrWhiteSpace($MeasurementId)) {
    $MeasurementId
} else {
    "${runTimestamp}_${safeProfileName}"
}
$measurementNameEffective = if (-not [string]::IsNullOrWhiteSpace($MeasurementName)) { $MeasurementName } else { "DemoSafe safe test" }
$measurementTypeEffective = if (-not [string]::IsNullOrWhiteSpace($MeasurementType)) { $MeasurementType } else { "DemoSafe safe test" }
$runDirectory = Join-Path $runsDirectory $runId
$measurementContextPath = Join-Path $logsDirectory "current_measurement_context.json"
$scenarios = @(
    "benign-small",
    "benign-editor",
    "benign-backup",
    "suspicious-mass-write",
    "suspicious-rename",
    "controlled-real-encryption"
)

Write-Host "RansomwareDefense SafeSimulator automated run"
Write-Host "Active profile: $activeProfile"
Write-Host "Run archive: $runDirectory"
Write-Host "Target directory: $targetDirectory"
Write-Host "Safety notice: only SafeSimulator scenarios are executed; controlled-real-encryption uses real AES only on simulator-created test files with restore metadata. No malware, ransomware, persistence, privilege escalation, or general process termination is used."

if ($env:RANSOMWARE_DEFENSE_CONTROLLER_RUN -ne '1') {
    dotnet run --project $simulatorProject -- init-test-directory
    if ($LASTEXITCODE -ne 0) { throw "SafeSimulator init-test-directory failed." }
}

New-Item -ItemType Directory -Force -Path $logsDirectory | Out-Null
$measurementStartedAt = (Get-Date).ToUniversalTime().ToString("o")
$measurementContext = [ordered]@{
    measurement_name = $measurementNameEffective
    measurement_type = $measurementTypeEffective
    measurement_id = $runId
    active_profile = $activeProfile
    dry_run = $true
    started_at = $measurementStartedAt
    finished_at = $null
    scenario_group = "safe_tests"
}
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8
$runMetadata = Get-MeasurementMetadata `
    -TargetDirectory $targetDirectory `
    -SourceDirectory $logsDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $measurementNameEffective `
    -MeasurementType $measurementTypeEffective `
    -MeasurementId $runId `
    -ActiveProfile $activeProfile `
    -DryRun $true `
    -Repetitions $Repetitions `
    -RunSafeTests $true `
    -Notes "Created by run_safe_tests.ps1." `
    -CreateIfMissing

if ($CleanLogs) {
    Write-Host "Cleaning previous logs..."
    New-Item -ItemType Directory -Force -Path $logsDirectory | Out-Null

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
        "controlled_encryption_restore_report.json",
        "test_evaluation_summary.md",
        "test_evaluation_summary.csv"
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
New-Item -ItemType Directory -Force -Path $runDirectory | Out-Null

$scenarioNumber = 0
for ($iteration = 1; $iteration -le $Repetitions; $iteration++) {
    Write-Host ""
    Write-Host "Safe test iteration $iteration of $Repetitions"

    foreach ($scenario in $scenarios) {
        Write-Host ""
        Write-Host "Running scenario: $scenario"
        Set-MeasurementProgress measurement "$scenario · $iteration/$Repetitions. ismétlés" `
            -Current $scenarioNumber -Total ($scenarios.Count * $Repetitions) -Unit 'teszteset'
        dotnet run --project $simulatorProject -- $scenario

        if ($LASTEXITCODE -ne 0) {
            throw "SafeSimulator scenario failed: $scenario"
        }
        $scenarioNumber++
        Set-MeasurementProgress measurement "$scenario befejeződött" `
            -Current $scenarioNumber -Total ($scenarios.Count * $Repetitions) -Unit 'teszteset'

        if ($DelayBetweenScenariosSeconds -gt 0) {
            Start-Sleep -Seconds $DelayBetweenScenariosSeconds
        }
    }
}

if (-not $ExportReports) { return }
$measurementFinishedAt = (Get-Date).ToUniversalTime().ToString("o")
$measurementContext.finished_at = $measurementFinishedAt
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8
$metadata = Get-MeasurementMetadata `
    -TargetDirectory $targetDirectory `
    -SourceDirectory $logsDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $measurementNameEffective `
    -MeasurementType $measurementTypeEffective `
    -MeasurementId $runId `
    -ActiveProfile $activeProfile `
    -DryRun $true `
    -StartedAt $measurementStartedAt `
    -FinishedAt $measurementFinishedAt `
    -Repetitions $Repetitions `
    -RunSafeTests $true `
    -Notes "Created by run_safe_tests.ps1." `
    -CreateIfMissing

Write-Host ""
Write-Host "Exporting thesis summary into run archive..."
& (Join-Path $PSScriptRoot "export_test_report.ps1") -OutputDirectory $runDirectory

$filesToArchive = @(
    "detection_report.json",
    "test_evaluation_report.json",
    "alert_report.json",
    "response_report.json",
    "file_activity_model_comparison_report.json",
    "benign_baseline_report.json",
    "health_status.json",
    "controlled_encryption_restore_report.json",
    "controlled_termination_report.json",
    "controlled_encryption_prevention_report.json"
)

$measurementScope = Get-CurrentMeasurementScope -SourceDirectory $logsDirectory -LogsDirectory $logsDirectory -MeasurementId $runId
foreach ($relativePath in @("events.jsonl", "alerts.jsonl", "response_actions.jsonl")) {
    $sourcePath = Join-Path $logsDirectory $relativePath
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-ScopedJsonlFile `
            -SourcePath $sourcePath `
            -DestinationPath (Join-Path $runDirectory $relativePath) `
            -Scope $measurementScope | Out-Null
    } else {
        Write-Warning "Archive source not found: $sourcePath"
    }
}

foreach ($relativePath in $filesToArchive) {
    $sourcePath = Join-Path $logsDirectory $relativePath
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $runDirectory $relativePath) -Force
    } else {
        Write-Warning "Archive source not found: $sourcePath"
    }
}

$simulatorRunsSource = Join-Path $logsDirectory "simulator_runs"
$simulatorRunsDestination = Join-Path $runDirectory "simulator_runs"
if (Test-Path -LiteralPath $simulatorRunsSource) {
    New-Item -ItemType Directory -Force -Path $simulatorRunsDestination | Out-Null
    $scopedRunIds = @($metadata.scenario_run_ids | ForEach-Object { [string]$_ })
    Get-ChildItem -LiteralPath $simulatorRunsSource -Filter "*.json" -File |
        ForEach-Object {
            $run = Read-MeasurementJson $_.FullName
            $runIdFromFile = if ($run -and $run.run_id) { [string]$run.run_id } else { [System.IO.Path]::GetFileNameWithoutExtension($_.Name) }
            $belongsToMeasurement = ($scopedRunIds -contains $runIdFromFile) -or
                (Test-BelongsToMeasurementScope `
                    -Object $run `
                    -MeasurementId $runId `
                    -StartedAt $measurementStartedAt `
                    -FinishedAt $measurementFinishedAt `
                    -FileInfo $_ `
                    -TimestampProperties @("started_at", "timestamp", "created_at", "finished_at"))

            if ($belongsToMeasurement) {
                Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $simulatorRunsDestination $_.Name) -Force
            }
        }
}

$encryptionTestSource = Join-Path $logsDirectory "encryption_test"
$encryptionTestDestination = Join-Path $runDirectory "encryption_test"
if (Test-Path -LiteralPath $encryptionTestSource) {
    New-Item -ItemType Directory -Force -Path $encryptionTestDestination | Out-Null
    $scopedRunIds = @($metadata.scenario_run_ids | ForEach-Object { [string]$_ })
    Get-ChildItem -LiteralPath $encryptionTestSource -Filter "*.json" -File |
        ForEach-Object {
            $keyMetadata = Read-MeasurementJson $_.FullName
            $keyRunId = if ($keyMetadata -and $keyMetadata.run_id) { [string]$keyMetadata.run_id } else { "" }
            $belongsToMeasurement = ($scopedRunIds -contains $keyRunId) -or
                (Test-BelongsToMeasurementScope `
                    -Object $keyMetadata `
                    -MeasurementId $runId `
                    -StartedAt $measurementStartedAt `
                    -FinishedAt $measurementFinishedAt `
                    -FileInfo $_ `
                    -TimestampProperties @("created_at", "started_at", "timestamp"))

            if ($belongsToMeasurement) {
                Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $encryptionTestDestination $_.Name) -Force
            }
        }
}

$metadata = Get-MeasurementMetadata `
    -TargetDirectory $targetDirectory `
    -SourceDirectory $logsDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $measurementNameEffective `
    -MeasurementType $measurementTypeEffective `
    -MeasurementId $runId `
    -ActiveProfile $activeProfile `
    -DryRun $true `
    -StartedAt $measurementStartedAt `
    -FinishedAt $measurementFinishedAt `
    -Repetitions $Repetitions `
    -RunSafeTests $true `
    -Notes "Created by run_safe_tests.ps1." `
    -CreateIfMissing

$metadataPath = Join-Path $runDirectory "run_metadata.json"
$metadata | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $metadataPath -Encoding UTF8

Write-Host ""
Write-Host "Exporting dashboard into run archive..."
& (Join-Path $PSScriptRoot "export_dashboard.ps1") `
    -InputDirectory $runDirectory `
    -OutputFile (Join-Path $runDirectory "dashboard.html") `
    -MeasurementName $measurementNameEffective `
    -MeasurementType $measurementTypeEffective `
    -MeasurementId $runId

Write-Host ""
Write-Host "Safe test scenarios finished."
Write-Host "Reports and logs:"
Write-Host "  $($logsDirectory)\test_evaluation_report.json"
Write-Host "  $($logsDirectory)\detection_report.json"
Write-Host "  $($logsDirectory)\alerts.jsonl"
Write-Host "  $($logsDirectory)\alert_report.json"
Write-Host "  $($logsDirectory)\response_actions.jsonl"
Write-Host "  $($logsDirectory)\response_report.json"
Write-Host "  $($logsDirectory)\simulator_runs"
Write-Host "  $runDirectory\dashboard.html"
Write-Host ""
Write-Host "Run archive created:"
Write-Host "  $runDirectory"
Write-Host ""
Write-Host "Note: keep the C# agent running so it can update the evaluation reports after the scenarios complete."
