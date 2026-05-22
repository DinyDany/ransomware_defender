param(
    [string]$InputDirectory,
    [string]$OutputDirectory,
    [string]$MeasurementName,
    [string]$MeasurementType,
    [string]$MeasurementId,
    [switch]$CreateSeparateThesisExport,
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")
Initialize-ExportPerformance
$thesisExportStopwatch = [System.Diagnostics.Stopwatch]::StartNew()

function Get-LatestDirectory {
    param([string]$Root)

    if (-not (Test-Path -LiteralPath $Root)) {
        return $null
    }

    $latest = Get-ChildItem -LiteralPath $Root -Directory |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1

    if ($latest) {
        return $latest.FullName
    }

    return $null
}

function Test-MeasurementReportsExist {
    param([string]$Directory)

    $hasScenarioReport = (Test-Path -LiteralPath (Join-Path $Directory "test_evaluation_report.json")) -or
        (Test-Path -LiteralPath (Join-Path $Directory "benign_baseline_report.json"))
    $hasDetectionReport = Test-Path -LiteralPath (Join-Path $Directory "detection_report.json")
    $hasAlertReport = (Test-Path -LiteralPath (Join-Path $Directory "alert_report.json")) -or
        (Test-Path -LiteralPath (Join-Path $Directory "alerts.jsonl"))
    $hasResponseReport = (Test-Path -LiteralPath (Join-Path $Directory "response_report.json")) -or
        (Test-Path -LiteralPath (Join-Path $Directory "response_actions.jsonl"))
    $hasHealthReport = Test-Path -LiteralPath (Join-Path $Directory "health_status.json")

    return $hasScenarioReport -and $hasDetectionReport -and $hasAlertReport -and $hasResponseReport -and $hasHealthReport
}

function Test-CurrentMeasurementContextFresh {
    param([string]$LogsDirectory)

    $contextPath = Join-Path $LogsDirectory "current_measurement_context.json"
    if (-not (Test-Path -LiteralPath $contextPath)) {
        return $false
    }

    try {
        $context = Get-Content -LiteralPath $contextPath -Raw | ConvertFrom-Json
        $timestampText = if ($context.finished_at) { [string]$context.finished_at } else { [string]$context.started_at }
        if ([string]::IsNullOrWhiteSpace($timestampText)) {
            return $false
        }

        $timestamp = [DateTimeOffset]::Parse($timestampText).ToUniversalTime()
        $ageHours = ((Get-Date).ToUniversalTime() - $timestamp.UtcDateTime).TotalHours
        return $ageHours -le 24 -and (Test-MeasurementReportsExist $LogsDirectory)
    } catch {
        return $false
    }
}

function Get-FinalMeasurementProfileScore {
    param([string]$Directory)

    $score = 0
    foreach ($fileName in @(
        "profile_measurement_metadata.json",
        "dashboard.html",
        "test_evaluation_report.json",
        "benign_baseline_report.json",
        "detection_report.json",
        "alert_report.json",
        "response_report.json",
        "health_status.json"
    )) {
        if (Test-Path -LiteralPath (Join-Path $Directory $fileName)) {
            $score++
        }
    }

    return $score
}

function Get-LatestCompleteFinalMeasurementProfileDirectory {
    param([string]$LogsDirectory)

    $finalRoot = Join-Path $LogsDirectory "final_measurements"
    if (-not (Test-Path -LiteralPath $finalRoot)) {
        return $null
    }

    $candidates = Get-ChildItem -LiteralPath $finalRoot -Directory |
        ForEach-Object {
            Get-ChildItem -LiteralPath $_.FullName -Directory
        } |
        ForEach-Object {
            $score = Get-FinalMeasurementProfileScore $_.FullName
            $hasMetadata = Test-Path -LiteralPath (Join-Path $_.FullName "profile_measurement_metadata.json")
            $hasMeaningfulReport = (Test-Path -LiteralPath (Join-Path $_.FullName "dashboard.html")) -or
                (Test-Path -LiteralPath (Join-Path $_.FullName "test_evaluation_report.json")) -or
                (Test-Path -LiteralPath (Join-Path $_.FullName "benign_baseline_report.json"))
            [pscustomobject]@{
                FullName = $_.FullName
                LastWriteTimeUtc = $_.LastWriteTimeUtc
                Score = $score
                IsUsable = $hasMetadata -and $hasMeaningfulReport -and $score -ge 3
            }
        } |
        Where-Object { $_.IsUsable } |
        Sort-Object Score, LastWriteTimeUtc -Descending

    $selected = @($candidates | Select-Object -First 1)
    if ($selected.Count -gt 0) {
        return $selected[0].FullName
    }

    return $null
}

function Resolve-MeasurementSourceDirectory {
    param(
        [string]$InputDirectory,
        [string]$RepoRoot,
        [string]$LogsDirectory
    )

    if (-not [string]::IsNullOrWhiteSpace($InputDirectory)) {
        if ([System.IO.Path]::IsPathRooted($InputDirectory)) {
            return [System.IO.Path]::GetFullPath($InputDirectory)
        }

        return [System.IO.Path]::GetFullPath((Join-Path $RepoRoot $InputDirectory))
    }

    if (Test-CurrentMeasurementContextFresh $LogsDirectory) {
        return $LogsDirectory
    }

    if (Test-MeasurementReportsExist $LogsDirectory) {
        return $LogsDirectory
    }

    $finalProfile = Get-LatestCompleteFinalMeasurementProfileDirectory $LogsDirectory
    if ($finalProfile) {
        return $finalProfile
    }

    return $LogsDirectory
}

$sourceDirectory = Resolve-MeasurementSourceDirectory `
    -InputDirectory $InputDirectory `
    -RepoRoot $repoRoot `
    -LogsDirectory $logsDirectory
if (-not $Quiet) {
    Write-Host "Using input directory: $sourceDirectory"
}

$runMetadata = Get-MeasurementMetadata `
    -SourceDirectory $sourceDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $MeasurementName `
    -MeasurementType $MeasurementType `
    -MeasurementId $MeasurementId `
    -CreateIfMissing
$MeasurementName = [string]$runMetadata.measurement_name
$MeasurementType = [string]$runMetadata.measurement_type
$MeasurementId = [string]$runMetadata.measurement_id
$isControlledEncryptionPreventionExport = ([string]$MeasurementType).IndexOf("Controlled encryption prevention", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
    ($runMetadata -and (Get-ObjectValue $runMetadata "run_controlled_encryption_prevention") -eq $true)
$measurementScope = Get-CurrentMeasurementScope -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -MeasurementId $MeasurementId
$expectedReports = @(Get-ExpectedReportNames -MeasurementType $MeasurementType)

$resolvedLogsDirectory = (Resolve-Path -LiteralPath $logsDirectory).Path
$resolvedSourceDirectory = if (Test-Path -LiteralPath $sourceDirectory) {
    (Resolve-Path -LiteralPath $sourceDirectory).Path
} else {
    [System.IO.Path]::GetFullPath($sourceDirectory)
}
$isLogsRootInput = [string]::Equals(
    $resolvedLogsDirectory.TrimEnd('\'),
    $resolvedSourceDirectory.TrimEnd('\'),
    [StringComparison]::OrdinalIgnoreCase)
$isRunArchiveInput = $resolvedSourceDirectory.StartsWith(
    (Join-Path $resolvedLogsDirectory "runs").TrimEnd('\') + "\",
    [StringComparison]::OrdinalIgnoreCase)

$exportDirectory = if (-not [string]::IsNullOrWhiteSpace($OutputDirectory)) {
    if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $OutputDirectory
    } else {
        Join-Path $repoRoot $OutputDirectory
    }
} elseif ($CreateSeparateThesisExport) {
    Join-Path (Join-Path $logsDirectory "thesis_exports") $MeasurementId
} else {
    $sourceDirectory
}

function Read-OptionalJson {
    param(
        [string]$Directory,
        [string]$FileName
    )

    $path = Join-Path $Directory $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    } catch {
        Write-Warning "Invalid JSON report skipped: $path"
        return $null
    }
}

function Format-Value {
    param($Value)

    if ($null -eq $Value) {
        return "n/a"
    }

    return [string]$Value
}

function Write-ThesisExportPerformanceReport {
    param(
        [string]$SourceDirectory,
        [string]$ExportDirectory,
        [string]$MeasurementId,
        [double]$ThesisExportDurationSeconds
    )

    $performancePath = Join-Path $SourceDirectory "export_performance_report.json"
    $existing = Read-OptionalJsonPath $performancePath
    $dashboardDuration = if ($existing -and $null -ne $existing.dashboard_export_duration_seconds) {
        [double]$existing.dashboard_export_duration_seconds
    } else {
        0
    }
    $totalDuration = [math]::Round($dashboardDuration + $ThesisExportDurationSeconds, 3)

    $report = [ordered]@{
        measurement_id = $MeasurementId
        dashboard_export_duration_seconds = [math]::Round($dashboardDuration, 3)
        thesis_export_duration_seconds = [math]::Round($ThesisExportDurationSeconds, 3)
        total_final_export_duration_seconds = [math]::Round($totalDuration, 3)
        thesis_input_directory = $SourceDirectory
        export_root_reports = if ($existing -and $null -ne $existing.export_root_reports) { [bool]$existing.export_root_reports } else { $false }
        duplicated_export_skipped = if ($existing -and $null -ne $existing.duplicated_export_skipped) { [bool]$existing.duplicated_export_skipped } else { $true }
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
    }

    if (Test-Path -LiteralPath $SourceDirectory) {
        $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $performancePath -Encoding UTF8
    }

    if (Test-Path -LiteralPath $ExportDirectory) {
        $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ExportDirectory "export_performance_report.json") -Encoding UTF8
    }
}

function Read-OptionalJsonPath {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

function Test-JsonReportCanBeCopied {
    param([string]$Path, [string]$FileName)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $false
    }

    if (-not [string]::Equals([System.IO.Path]::GetExtension($FileName), ".json", [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    $report = Read-OptionalJsonPath $Path
    if (-not $report) {
        return $true
    }

    $reportMeasurementId = Get-ObjectValue $report "measurement_id"
    if ([string]::IsNullOrWhiteSpace([string]$reportMeasurementId)) {
        return $true
    }

    if (Test-MeasurementIdMatches -Report $report -MeasurementId $MeasurementId) {
        return $true
    }

    Write-Warning "Skipping stale report: $FileName, measurement_id mismatch."
    return $false
}

function Copy-ReportFileIfDifferent {
    param(
        [string]$SourcePath,
        [string]$DestinationPath
    )

    if (-not (Test-Path -LiteralPath $SourcePath)) {
        return
    }

    $sourceFullPath = [System.IO.Path]::GetFullPath($SourcePath)
    $destinationFullPath = [System.IO.Path]::GetFullPath($DestinationPath)
    if ([string]::Equals($sourceFullPath, $destinationFullPath, [System.StringComparison]::OrdinalIgnoreCase)) {
        return
    }

    Copy-Item -LiteralPath $SourcePath -Destination $DestinationPath -Force
}

function Write-ControlledEncryptionPreventionSummaries {
    param($PreventionReport)

    if (-not $PreventionReport) {
        return
    }

    $summary = New-Object System.Collections.Generic.List[string]
    $summary.Add("# Controlled Encryption Prevention Summary")
    $summary.Add("")
    $summary.Add("- Measurement ID: $MeasurementId")
    $summary.Add("- Prevention successful: $(Format-Value $PreventionReport.prevention_successful)")
    $summary.Add("- Files planned: $(Format-Value $PreventionReport.files_planned)")
    $summary.Add("- Files encrypted before first block: $(Format-Value $PreventionReport.files_encrypted_before_first_block)")
    $summary.Add("- Files encrypted before termination: $(Format-Value $PreventionReport.files_encrypted_before_termination)")
    $summary.Add("- Files restored: $(Format-Value $PreventionReport.files_restored)")
    $summary.Add("- Restore successful: $(Format-Value $PreventionReport.restore_successful)")
    $summary.Add("- Controlled termination successful: $(Format-Value $PreventionReport.controlled_termination_successful)")
    $summary.Add("- Prevention target met: $(Format-Value $PreventionReport.prevention_target_met)")
    $summary | Set-Content -LiteralPath (Join-Path $exportDirectory "controlled_encryption_prevention_summary.md") -Encoding UTF8

    $compat = New-Object System.Collections.Generic.List[string]
    $compat.Add("# Test Evaluation Summary")
    $compat.Add("")
    $compat.Add("This measurement did not run the standard safe test suite.")
    $compat.Add("Measurement type: Controlled encryption prevention")
    $compat.Add("See controlled_encryption_prevention_report.json and thesis_measurement_summary.md.")
    $compat | Set-Content -LiteralPath (Join-Path $exportDirectory "test_evaluation_summary.md") -Encoding UTF8
}

New-Item -ItemType Directory -Force -Path $exportDirectory | Out-Null
$controlledEncryptionPreventionForCopy = Read-OptionalJsonPath (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json")
if ($controlledEncryptionPreventionForCopy) {
    $isControlledEncryptionPreventionExport = $true
}

$filesToCopy = @(
    "dashboard.html",
    "health_status.json",
    "test_evaluation_report.json",
    "detection_report.json",
    "alert_report.json",
    "response_report.json",
    "silrad_ml_decision_report.json",
    "silrad_process_window_report.json",
    "sysmon_event_coverage_report.json",
    "sysmon_silrad_readiness_report.json",
    "sysmon_silrad_readiness_summary.md",
    "safe_worker_silrad_feature_gap_report.json",
    "safe_worker_silrad_feature_gap_summary.md",
    "file_activity_model_comparison_report.json"
)
if (-not $isControlledEncryptionPreventionExport) {
    $filesToCopy += @("test_evaluation_summary.md", "test_evaluation_summary.csv")
}

$missingFiles = [System.Collections.Generic.List[string]]::new()
foreach ($fileName in $filesToCopy) {
    $sourcePath = Join-Path $sourceDirectory $fileName
    if (-not (Test-Path -LiteralPath $sourcePath)) {
        if ($expectedReports -contains $fileName) {
            $missingFiles.Add($fileName)
            Write-Warning "Missing report file: $sourcePath"
        }
        continue
    }

    if (Test-JsonReportCanBeCopied -Path $sourcePath -FileName $fileName) {
        Copy-ReportFileIfDifferent -SourcePath $sourcePath -DestinationPath (Join-Path $exportDirectory $fileName)
    }
}

if ($isControlledEncryptionPreventionExport -and $controlledEncryptionPreventionForCopy) {
    Write-ControlledEncryptionPreventionSummaries -PreventionReport $controlledEncryptionPreventionForCopy
}

$metadataPath = Join-Path $sourceDirectory "run_metadata.json"
if (Test-Path -LiteralPath $metadataPath) {
    Copy-ReportFileIfDifferent -SourcePath $metadataPath -DestinationPath (Join-Path $exportDirectory "run_metadata.json")
} elseif ($isRunArchiveInput) {
    $missingFiles.Add("run_metadata.json")
    Write-Warning "Missing report file: $metadataPath"
} elseif ($isLogsRootInput) {
    Write-Host "Info: run_metadata.json was auto-created for the logs root."
} else {
    Write-Host "Info: run_metadata.json was auto-created for this measurement source."
}

foreach ($optionalContextFile in @("current_measurement_context.json", "profile_measurement_metadata.json")) {
    $optionalPath = Join-Path $sourceDirectory $optionalContextFile
    if (Test-JsonReportCanBeCopied -Path $optionalPath -FileName $optionalContextFile) {
        Copy-ReportFileIfDifferent -SourcePath $optionalPath -DestinationPath (Join-Path $exportDirectory $optionalContextFile)
    }
}

$health = Read-OptionalJson -Directory $sourceDirectory -FileName "health_status.json"
$testReport = Read-OptionalJson -Directory $sourceDirectory -FileName "test_evaluation_report.json"
$benignBaseline = Read-OptionalJson -Directory $sourceDirectory -FileName "benign_baseline_report.json"
$detection = Read-OptionalJson -Directory $sourceDirectory -FileName "detection_report.json"
$alert = Read-OptionalJson -Directory $sourceDirectory -FileName "alert_report.json"
$response = Read-OptionalJson -Directory $sourceDirectory -FileName "response_report.json"
$silradDecisionReport = Read-OptionalJson -Directory $sourceDirectory -FileName "silrad_ml_decision_report.json"
$silradProcessWindowReport = Read-OptionalJson -Directory $sourceDirectory -FileName "silrad_process_window_report.json"
$advancedRansomwareLikeReport = Read-OptionalJson -Directory $sourceDirectory -FileName "advanced_ransomware_like_report.json"
$isolatedLabEnforcementReport = Read-OptionalJson -Directory $sourceDirectory -FileName "isolated_lab_enforcement_report.json"
$sysmonCoverageReport = Read-OptionalJson -Directory $sourceDirectory -FileName "sysmon_event_coverage_report.json"
$sysmonReadinessReport = Read-OptionalJson -Directory $sourceDirectory -FileName "sysmon_silrad_readiness_report.json"
$safeWorkerFeatureGapReport = Read-OptionalJson -Directory $sourceDirectory -FileName "safe_worker_silrad_feature_gap_report.json"
$silradVerificationReport = Read-OptionalJson -Directory $sourceDirectory -FileName "silrad_model_verification_report.json"
if (-not $silradVerificationReport) {
    $silradVerificationReport = Read-OptionalJson -Directory (Join-Path $logsDirectory "silrad_verification") -FileName "silrad_model_verification_report.json"
}
$fileActivityComparison = Read-OptionalJson -Directory $sourceDirectory -FileName "file_activity_model_comparison_report.json"
$controlledTermination = Read-OptionalJson -Directory $sourceDirectory -FileName "controlled_termination_report.json"
$metadata = Read-OptionalJson -Directory $sourceDirectory -FileName "run_metadata.json"
$profileMetadata = Read-OptionalJson -Directory $sourceDirectory -FileName "profile_measurement_metadata.json"
$measurementContext = Read-OptionalJson -Directory $sourceDirectory -FileName "current_measurement_context.json"
if (-not $measurementContext -and -not $isRunArchiveInput) {
    $measurementContext = Read-OptionalJson -Directory $logsDirectory -FileName "current_measurement_context.json"
}
$testReport = Set-TestReportMeasurementScope `
    -TestReport $testReport `
    -RunMetadata $runMetadata `
    -MeasurementId $MeasurementId `
    -StartedAt $runMetadata.started_at `
    -FinishedAt $runMetadata.finished_at `
    -SourceDirectory $sourceDirectory `
    -LogsDirectory $logsDirectory
$detection = Get-ScopedDetectionReport -DetectionReport $detection -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -Scope $measurementScope
$alert = Get-ScopedAlertReport -AlertReport $alert -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -Scope $measurementScope
$response = Get-ScopedResponseReport -ResponseReport $response -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -Scope $measurementScope
if (-not $silradDecisionReport -and -not $isRunArchiveInput) {
    $silradDecisionReport = Read-OptionalJson -Directory $logsDirectory -FileName "silrad_ml_decision_report.json"
}
if (-not $silradProcessWindowReport -and -not $isRunArchiveInput) {
    $silradProcessWindowReport = Read-OptionalJson -Directory $logsDirectory -FileName "silrad_process_window_report.json"
}
if (-not $advancedRansomwareLikeReport -and -not $isRunArchiveInput) {
    $advancedRansomwareLikeReport = Read-OptionalJson -Directory $logsDirectory -FileName "advanced_ransomware_like_report.json"
}
if (-not $isolatedLabEnforcementReport -and -not $isRunArchiveInput) {
    $isolatedLabEnforcementReport = Read-OptionalJson -Directory $logsDirectory -FileName "isolated_lab_enforcement_report.json"
}
if (-not $sysmonCoverageReport -and -not $isRunArchiveInput) {
    $sysmonCoverageReport = Read-OptionalJson -Directory $logsDirectory -FileName "sysmon_event_coverage_report.json"
}
if (-not $sysmonReadinessReport -and -not $isRunArchiveInput) {
    $sysmonReadinessReport = Read-OptionalJson -Directory $logsDirectory -FileName "sysmon_silrad_readiness_report.json"
}
if (-not $sysmonReadinessReport) {
    $sysmonReadinessReport = Read-OptionalJson -Directory (Join-Path $logsDirectory "sysmon_readiness") -FileName "sysmon_silrad_readiness_report.json"
}
if (-not $safeWorkerFeatureGapReport -and -not $isRunArchiveInput) {
    $safeWorkerFeatureGapReport = Read-OptionalJson -Directory $logsDirectory -FileName "safe_worker_silrad_feature_gap_report.json"
}
$testReport = Update-TestReportAggregateScenarioFields `
    -TestReport $testReport `
    -SilradProcessWindowReport $silradProcessWindowReport `
    -AdvancedRansomwareLikeReport $advancedRansomwareLikeReport `
    -IsolatedLabEnforcementReport $isolatedLabEnforcementReport `
    -ControlledEncryptionPreventionReport $controlledEncryptionPrevention
$fileActivityComparison = Get-ScopedFileActivityComparisonReport `
    -ComparisonReport $fileActivityComparison `
    -SourceDirectory $sourceDirectory `
    -LogsDirectory $logsDirectory `
    -Scope $measurementScope
$benignBaseline = Get-CurrentMeasurementReportOrNull `
    -Report $benignBaseline `
    -Scope $measurementScope `
    -MeasurementTypeMatch "Benign baseline"
$controlledTermination = Get-CurrentMeasurementReportOrNull `
    -Report $controlledTermination `
    -Scope $measurementScope `
    -MeasurementTypeMatch "Controlled termination"
$fileActivityMetrics = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_metrics.json")
if (-not $fileActivityMetrics) {
    $fileActivityMetrics = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\reports\file_activity_model_metrics.json")
}
$fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_evaluation.json")
if (-not $fileActivityEvaluation) {
    $fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\reports\file_activity_model_evaluation.json")
}
$fileActivityHoldout = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_holdout_report.json")
if (-not $fileActivityHoldout -and -not $isRunArchiveInput) {
    $fileActivityHoldout = Read-OptionalJsonPath (Join-Path $logsDirectory "file_activity_model_holdout_report.json")
}

$controlledTerminationPath = Join-Path $sourceDirectory "controlled_termination_report.json"
if (Test-Path -LiteralPath $controlledTerminationPath) {
    Copy-ReportFileIfDifferent -SourcePath $controlledTerminationPath -DestinationPath (Join-Path $exportDirectory "controlled_termination_report.json")
}
$benignBaselinePath = Join-Path $sourceDirectory "benign_baseline_report.json"
if (Test-Path -LiteralPath $benignBaselinePath) {
    Copy-ReportFileIfDifferent -SourcePath $benignBaselinePath -DestinationPath (Join-Path $exportDirectory "benign_baseline_report.json")
}
foreach ($fileActivityReport in @(
    "ml-python\reports\file_activity_model_metrics.json",
    "ml-python\reports\file_activity_model_evaluation.json",
    "ml-python\reports\file_activity_threshold_evaluation.csv",
    "ml-python\models\file_activity_model_metadata.json",
    "logs\file_activity_model_holdout_report.json",
    "logs\training\file_activity_training_windows.csv",
    "logs\controlled_encryption_restore_report.json"
)) {
    if ($isRunArchiveInput -and $fileActivityReport.StartsWith("logs\", [System.StringComparison]::OrdinalIgnoreCase)) {
        continue
    }

    $sourcePath = Join-Path $repoRoot $fileActivityReport
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-ReportFileIfDifferent -SourcePath $sourcePath -DestinationPath (Join-Path $exportDirectory (Split-Path -Leaf $sourcePath))
    }
}
foreach ($controlledEncryptionReport in @(
    "controlled_encryption_restore_report.json",
    "controlled_encryption_prevention_report.json",
    "advanced_ransomware_like_report.json"
)) {
    $sourcePath = Join-Path $sourceDirectory $controlledEncryptionReport
    if (-not (Test-Path -LiteralPath $sourcePath) -and -not $isRunArchiveInput) {
        $sourcePath = Join-Path $logsDirectory $controlledEncryptionReport
    }
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-ReportFileIfDifferent -SourcePath $sourcePath -DestinationPath (Join-Path $exportDirectory $controlledEncryptionReport)
    }
}

$activeProfile = if ($runMetadata -and $runMetadata.active_profile) {
    $runMetadata.active_profile
} elseif ($profileMetadata -and $profileMetadata.active_profile) {
    $profileMetadata.active_profile
} elseif ($measurementContext -and $measurementContext.active_profile) {
    $measurementContext.active_profile
} elseif ($health -and $health.active_profile) {
    $health.active_profile
} elseif ($detection -and $detection.active_profile) {
    $detection.active_profile
} elseif ($metadata -and $metadata.active_profile) {
    $metadata.active_profile
} else {
    "unknown"
}

$dryRun = if ($runMetadata -and $null -ne $runMetadata.dry_run) {
    $runMetadata.dry_run
} elseif ($profileMetadata -and $null -ne $profileMetadata.dry_run) {
    $profileMetadata.dry_run
} elseif ($measurementContext -and $null -ne $measurementContext.dry_run) {
    $measurementContext.dry_run
} elseif ($health -and $null -ne $health.dry_run) {
    $health.dry_run
} elseif ($metadata -and $null -ne $metadata.dry_run) {
    $metadata.dry_run
} else {
    "unknown"
}

$controlledEncryptionRuns = @()
$simulatorRunDirectory = Join-Path $sourceDirectory "simulator_runs"
if (-not (Test-Path -LiteralPath $simulatorRunDirectory)) {
    $simulatorRunDirectory = Join-Path $logsDirectory "simulator_runs"
}
if (Test-Path -LiteralPath $simulatorRunDirectory) {
    $controlledEncryptionRuns = @(Get-ChildItem -LiteralPath $simulatorRunDirectory -Filter "*controlled-real-encryption*.json" -File |
        ForEach-Object {
            $run = Read-OptionalJsonPath $_.FullName
            [pscustomobject]@{
                Run = $run
                File = $_
            }
        } |
        Where-Object {
            $_.Run -and
                $_.Run.scenario -eq "controlled-real-encryption" -and
                (Test-BelongsToMeasurementScope `
                    -Object $_.Run `
                    -MeasurementId $MeasurementId `
                    -StartedAt $runMetadata.started_at `
                    -FinishedAt $runMetadata.finished_at `
                    -FileInfo $_.File `
                    -TimestampProperties @("started_at", "timestamp", "created_at", "finished_at"))
        } |
        ForEach-Object { $_.Run } |
        Sort-Object started_at -Descending)
}
$controlledEncryptionPrevention = Read-OptionalJsonPath (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json")
if (-not $controlledEncryptionPrevention -and -not $isRunArchiveInput) {
    $controlledEncryptionPrevention = Read-OptionalJsonPath (Join-Path $logsDirectory "controlled_encryption_prevention_report.json")
}
$measurementStatus = if ($runMetadata -and $runMetadata.status) { [string]$runMetadata.status } else { "unknown" }
$measurementCreatedAt = if ($runMetadata -and $runMetadata.created_at) { Format-HumanLocalDateTime $runMetadata.created_at } else { "unknown" }
$measurementStartedAt = if ($runMetadata -and $runMetadata.started_at) { Format-HumanLocalDateTime $runMetadata.started_at } else { "unknown" }
$measurementFinishedAt = if ($runMetadata -and $runMetadata.finished_at) { Format-HumanLocalDateTime $runMetadata.finished_at } else { "unknown" }
$measurementDuration = if ($runMetadata -and $null -ne $runMetadata.duration_seconds) { "$($runMetadata.duration_seconds)s" } else { "unknown" }

$isControlledTerminationDemo = [string]::Equals(
    [string]$activeProfile,
    "ControlledTerminationDemo",
    [System.StringComparison]::OrdinalIgnoreCase)
$controlledTerminationSuccessful = $controlledTermination -and $controlledTermination.controlled_termination_successful
$containsControlledTerminationData = [bool]($controlledTermination -or ($response -and $null -ne $response.successful_test_terminations -and [int]$response.successful_test_terminations -gt 0) -or ($response -and $null -ne $response.real_actions -and [int]$response.real_actions -gt 0))
$mixedDataWarning = [string]::Equals([string]$activeProfile, "DemoSafe", [System.StringComparison]::OrdinalIgnoreCase) -and $containsControlledTerminationData
$isControlledEncryptionPreventionMeasurement = ([string]$MeasurementType).IndexOf("prevention", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
    ($runMetadata -and (Get-ObjectValue $runMetadata "run_controlled_encryption_prevention") -eq $true) -or
    $null -ne $controlledEncryptionPrevention
$controlledEncryptionTerminationSuccessful = $controlledEncryptionPrevention -and $controlledEncryptionPrevention.controlled_termination_successful
$responseRealActions = if ($response -and $null -ne $response.real_actions) { [int]$response.real_actions } else { 0 }
$isAdvancedIsolatedMeasurement = $advancedRansomwareLikeReport -and
    $runMetadata -and
    $runMetadata.run_safe_tests -eq $false -and
    [int](Get-ObjectValue $runMetadata "scenario_run_count") -eq 1

$evaluationText = if ($isControlledEncryptionPreventionMeasurement -and $controlledEncryptionPrevention -and $controlledEncryptionPrevention.prevention_successful) {
    $planned = Format-Value $controlledEncryptionPrevention.files_planned
    $encryptedBeforeTermination = Format-Value $controlledEncryptionPrevention.files_encrypted_before_termination
    $filesRestored = Format-Value $controlledEncryptionPrevention.files_restored
    $restoreText = if ($controlledEncryptionPrevention.restore_successful) { "sikeresen" } else { "nem teljes sikerrel" }
    "A meres soran a rendszer kontrollalt kornyezetben felismerte a valodi AES titkositasi tesztmunkaterhelest, es a biztonsagi feltetelek teljesulese utan leallitotta a sajat RansomwareDefense.SafeWorker tesztfolyamatot. A $planned tervezett fajlbol $encryptedBeforeTermination titkositasa tortent meg a leallitasig, majd a restore folyamat $filesRestored fajlt $restoreText visszaallitott. Altalanos folyamatleallitas nem tortent."
} elseif ($isControlledTerminationDemo -and $controlledTerminationSuccessful) {
    "A meresi eredmenyek alapjan a prototipus ControlledTerminationDemo modban sikeresen felismerte a gyanus fajlaktivitast, block dontest hozott, majd kizarolag az engedelyezett RansomwareDefense.SafeWorker tesztfolyamatot allitotta le. Valodi zsarolovirus nem futott, fajltitkosito vagy rombolo muvelet nem tortent. A meres celja a kontrollalt beavatkozasi mechanizmus biztonsagos demonstralasa volt."
} elseif ($isControlledTerminationDemo -and -not $controlledTerminationSuccessful) {
    "A ControlledTerminationDemo meres soran a rendszer gyanus viselkedest eszlelt, de a SafeWorker kontrollalt leallitasa nem volt sikeres. Tovabbi vizsgalat szukseges."
} elseif ($isAdvancedIsolatedMeasurement) {
    "Ez izolalt advanced ransomware-like meres volt, benign baseline nelkul. A riport ezert az advanced workload visszaallithatosagat, a process/window aggregate block dontest es a kontrollalt SafeWorker leallitast ertekeli; joindulatu baseline kovetkeztetest ebbol a meresbol nem vonunk le."
} elseif ($testReport -and [int]$testReport.failed_scenarios -eq 0 -and [int](Get-ObjectValue $testReport "partial_scenarios") -eq 0) {
    if ($mixedDataWarning) {
        "A meresi csomag kevert adatokat tartalmazhat, mert DemoSafe profil mellett kontrollalt leallitasi eredmenyek is szerepelnek. Szakdolgozati felhasznalashoz kulon DemoSafe es ControlledTerminationDemo export javasolt."
    } else {
        "A meresi eredmenyek alapjan a prototipus a vizsgalt biztonsagos tesztforgatokonyvekben megfeleloen mukodott. A joindulatu muveletek nem eredmenyeztek blokkolast, mig a gyanus tomeges fajlmuveletek figyelmeztetest vagy blokkolasi dontest valtottak ki. A rendszer DryRun modban futott, ezert valodi folyamatleallitas nem tortent."
    }
} elseif ($testReport -and [int](Get-ObjectValue $testReport "partial_scenarios") -gt 0) {
    "A meresi eredmenyek reszleges sikert is tartalmaznak: legalabb egy gyanus tesztforgatokonyvnel tortent detektalas, de a dontesi ablakok tul nagy resze allow eredmenyt kapott."
} elseif ($testReport) {
    "A meresi eredmenyek alapjan tovabbi finomhangolas szukseges, mivel egy vagy tobb tesztforgatokonyv nem a vart eredmenyt adta."
} else {
    "A tesztforgatokonyv riport hianyzik, ezert automatikus pass/fail ertekeles nem keszitheto."
}

$summary = [System.Collections.Generic.List[string]]::new()
$summary.Add("# Szakdolgozati meresi osszefoglalo")
$summary.Add("")
$summary.Add("## Meresi kornyezet")
$summary.Add("")
$summary.Add("- Export ideje: $(Format-HumanLocalDateTime (Get-Date).ToUniversalTime())")
$summary.Add("- Forras konyvtar: $sourceDirectory")
$summary.Add("- Export konyvtar: $exportDirectory")
$summary.Add("")
$measurementIdentifiersHeading = "## M$([char]0x00E9)r$([char]0x00E9)si azonos$([char]0x00ED)t$([char]0x00F3)k"
$summary.Add($measurementIdentifiersHeading)
$summary.Add("")
$summary.Add("- Measurement ID: $MeasurementId")
$summary.Add("- Measurement name: $MeasurementName")
$summary.Add("- Measurement type: $MeasurementType")
$summary.Add("- Measurement status: $measurementStatus")
$summary.Add("- Created at: $measurementCreatedAt")
$summary.Add("- Started at: $measurementStartedAt")
$summary.Add("- Finished at: $measurementFinishedAt")
$summary.Add("- Duration: $measurementDuration")
$summary.Add("- Active profile: $(Format-Value $activeProfile)")
$summary.Add("- DryRun: $(Format-Value $dryRun)")
$summary.Add("- Source directory: $sourceDirectory")
$summary.Add("- Export directory: $exportDirectory")
$summary.Add("- Scenario runs: $(Format-Value $runMetadata.scenario_run_count)")
$summary.Add("- Scenario run IDs: $(if ($runMetadata.scenario_run_ids -and @($runMetadata.scenario_run_ids).Count -gt 0) { (@($runMetadata.scenario_run_ids) -join ', ') } else { 'unknown' })")
$summary.Add("")
$summary.Add("## Aktiv profil")
$summary.Add("")
$summary.Add("- Aktiv profil: $(Format-Value $activeProfile)")
$summary.Add("")
$summary.Add("## DryRun allapot")
$summary.Add("")
$summary.Add("- DryRun: $(Format-Value $dryRun)")
if ($isControlledTerminationDemo -and $controlledTermination -and $controlledTermination.controlled_termination_successful) {
    $summary.Add("- Valodi folyamatleallitas: kizarolag a SafeWorker tesztfolyamat kontrollalt leallitasa tortent")
} elseif ([string]::Equals([string]$activeProfile, "ControlledEncryptionDemo", [System.StringComparison]::OrdinalIgnoreCase) -and ($responseRealActions -gt 0 -or $controlledEncryptionTerminationSuccessful)) {
    $summary.Add("- Valodi folyamatleallitas: kizarolag a RansomwareDefense.SafeWorker kontrollalt tesztfolyamat leallitasa tortent.")
} elseif ([string]::Equals([string]$activeProfile, "DemoSafe", [System.StringComparison]::OrdinalIgnoreCase)) {
    $summary.Add("- Valodi folyamatleallitas: nem tortent, a rendszer DryRun modban futott.")
} else {
    $summary.Add("- Valodi folyamatleallitas: nem tortent")
}
$summary.Add("")
if ($mixedDataWarning) {
    $summary.Add("## Meresi adatkeveredes figyelmeztetes")
    $summary.Add("")
    $summary.Add("A meresi csomag kevert adatokat tartalmazhat, mert DemoSafe profil mellett kontrollalt leallitasi eredmenyek is szerepelnek. Szakdolgozati felhasznalashoz kulon DemoSafe es ControlledTerminationDemo export javasolt.")
    $summary.Add("")
}
$summary.Add("## Health check osszefoglalo")
$summary.Add("")
if ($health) {
    $summary.Add("- Overall status: $(Format-Value $health.overall_status)")
    $summary.Add("- Health timestamp: $(Format-HumanLocalDateTime $health.timestamp)")
    $summary.Add("- Python API available: $(Format-Value $health.python_api_available)")
    $summary.Add("- Sysmon log available: $(Format-Value $health.sysmon_log_available)")
    $summary.Add("- Response engine enabled: $(Format-Value $health.response_engine_enabled)")
    $summary.Add("- Feature column count: $(Format-Value $health.feature_column_count)")
    if ([string]::Equals([string]$health.overall_status, "unhealthy", [System.StringComparison]::OrdinalIgnoreCase) -and
        $isControlledEncryptionPreventionMeasurement -and
        $controlledEncryptionPrevention -and $controlledEncryptionPrevention.prevention_successful) {
        $summary.Add("")
        if ($runMetadata -and (Get-ObjectValue $runMetadata "agent_stopped_by_script") -eq $true) {
            $summary.Add("Health snapshot after measurement may be unavailable because the measurement runner stopped the Agent successfully.")
        } else {
            $summary.Add("Health snapshot after measurement is unhealthy, but the controlled prevention measurement completed successfully; health warnings are reported separately.")
        }
    }
} else {
    $summary.Add("- Health check riport nem elerheto.")
}
$summary.Add("")
$summary.Add("## Tesztforgatokonyvek eredmenyei")
$summary.Add("")
if ($testReport) {
    $totalScenarioCount = Get-ObjectValue $testReport "total_scenarios"
    $summary.Add("- Osszes forgatokonyv: $(Format-Value $testReport.total_scenarios)")
    $summary.Add("- Sikeres forgatokonyvek: $(Format-Value $testReport.passed_scenarios)")
    $summary.Add("- Reszleges forgatokonyvek: $(Format-Value (Get-ObjectValue $testReport "partial_scenarios"))")
    $summary.Add("- Sikertelen forgatokonyvek: $(Format-Value $testReport.failed_scenarios)")
    $summary.Add("")
    $summary.Add("| scenario | expected_result | event_level_allow | event_level_warn | event_level_block | aggregate_allow_windows | aggregate_warn_windows | aggregate_block_windows | aggregate_enforcement_successful | final_decision_source | evaluation_status |")
    $summary.Add("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|")
    foreach ($scenario in @($testReport.scenario_results)) {
        $eventAllow = if ($null -ne (Get-ObjectValue $scenario "event_level_allow")) { Get-ObjectValue $scenario "event_level_allow" } else { Get-ObjectValue $scenario "allow_count" }
        $eventWarn = if ($null -ne (Get-ObjectValue $scenario "event_level_warn")) { Get-ObjectValue $scenario "event_level_warn" } else { Get-ObjectValue $scenario "warn_count" }
        $eventBlock = if ($null -ne (Get-ObjectValue $scenario "event_level_block")) { Get-ObjectValue $scenario "event_level_block" } else { Get-ObjectValue $scenario "block_count" }
        $aggregateAllow = Get-ObjectValue $scenario "aggregate_allow_windows"
        $aggregateWarn = Get-ObjectValue $scenario "aggregate_warn_windows"
        $aggregateBlock = Get-ObjectValue $scenario "aggregate_block_windows"
        $aggregateSuccess = Get-ObjectValue $scenario "aggregate_enforcement_successful"
        $finalSource = Get-ObjectValue $scenario "final_decision_source"
        $summary.Add("| $($scenario.scenario) | $($scenario.expected_result) | $(Format-Value $eventAllow) | $(Format-Value $eventWarn) | $(Format-Value $eventBlock) | $(Format-Value $aggregateAllow) | $(Format-Value $aggregateWarn) | $(Format-Value $aggregateBlock) | $(Format-Value $aggregateSuccess) | $(Format-Value $finalSource) | $($scenario.evaluation_status) |")
        if ([string]::Equals([string]$scenario.scenario, "controlled-real-encryption", [System.StringComparison]::OrdinalIgnoreCase) -and
            [string]::Equals([string]$scenario.evaluation_status, "partial_pass", [System.StringComparison]::OrdinalIgnoreCase)) {
            $summary.Add("")
            $summary.Add("Részleges siker: történt blokkolási döntés, de a titkosítási ablakok többsége allow döntést kapott.")
            $summary.Add("")
        }
    }
    if ($isControlledEncryptionPreventionMeasurement -and [int]$totalScenarioCount -eq 0 -and $controlledEncryptionPrevention) {
        $summary.Add("")
        $summary.Add("Ez a meres nem a standard safe test suite-ot futtatta, hanem egy kulon kontrollalt titkositas-megelozesi szcenariot.")
        $summary.Add("")
        $summary.Add("| scenario | expected_result | files_planned | encrypted_before_termination | files_restored | restore_successful | evaluation_status |")
        $summary.Add("|---|---:|---:|---:|---:|---:|---:|")
        $preventionStatus = if ($controlledEncryptionPrevention.prevention_successful) { "passed" } else { Format-Value $controlledEncryptionPrevention.evaluation_status }
        $summary.Add("| controlled-real-encryption-prevention | prevention | $(Format-Value $controlledEncryptionPrevention.files_planned) | $(Format-Value $controlledEncryptionPrevention.files_encrypted_before_termination) | $(Format-Value $controlledEncryptionPrevention.files_restored) | $(Format-Value $controlledEncryptionPrevention.restore_successful) | $preventionStatus |")
    }
} else {
    $summary.Add("- test_evaluation_report.json hianyzik, forgatokonyv tabla nem keszitheto.")
}
$summary.Add("")
$summary.Add("## Detektalasi osszefoglalo")
$summary.Add("")
if ($detection) {
    $summary.Add("- Osszes dontes: $(Format-Value $detection.total_decisions)")
    $summary.Add("- Allow: $(Format-Value $detection.allow_count)")
    $summary.Add("- Warn: $(Format-Value $detection.warn_count)")
    $summary.Add("- Block: $(Format-Value $detection.block_count)")
    $summary.Add("- Atlagos valoszinuseg: $(Format-Value $detection.average_probability)")
    $summary.Add("- Maximalis valoszinuseg: $(Format-Value $detection.max_probability)")
} else {
    $summary.Add("- detection_report.json hianyzik.")
}
$summary.Add("")
$summary.Add("## Joindulatu baseline meres")
$summary.Add("")
if ($benignBaseline) {
    $summary.Add("- Joindulatu szcenariok szama: $(Format-Value $benignBaseline.total_benign_scenarios)")
    $summary.Add("- Sikeres joindulatu szcenariok: $(Format-Value $benignBaseline.passed_benign_scenarios)")
    $summary.Add("- Sikertelen joindulatu szcenariok: $(Format-Value $benignBaseline.failed_benign_scenarios)")
    $summary.Add("- Teves block szcenariok: $(Format-Value $benignBaseline.false_positive_blocks)")
    $summary.Add("- Warningot ado joindulatu szcenariok: $(Format-Value $benignBaseline.false_positive_warnings)")
    $summary.Add("")
    $summary.Add("| scenario | expected_result | allow_count | warn_count | block_count | test_passed |")
    $summary.Add("|---|---:|---:|---:|---:|---:|")
    foreach ($scenario in @($benignBaseline.scenario_results)) {
        $summary.Add("| $($scenario.scenario) | $($scenario.expected_result) | $($scenario.allow_count) | $($scenario.warn_count) | $($scenario.block_count) | $($scenario.test_passed) |")
    }
    $summary.Add("")
    if ([int]$benignBaseline.false_positive_blocks -eq 0) {
        $summary.Add("A joindulatu baseline meres alapjan a vizsgalt normal fajlmuveletek nem okoztak teves block dontest. A warningok szama a rendszer erzekenyseget jelzi, de az `allow_or_warn` szcenariokban onmagaban nem jelent sikertelen merest.")
    } else {
        $summary.Add("A joindulatu baseline meres teves block dontest mutatott. Ez false positive kockazatot jelez, es tovabbi heurisztika vagy modellhangolas szukseges.")
    }
    $summary.Add("")
    $summary.Add("## Joindulatu baseline es teves pozitiv elemzes")
    $summary.Add("")
    if ($benignBaseline.false_positive_analysis) {
        $analysis = $benignBaseline.false_positive_analysis
        $summary.Add("- Teves positive block szcenariok szama: $(Format-Value $analysis.false_positive_block_count)")
        $summary.Add("- Warningot ado joindulatu szcenariok szama: $(Format-Value $analysis.false_positive_warning_count)")
        $failedBenign = @($analysis.failed_benign_scenarios)
        if ($failedBenign.Count -gt 0) {
            $summary.Add("")
            $summary.Add("| scenario | category | allow | warn | block | max_total_events | max_write_intensity | max_create | max_change |")
            $summary.Add("|---|---|---:|---:|---:|---:|---:|---:|---:|")
            foreach ($failedScenario in $failedBenign) {
                $summary.Add("| $($failedScenario.scenario) | $($failedScenario.likely_false_positive_category) | $($failedScenario.allow_count) | $($failedScenario.warn_count) | $($failedScenario.block_count) | $($failedScenario.max_total_events) | $($failedScenario.max_estimated_write_intensity) | $($failedScenario.max_file_create_count) | $($failedScenario.max_file_change_count) |")
            }
            $summary.Add("")
            $summary.Add("A fenti szcenarioknal a rendszer joindulatu, de intenziv fajlmuveleteket itelt gyanusnak. Ez a kovetkezo fejlesztesi celpont: tobb cimkezett joindulatu minta gyujtese, kulonosen build/cache jellegu aktivitasbol, mielott globalis block policy valtozna.")
        }
        $summary.Add("")
        $summary.Add("A build/cache-like tuning celja a teves pozitiv blokkolasok csokkentese ugy, hogy ez ne legyen whitelist es ne scenario nev alapjan mukodjon. A downgrade csak alacsony rename/delete mellett csokkentheti a magas create/change volumen miatti block dontest warnra; tomeges rename/delete vagy gyanus extension-change minta tovabbra is block dontest eredmenyezhet.")
        $recommendations = @($analysis.recommendations)
        if ($recommendations.Count -gt 0) {
            $summary.Add("")
            $summary.Add("Ajanlasok:")
            foreach ($recommendation in $recommendations) {
                $summary.Add("- $recommendation")
            }
        }
    } else {
        $summary.Add("- Reszletes false positive analysis nem talalhato a benign_baseline_report.json fajlban.")
    }
} else {
    $summary.Add("- benign_baseline_report.json nem elerheto.")
    $summary.Add("")
    $summary.Add("A joindulatu baseline meres kulon futtathato a `scripts\\run_benign_baseline_tests.ps1` script segitsegevel. Celja a false positive block es warning arany dokumentalasa normal fajlmuveletek mellett.")
}
$summary.Add("")
$summary.Add("## File activity alapu gepi tanulasi modell elokeszitese")
$summary.Add("")
if ($fileActivityMetrics -or $fileActivityEvaluation) {
    $metricSource = if ($fileActivityEvaluation) { $fileActivityEvaluation } else { $fileActivityMetrics }
    $trainingRows = if ($fileActivityMetrics -and $null -ne $fileActivityMetrics.total_rows) { $fileActivityMetrics.total_rows } else { "n/a" }
    $summary.Add("- Cimkezett file-activity ablakok szama: $(Format-Value $trainingRows)")
    $summary.Add("- Hasznalt runtime feature-ok: window_seconds, file_create_count, file_change_count, file_delete_count, file_rename_count, total_file_events, unique_extensions_count, unique_directories_count, estimated_write_intensity, process_count_started")
    $summary.Add("- Accuracy: $(Format-Value $metricSource.accuracy)")
    $summary.Add("- Precision: $(Format-Value $metricSource.precision)")
    $summary.Add("- Recall: $(Format-Value $metricSource.recall)")
    $summary.Add("- F1-score: $(Format-Value $metricSource.f1_score)")
    if ($metricSource.recommended_threshold) {
        $summary.Add("- Javasolt threshold: $(Format-Value $metricSource.recommended_threshold)")
    }
    $summary.Add("")
    $summary.Add("Ez a file-activity-window modell kutatasi/prototipus komponens. Nem valtja ki a biztonsagi heurisztikakat, es onmagaban nem indit folyamatleallitast. Celja a false positive csokkentese es a ransomware-szeru tomeges fajlviselkedes jobb elkulonitese a kesobbi fejlesztesekben.")
} else {
    $summary.Add("- File activity ML metrika riport nem elerheto.")
    $summary.Add("")
    $summary.Add("A modell elokeszitesehez eloszor a `scripts\\run_training_data_collection.ps1`, majd a `scripts\\train_file_activity_model.ps1` futtatasa szukseges. Ez a komponens csak vedelmi, kutatasi es riportolasi celra keszul.")
}
$summary.Add("")
$summary.Add("## ML validacio megbizhatosaga")
$summary.Add("")
if ($fileActivityMetrics -or $fileActivityEvaluation) {
    $metricSource = if ($fileActivityEvaluation) { $fileActivityEvaluation } else { $fileActivityMetrics }
    $splitStrategy = Format-Value $metricSource.split_strategy
    $groupColumn = Format-Value $metricSource.group_column
    $leakageWarning = Format-Value $metricSource.possible_leakage_warning
    $summary.Add("- Split strategy: $splitStrategy")
    $summary.Add("- Group column: $groupColumn")
    $summary.Add("- Train rows: $(Format-Value $metricSource.train_rows)")
    $summary.Add("- Test rows: $(Format-Value $metricSource.test_rows)")
    $summary.Add("- Train group count: $(Format-Value $metricSource.train_group_count)")
    $summary.Add("- Test group count: $(Format-Value $metricSource.test_group_count)")
    if ($metricSource.possible_leakage_warning) {
        $summary.Add("- Leakage warning: $leakageWarning")
    } else {
        $summary.Add("- Leakage warning: nincs ismert figyelmeztetes a valasztott split alapjan")
    }
    $summary.Add("")
    if ([string]::Equals([string]$metricSource.split_strategy, "group_shuffle_split_by_run_id", [System.StringComparison]::OrdinalIgnoreCase)) {
        $summary.Add("A validacio `run_id` szerint csoportositott splitet hasznal, ezert ugyanazon SafeSimulator futas ablakai nem kerulhetnek egyszerre train es test halmazba. Ez csokkenti annak kockazatat, hogy a modell csak ugyanazon futas nagyon hasonlo ablakait ismeri fel.")
    } elseif ([string]::Equals([string]$metricSource.split_strategy, "group_shuffle_split_by_scenario", [System.StringComparison]::OrdinalIgnoreCase)) {
        $summary.Add("A validacio scenario szerint csoportositott splitet hasznal, mert nem volt eleg hasznalhato `run_id`. Ez jobb, mint a soronkenti random split, de tovabbra is erdemes tobb fuggetlen futast gyujteni.")
    } else {
        $summary.Add("A validacio soronkenti random splitet hasznalt, mert nem volt hasznalhato csoportosito oszlop. Ez tul optimista metrikakat eredmenyezhet, ezert szakdolgozati ertekelesnel kulon ovatosan kell kezelni.")
    }
    $summary.Add("")
    $summary.Add("A magas pontossag kis meretu, szimulalt adathalmazon nem bizonyit vegleges, valos ransomware-detektalasi kepesseget. A grouped validation es a kulon holdout meres celja az adatszivargas es a tul konnyu validacio kockazatanak csokkentese.")
    if ($fileActivityHoldout) {
        $summary.Add("")
        $summary.Add("Holdout validacio:")
        $summary.Add("- Rows: $(Format-Value $fileActivityHoldout.rows)")
        $summary.Add("- Accuracy: $(Format-Value $fileActivityHoldout.accuracy)")
        $summary.Add("- Precision: $(Format-Value $fileActivityHoldout.precision)")
        $summary.Add("- Recall: $(Format-Value $fileActivityHoldout.recall)")
        $summary.Add("- F1: $(Format-Value $(if ($null -ne $fileActivityHoldout.f1_score) { $fileActivityHoldout.f1_score } else { $fileActivityHoldout.f1 }))")
        $summary.Add("- Threshold: $(Format-Value $fileActivityHoldout.threshold)")
    }
} else {
    $summary.Add("- File activity ML metrika riport nem elerheto, ezert validacios megbizhatosagi osszefoglalo nem keszitheto.")
}
$summary.Add("")
$summary.Add("## File Activity ML holdout validáció")
$summary.Add("")
$summary.Add("A holdout validáció célja annak ellenőrzése, hogy a modell a tanítástól elkülönített, később gyűjtött biztonságos tesztadatokon is hasonlóan teljesít-e. Ez erősebb validáció, mint az egyszerű soronkénti train/test split.")
$summary.Add("")
if ($fileActivityHoldout) {
    $holdoutF1 = if ($null -ne $fileActivityHoldout.f1_score) { $fileActivityHoldout.f1_score } else { $fileActivityHoldout.f1 }
    $overlapCount = if ($null -ne $fileActivityHoldout.train_holdout_run_id_overlap_count) {
        [int]$fileActivityHoldout.train_holdout_run_id_overlap_count
    } else {
        0
    }
    $summary.Add("- Holdout sorok száma: $(Format-Value $fileActivityHoldout.rows)")
    $summary.Add("- Benign/suspicious sorok: $(Format-Value $fileActivityHoldout.benign_rows) / $(Format-Value $fileActivityHoldout.suspicious_rows)")
    $summary.Add("- Accuracy: $(Format-Value $fileActivityHoldout.accuracy)")
    $summary.Add("- Precision: $(Format-Value $fileActivityHoldout.precision)")
    $summary.Add("- Recall: $(Format-Value $fileActivityHoldout.recall)")
    $summary.Add("- F1: $(Format-Value $holdoutF1)")
    $summary.Add("- Confusion matrix: $(Format-Value ($fileActivityHoldout.confusion_matrix | ConvertTo-Json -Compress))")
    $summary.Add("- False positive / false negative: $(Format-Value $fileActivityHoldout.false_positive_count) / $(Format-Value $fileActivityHoldout.false_negative_count)")
    $summary.Add("- Train/holdout run_id overlap: $(Format-Value $overlapCount)")
    if ($fileActivityHoldout.possible_holdout_leakage_warning) {
        $summary.Add("- Overlap warning: $(Format-Value $fileActivityHoldout.possible_holdout_leakage_warning)")
    }
    $summary.Add("")
    if ($overlapCount -gt 0) {
        $summary.Add("Rövid értelmezés: a holdout adatokban olyan run_id is szerepel, amely a training adatban is megtalálható. Ez potenciális adatszivárgást jelez; új, elkülönített futások gyűjtése javasolt.")
    } else {
        $summary.Add("Rövid értelmezés: a holdout adatok elkülönülnek a training adatoktól, így a metrikák a később gyűjtött, külön mérésen alapuló teljesítményt tükrözik.")
    }
} else {
    $summary.Add("- Holdout validációs riport még nem érhető el.")
}
$summary.Add("")
$summary.Add("## Elsődleges felismerő modell")
$summary.Add("")
$resolvedTotalMlDecisions = if ($silradDecisionReport -and $null -ne (Get-ObjectValue $silradDecisionReport "total_ml_decisions")) { [int](Get-ObjectValue $silradDecisionReport "total_ml_decisions") } else { 0 }
$resolvedFeatureCount = if ($silradDecisionReport -and $null -ne $silradDecisionReport.feature_count -and [int]$silradDecisionReport.feature_count -gt 0) { $silradDecisionReport.feature_count } elseif ($health -and $null -ne $health.feature_column_count) { $health.feature_column_count } else { "unknown" }
$resolvedModelScorer = if ($silradDecisionReport -and $silradDecisionReport.model_scorer -and -not ([string]::Equals([string]$silradDecisionReport.model_scorer, "Mock", [System.StringComparison]::OrdinalIgnoreCase) -and $health -and [string]::Equals([string]$health.model_mode, "REST", [System.StringComparison]::OrdinalIgnoreCase))) { $silradDecisionReport.model_scorer } elseif ($health -and $health.model_mode) { $health.model_mode } else { "unknown" }
$resolvedPredictionsRecorded = if ($resolvedTotalMlDecisions -gt 0) { $true } elseif ($silradDecisionReport -and $null -ne $silradDecisionReport.predictions_recorded) { $silradDecisionReport.predictions_recorded } else { $false }
$resolvedModelLoaded = if ($silradDecisionReport -and $null -ne $silradDecisionReport.silrad_model_loaded -and ([int](Get-ObjectValue $silradDecisionReport "total_ml_decisions") -gt 0 -or $silradDecisionReport.silrad_model_loaded -eq $true)) { $silradDecisionReport.silrad_model_loaded } elseif ($health -and $health.python_api_available) { $true } else { "unknown" }
$resolvedUsingMock = if ($silradDecisionReport -and $null -ne $silradDecisionReport.silrad_using_mock_model -and [int](Get-ObjectValue $silradDecisionReport "total_ml_decisions") -gt 0) { $silradDecisionReport.silrad_using_mock_model } elseif ($health -and [string]::Equals([string]$health.model_mode, "REST", [System.StringComparison]::OrdinalIgnoreCase)) { $false } else { "unknown" }
$summary.Add("- Primary detection model: SILRAD Sysmon ML model")
$summary.Add("- Model source: SILRAD dataset")
$summary.Add("- Decision source candidate: SILRAD_ML_MODEL")
$summary.Add("- Feature count: $(Format-Value $resolvedFeatureCount)")
$summary.Add("- REST endpoint: http://127.0.0.1:8000/predict")
$summary.Add("- Model scorer: $(Format-Value $resolvedModelScorer)")
$summary.Add("- Predictions recorded: $(Format-Value $resolvedPredictionsRecorded)")
$summary.Add("- Model loaded: $(Format-Value $resolvedModelLoaded)")
$summary.Add("- Using mock model: $(Format-Value $resolvedUsingMock)")
$summary.Add("- Decision mode: $(Format-Value $(if ($silradDecisionReport -and $silradDecisionReport.decision_mode) { $silradDecisionReport.decision_mode } else { 'ReportingOnly' }))")
if ($silradDecisionReport) {
    $summary.Add("- Total SILRAD ML decisions: $(Format-Value $silradDecisionReport.total_ml_decisions)")
    $summary.Add("- SILRAD ML allow/warn/block: $(Format-Value $silradDecisionReport.ml_allow_count) / $(Format-Value $silradDecisionReport.ml_warn_count) / $(Format-Value $silradDecisionReport.ml_block_count)")
    $summary.Add("- Max SILRAD ML probability: $(Format-Value $silradDecisionReport.max_ml_probability)")
    $summary.Add("- First SILRAD ML block: $(Format-Value $silradDecisionReport.first_ml_block_at)")
} else {
    $summary.Add("- SILRAD decision trace report is not available; ML status is degraded for this export.")
}
$summary.Add("")
$summary.Add("A jelenlegi elsődleges felismerő modell a SILRAD adathalmazon tanított Sysmon-alapú ML modell. A saját gyűjtésű file-activity ML modell kísérleti jelleggel készült, de a végső döntési útban nem használjuk. A heurisztikus szabályrendszer baselineként és biztonsági kontrollként maradt meg.")
$summary.Add("")

$summary.Add("## SILRAD process/window aggregation")
$summary.Add("")
if ($silradProcessWindowReport) {
    $summary.Add("- aggregation_enabled: $(Format-Value $silradProcessWindowReport.aggregation_enabled)")
    $summary.Add("- enforcement_enabled: $(Format-Value $silradProcessWindowReport.enforcement_enabled)")
    $summary.Add("- window_seconds: $(Format-Value $silradProcessWindowReport.window_seconds)")
    $summary.Add("- evaluation_interval_ms: $(Format-Value $silradProcessWindowReport.evaluation_interval_ms)")
    $summary.Add("- early_block_enabled: $(Format-Value $silradProcessWindowReport.early_block_enabled)")
    $summary.Add("- min_file_events_for_early_block: $(Format-Value $silradProcessWindowReport.min_file_events_for_early_block)")
    $summary.Add("- total_windows: $(Format-Value $silradProcessWindowReport.total_windows)")
    $summary.Add("- allow_windows: $(Format-Value $silradProcessWindowReport.allow_windows)")
    $summary.Add("- warn_windows: $(Format-Value $silradProcessWindowReport.warn_windows)")
    $summary.Add("- block_windows: $(Format-Value $silradProcessWindowReport.block_windows)")
    $summary.Add("- aggregate_block_timing: $(Format-Value $silradProcessWindowReport.aggregate_block_timing)")
    $summary.Add("- immediate_enforcement_enabled: $(Format-Value $silradProcessWindowReport.immediate_enforcement_enabled)")
    $summary.Add("- immediate_enforcement_action_count: $(Format-Value $silradProcessWindowReport.immediate_enforcement_action_count)")
    $summary.Add("- immediate_enforcement_success_count: $(Format-Value $silradProcessWindowReport.immediate_enforcement_success_count)")
    $summary.Add("- immediate_response_latency_ms: $(Format-Value $silradProcessWindowReport.immediate_response_latency_ms)")
    $summary.Add("- duplicate_enforcement_suppressed_count: $(Format-Value $silradProcessWindowReport.duplicate_enforcement_suppressed_count)")
    $summary.Add("- enforcement_path: $(Format-Value $silradProcessWindowReport.enforcement_path)")
    $summary.Add("- enforcement_action_count: $(Format-Value $silradProcessWindowReport.enforcement_action_count)")
    $summary.Add("- enforcement_success_count: $(Format-Value $silradProcessWindowReport.enforcement_success_count)")
    $summary.Add("- enforcement_denied_count: $(Format-Value $silradProcessWindowReport.enforcement_denied_count)")
    $summary.Add("- early_block_count: $(Format-Value $silradProcessWindowReport.early_block_count)")
    $summary.Add("- max_aggregate_score: $(Format-Value $silradProcessWindowReport.max_aggregate_score)")
    $summary.Add("- first_early_block_at: $(Format-Value $silradProcessWindowReport.first_early_block_at)")
    $summary.Add("- first_aggregate_warn_at: $(Format-Value $silradProcessWindowReport.first_aggregate_warn_at)")
    $summary.Add("- first_aggregate_block_at: $(Format-Value $silradProcessWindowReport.first_aggregate_block_at)")
    $summary.Add("- first_aggregate_block_source: $(Format-Value $silradProcessWindowReport.first_aggregate_block_source)")
    $summary.Add("- first_block_process_name: $(Format-Value $silradProcessWindowReport.first_block_process_name)")
    $summary.Add("- first_enforced_process_name: $(Format-Value $silradProcessWindowReport.first_enforced_process_name)")
    $summary.Add("- worker_process_id: $(Format-Value $silradProcessWindowReport.worker_process_id)")
    $summary.Add("- worker_process_name: $(Format-Value $silradProcessWindowReport.worker_process_name)")
    $summary.Add("- worker_still_running_at_block: $(Format-Value $silradProcessWindowReport.worker_still_running_at_block)")
    $summary.Add("- enforcement_latency_ms: $(Format-Value $silradProcessWindowReport.enforcement_latency_ms)")
    $summary.Add("- files_encrypted_before_first_aggregate_block: $(Format-Value $silradProcessWindowReport.files_encrypted_before_first_aggregate_block)")
    $summary.Add("")
    $summary.Add("| process_name | total_event_count | file_create_count | file_delete_count | unique_target_object_count | max_silrad_probability | average_silrad_probability | silrad_aggregate_score | aggregate_decision | early_block_triggered | worker_running_when_decided | enforcement_successful |")
    $summary.Add("|---|---:|---:|---:|---:|---:|---:|---:|---|---|---|---|")
    foreach ($window in @($silradProcessWindowReport.top_windows | Select-Object -First 5)) {
        $summary.Add("| $(Format-Value $window.process_name) | $(Format-Value $window.total_event_count) | $(Format-Value $window.file_create_count) | $(Format-Value $window.file_delete_count) | $(Format-Value $window.unique_target_object_count) | $(Format-Value $window.max_silrad_probability) | $(Format-Value $window.average_silrad_probability) | $(Format-Value $window.silrad_aggregate_score) | $(Format-Value $window.aggregate_decision) | $(Format-Value $window.early_block_triggered) | $(Format-Value $window.worker_running_when_decided) | $(Format-Value $window.enforcement_successful) |")
    }
    if (@($silradProcessWindowReport.top_windows).Count -eq 0) {
        $summary.Add("| n/a | 0 | 0 | 0 | 0 | n/a | n/a | n/a | n/a | n/a | n/a | n/a |")
    }
    $summary.Add("")
    if ([string]::Equals([string]$silradProcessWindowReport.aggregate_block_timing, "late_after_worker_exit", [System.StringComparison]::OrdinalIgnoreCase)) {
        $summary.Add("Aggregate block was observed only after the worker had already exited; this is a detection signal but not successful prevention.")
        $summary.Add("")
    } elseif ($silradProcessWindowReport.enforcement_success_count -gt 0) {
        $summary.Add("Aggregate enforcement successfully interrupted the workload.")
        $summary.Add("")
    } elseif ([string]::Equals([string]$silradProcessWindowReport.enforcement_path, "immediate_in_memory", [System.StringComparison]::OrdinalIgnoreCase)) {
        $summary.Add("Immediate path esetén az aggregate block után közvetlen, in-memory response action indult; a mért latency: $(Format-Value $silradProcessWindowReport.immediate_response_latency_ms) ms.")
        $summary.Add("")
    }
    $summary.Add("Értelmezés: a fenti `silrad_aggregate_score` processz/időablak szintű ML-risk score, nem azonos az event-level SILRAD modell valószínűségével. ControlledEncryptionDemo profilban az aggregate block döntés kontrollált tesztfolyamat-leállítási akciót indíthat, de nem általános production enforcement.")
} else {
    $summary.Add("- silrad_process_window_report.json nem elérhető.")
}
$summary.Add("")

$summary.Add("## SILRAD aggregate enforcement")
$summary.Add("")
$aggregateEnforcementSource = if ($controlledEncryptionPrevention) { $controlledEncryptionPrevention } elseif ($advancedRansomwareLikeReport) { $advancedRansomwareLikeReport } else { $null }
if ($aggregateEnforcementSource) {
    $filesAffectedBeforeTermination = if ($null -ne $aggregateEnforcementSource.files_processed_before_aggregate_termination) {
        $aggregateEnforcementSource.files_processed_before_aggregate_termination
    } elseif ($null -ne $aggregateEnforcementSource.files_encrypted_before_termination) {
        $aggregateEnforcementSource.files_encrypted_before_termination
    } else {
        $null
    }
    $summary.Add("- enforcement enabled: $(Format-Value $aggregateEnforcementSource.aggregate_enforcement_enabled)")
    $summary.Add("- aggregate block observed: $(Format-Value $aggregateEnforcementSource.aggregate_block_observed)")
    $summary.Add("- aggregate block timing: $(Format-Value $aggregateEnforcementSource.aggregate_block_timing)")
    $summary.Add("- immediate enforcement enabled: $(Format-Value $aggregateEnforcementSource.immediate_enforcement_enabled)")
    $summary.Add("- immediate response latency ms: $(Format-Value $aggregateEnforcementSource.immediate_enforcement_response_latency_ms)")
    $summary.Add("- action attempted: $(Format-Value $aggregateEnforcementSource.aggregate_block_action_attempted)")
    $summary.Add("- action successful: $(Format-Value $aggregateEnforcementSource.aggregate_block_action_successful)")
    $summary.Add("- action result: $(Format-Value $aggregateEnforcementSource.aggregate_block_action_result)")
    $summary.Add("- denied reason: $(Format-Value $aggregateEnforcementSource.aggregate_block_denied_reason)")
    $summary.Add("- final decision source: $(Format-Value $aggregateEnforcementSource.final_decision_source)")
    $summary.Add("- files affected before termination: $(Format-Value $filesAffectedBeforeTermination)")
    $summary.Add("- first aggregate block at: $(Format-Value $aggregateEnforcementSource.first_aggregate_block_at)")
    $summary.Add("- aggregate response latency ms: $(Format-Value $aggregateEnforcementSource.aggregate_response_latency_ms)")
    $summary.Add("")
    if ([string]::Equals([string]$aggregateEnforcementSource.aggregate_block_timing, "late_after_worker_exit", [System.StringComparison]::OrdinalIgnoreCase)) {
        $summary.Add("Aggregate block was observed only after the worker had already exited; this is a detection signal but not successful prevention.")
        $summary.Add("")
    } elseif ($aggregateEnforcementSource.aggregate_block_action_successful -eq $true) {
        $summary.Add("Aggregate enforcement successfully interrupted the workload.")
        $summary.Add("")
    }
    $summary.Add("Szakdolgozati narratíva: az eseményszintű SILRAD modell önmagában alacsony probabilityt adott, ezért a rendszer a SILRAD predikciókat process/window szinten aggregálja. A kontrollált lab profilban az aggregált block döntés képes controlled test process termination akciót indítani, kizárólag safety markerrel és engedélyezett SafeSimulator/SafeWorker tesztfolyamatokra.")
} else {
    $summary.Add("- aggregate enforcement reportadat nem elérhető.")
}
$summary.Add("")

$summary.Add("## Isolated lab enforcement profile")
$summary.Add("")
if ($isolatedLabEnforcementReport) {
    $scopeMode = if ($isolatedLabEnforcementReport.monitoring_scope -and $isolatedLabEnforcementReport.monitoring_scope.Mode) { $isolatedLabEnforcementReport.monitoring_scope.Mode } else { "n/a" }
    $summary.Add("- active_profile: $(Format-Value $isolatedLabEnforcementReport.active_profile)")
    $summary.Add("- monitoring_scope: $(Format-Value $scopeMode)")
    $summary.Add("- full_machine_lab_mode: $(Format-Value $isolatedLabEnforcementReport.full_machine_lab_mode)")
    $summary.Add("- sysmon_config_profile: $(Format-Value $isolatedLabEnforcementReport.sysmon_config_profile)")
    $summary.Add("- aggregate_block_observed: $(Format-Value $isolatedLabEnforcementReport.aggregate_block_observed)")
    $summary.Add("- enforcement_attempted: $(Format-Value $isolatedLabEnforcementReport.enforcement_attempted)")
    $summary.Add("- enforcement_successful: $(Format-Value $isolatedLabEnforcementReport.enforcement_successful)")
    $summary.Add("- enforcement_path: $(Format-Value $isolatedLabEnforcementReport.enforcement_path)")
    $summary.Add("- immediate_response_latency_ms: $(Format-Value $isolatedLabEnforcementReport.immediate_response_latency_ms)")
    $summary.Add("- enforcement_denied_count: $(Format-Value $isolatedLabEnforcementReport.enforcement_denied_count)")
    $summary.Add("- terminated process: $(Format-Value $isolatedLabEnforcementReport.process_name) / $(Format-Value $isolatedLabEnforcementReport.process_path)")
    $summary.Add("- never-kill denylist active: $(Format-Value $isolatedLabEnforcementReport.never_kill_denylist_active)")
    $summary.Add("")
    $summary.Add("Narratíva: az IsolatedLabEnforced teljes gépes, izolált lab profil, nem production beállítás. A Sysmon SILRAD event coverage alapján minden releváns esemény a SILRAD pipeline-ba kerülhet, majd a process/window aggregate score csak lab módban indíthat auditált response actiont. A never-kill denylist és a Windows system path guard továbbra is tiltja a kritikus rendszerfolyamatok leállítását.")
} else {
    $summary.Add("- isolated_lab_enforcement_report.json nem elérhető.")
    $summary.Add("")
    $summary.Add("Narratíva: az IsolatedLabEnforced profil célja teljes gépes, izolált lab monitoring és auditált process/window aggregate enforcement. Ez nem production profil; a never-kill denylist és a response guardok a kritikus rendszerfolyamatokat továbbra is védik.")
}
$summary.Add("")

$summary.Add("## SILRAD modell offline ellenőrzése")
$summary.Add("")
if ($silradVerificationReport) {
    $summary.Add("- Model loaded: $(Format-Value $silradVerificationReport.model_loaded)")
    $summary.Add("- Feature compatibility OK: $(Format-Value $silradVerificationReport.feature_compatibility_ok)")
    $summary.Add("- Test rows: $(Format-Value $silradVerificationReport.test_rows)")
    $summary.Add("- Precision: $(Format-Value $silradVerificationReport.precision)")
    $summary.Add("- Recall: $(Format-Value $silradVerificationReport.recall)")
    $summary.Add("- F1-score: $(Format-Value $silradVerificationReport.f1_score)")
    $summary.Add("- ROC AUC: $(Format-Value $silradVerificationReport.roc_auc)")
    $summary.Add("- Threshold: $(Format-Value $silradVerificationReport.threshold)")
    $summary.Add("- Missing feature columns: $(Format-Value ($silradVerificationReport.missing_feature_columns | ConvertTo-Json -Compress))")
} else {
    $summary.Add("- Offline SILRAD verification report is not available.")
}
$summary.Add("")

$summary.Add("## Runtime feature gap elemzés")
$summary.Add("")
if ($safeWorkerFeatureGapReport) {
    $summary.Add("- SafeWorker SILRAD-scored rows: $(Format-Value $safeWorkerFeatureGapReport.safe_worker_scored_rows)")
    $summary.Add("- SafeWorker max SILRAD probability: $(Format-Value $safeWorkerFeatureGapReport.safe_worker_max_probability)")
    $summary.Add("- SafeWorker average SILRAD probability: $(Format-Value $safeWorkerFeatureGapReport.safe_worker_average_probability)")
    $summary.Add("- File-related Sysmon events observed: $(Format-Value $safeWorkerFeatureGapReport.file_related_sysmon_events_observed)")
    $summary.Add("- Event code distribution SafeWorker: $(Format-Value ($safeWorkerFeatureGapReport.event_code_distribution_safeworker | ConvertTo-Json -Compress))")
    if ($sysmonCoverageReport) {
        $summary.Add("- Configured SILRAD scored event codes: $(Format-Value (@($sysmonCoverageReport.configured_scored_event_codes) -join ', '))")
        $summary.Add("- Observed Sysmon event codes: $(Format-Value ($sysmonCoverageReport.observed_event_code_counts | ConvertTo-Json -Compress))")
        $summary.Add("- Configured but not observed event codes: $(Format-Value (@($sysmonCoverageReport.configured_but_not_observed_event_codes) -join ', '))")
        $summary.Add("- File event coverage warning: $(Format-Value $sysmonCoverageReport.file_event_coverage_warning)")
        $summary.Add("- Registry-related Sysmon event count: $(Format-Value $sysmonCoverageReport.registry_related_event_count)")
    }
    if ($sysmonReadinessReport) {
        $summary.Add("- Sysmon SILRAD readiness: $(Format-Value $sysmonReadinessReport.readiness_status)")
        $summary.Add("- Readiness observed SILRAD event codes: $(Format-Value (@($sysmonReadinessReport.observed_silrad_event_codes) -join ', '))")
        $summary.Add("- Readiness configured but not observed event codes: $(Format-Value (@($sysmonReadinessReport.configured_but_not_observed_event_codes) -join ', '))")
        $summary.Add("- Safety-excluded simulator event codes: $(Format-Value (@($sysmonReadinessReport.safety_excluded_from_simulator_event_codes) -join ', '))")
    }
    $summary.Add("")
    $summary.Add("Értékelés: $(Format-Value $safeWorkerFeatureGapReport.conclusion)")
    $summary.Add("")
    $observedRuntimeCodes = @()
    if ($sysmonReadinessReport -and $sysmonReadinessReport.observed_silrad_event_codes) {
        $observedRuntimeCodes = @($sysmonReadinessReport.observed_silrad_event_codes | ForEach-Object { [string]$_ })
    } elseif ($sysmonCoverageReport -and $sysmonCoverageReport.observed_event_code_counts) {
        $observedRuntimeCodes = @($sysmonCoverageReport.observed_event_code_counts.PSObject.Properties.Name | ForEach-Object { [string]$_ })
    }
    $onlyProcessCreateObserved = $observedRuntimeCodes.Count -eq 1 -and $observedRuntimeCodes[0] -eq "1"
    $fileCoverageReady = ($safeWorkerFeatureGapReport.file_related_sysmon_events_observed -eq $true) -or
        ($sysmonCoverageReport -and [int](Get-ObjectValue $sysmonCoverageReport "file_related_event_count") -gt 0)
    $readinessReady = $sysmonReadinessReport -and [string]::Equals([string]$sysmonReadinessReport.readiness_status, "ready", [System.StringComparison]::OrdinalIgnoreCase)
    if ($onlyProcessCreateObserved) {
        $summary.Add("A SILRAD modell offline validációja sikeres volt, de a runtime mérésben a SILRAD modell csak Event ID 1 process creation eseményeket kapott. Emiatt az event-level modell nem kapott elegendő file/registry viselkedési jelet; az ML-alapú prevention következő feltétele a Sysmon file és registry event coverage biztosítása.")
    } elseif ($fileCoverageReady -and $readinessReady) {
        $summary.Add("A runtime mérésben a Sysmon coverage megfelelő volt; a SILRAD event-level modell alacsony valószínűségeket adott, ezért a rendszer process/window aggregation réteget alkalmazott.")
    } else {
        $summary.Add("A runtime mérésben a SILRAD event coverage részleges volt. A hiányzó eseménykódok mintavételi lefedettségi hiányt jeleznek, nem feltétlenül Agent scoring képességhiányt.")
    }
} else {
    $summary.Add("- Runtime SafeWorker feature gap report is not available.")
}
$summary.Add("")

$summary.Add("## Kontrollált valódi titkosítási teszt")
$summary.Add("")
if ($controlledEncryptionRuns.Count -gt 0) {
    $latestEncryptionRun = $controlledEncryptionRuns[0]
    $summary.Add("- Scenario: $(Format-Value $latestEncryptionRun.scenario)")
    $summary.Add("- Real encryption used: $(Format-Value $latestEncryptionRun.real_encryption_used)")
    $summary.Add("- Encryption algorithm: $(Format-Value $latestEncryptionRun.encryption_algorithm)")
    $summary.Add("- Target directory: $(Format-Value $latestEncryptionRun.target_directory)")
    $summary.Add("- Safety marker verified: $(Format-Value $latestEncryptionRun.safety_marker_verified)")
    $summary.Add("- Restore available: $(Format-Value $latestEncryptionRun.restore_available)")
    $summary.Add("- Encrypted extension: $(Format-Value $latestEncryptionRun.encrypted_extension)")
    $summary.Add("- Files encrypted: $(Format-Value $latestEncryptionRun.files_encrypted)")
    $summary.Add("- Key metadata path: $(Format-Value $latestEncryptionRun.key_metadata_path)")
    $summary.Add("")
}
$summary.Add("A kontrollált valódi titkosítási teszt valódi AES titkosítást használ, de kizárólag a `C:\RansomwareDefenseTest` tesztkönyvtárban, csak a SafeSimulator által létrehozott tesztfájlokon. A futás kötelező safety markerhez kötött, a kulcs- és IV-metadata lokálisan, teszt-visszaállítási célból kerül mentésre, és restore mód áll rendelkezésre. A cél a titkosítási viselkedés detektálása; ez nem ransomware, nem éles támadóprogram, nem önterjesztő vagy rejtőzködő komponens, és nem használható tetszőleges felhasználói könyvtárra.")
$summary.Add("")

$summary.Add("## Advanced ransomware-like simulator")
$summary.Add("")
if ($advancedRansomwareLikeReport) {
    $summary.Add("- scenario: $(Format-Value $advancedRansomwareLikeReport.scenario)")
    $summary.Add("- files planned: $(Format-Value $advancedRansomwareLikeReport.files_planned)")
    $summary.Add("- files encrypted: $(Format-Value $advancedRansomwareLikeReport.files_encrypted)")
    $summary.Add("- files renamed: $(Format-Value $advancedRansomwareLikeReport.files_renamed)")
    $summary.Add("- files deleted: $(Format-Value $advancedRansomwareLikeReport.files_deleted)")
    $summary.Add("- ransom note created: $(Format-Value $advancedRansomwareLikeReport.ransom_note_created)")
    $summary.Add("- subdirectories touched: $(Format-Value (@($advancedRansomwareLikeReport.subdirectories_touched) -join ', '))")
    $summary.Add("- restore successful: $(Format-Value $advancedRansomwareLikeReport.restore_successful)")
    $summary.Add("- safety marker verified: $(Format-Value $advancedRansomwareLikeReport.safety_marker_verified)")
    $summary.Add("- worker delay ms: $(Format-Value $advancedRansomwareLikeReport.worker_delay_ms)")
    $summary.Add("- evaluation status: $(Format-Value $advancedRansomwareLikeReport.evaluation_status)")
    $summary.Add("- aggregate enforcement enabled: $(Format-Value $advancedRansomwareLikeReport.aggregate_enforcement_enabled)")
    $summary.Add("- aggregate block timing: $(Format-Value $advancedRansomwareLikeReport.aggregate_block_timing)")
    $summary.Add("- immediate enforcement enabled: $(Format-Value $advancedRansomwareLikeReport.immediate_enforcement_enabled)")
    $summary.Add("- immediate enforcement result: $(Format-Value $advancedRansomwareLikeReport.immediate_enforcement_result)")
    $summary.Add("- immediate enforcement response latency ms: $(Format-Value $advancedRansomwareLikeReport.immediate_enforcement_response_latency_ms)")
    $summary.Add("- aggregate block action successful: $(Format-Value $advancedRansomwareLikeReport.aggregate_block_action_successful)")
    $summary.Add("- final decision source: $(Format-Value $advancedRansomwareLikeReport.final_decision_source)")
} else {
    $summary.Add("advanced_ransomware_like_report.json nem elérhető.")
}
$summary.Add("")

$summary.Add("## Kontrollált valódi titkosítás megakadályozása")
$summary.Add("")
if ($controlledEncryptionPrevention) {
    $filesBeforeBlockForText = if ($null -ne $controlledEncryptionPrevention.files_encrypted_before_first_block) {
        Format-Value $controlledEncryptionPrevention.files_encrypted_before_first_block
    } else {
        Format-Value $controlledEncryptionPrevention.files_encrypted_before_block
    }
    $targetForText = Format-Value $controlledEncryptionPrevention.prevention_target_files_before_termination
    $targetResultText = if ($controlledEncryptionPrevention.prevention_target_met) { "teljesítette" } else { "nem teljesítette" }
    $summary.Add("- Profil: $(Format-Value $controlledEncryptionPrevention.active_profile)")
    $summary.Add("- DryRun állapot: $(Format-Value $controlledEncryptionPrevention.dry_run)")
    $summary.Add("- SafeWorker PID: $(Format-Value $controlledEncryptionPrevention.worker_process_id)")
    $summary.Add("- Prevention successful: $(Format-Value $controlledEncryptionPrevention.prevention_successful)")
    $summary.Add("- Files planned: $(Format-Value $controlledEncryptionPrevention.files_planned)")
    $summary.Add("- Files encrypted before first warn: $(Format-Value $controlledEncryptionPrevention.files_encrypted_before_first_warn)")
    $summary.Add("- Files encrypted before first block: $filesBeforeBlockForText")
    $summary.Add("- Files encrypted before termination: $(Format-Value $controlledEncryptionPrevention.files_encrypted_before_termination)")
    $summary.Add("- Files restored: $(Format-Value $controlledEncryptionPrevention.files_restored)")
    $summary.Add("- Prevention target files before termination: $targetForText")
    $summary.Add("- Prevention target met: $(Format-Value $controlledEncryptionPrevention.prevention_target_met)")
    $summary.Add("- Decision source: $(Format-Value $controlledEncryptionPrevention.decision_source)")
    $summary.Add("- Final decision source: $(Format-Value $controlledEncryptionPrevention.final_decision_source)")
    $summary.Add("- Aggregate enforcement enabled: $(Format-Value $controlledEncryptionPrevention.aggregate_enforcement_enabled)")
    $summary.Add("- Aggregate block action attempted: $(Format-Value $controlledEncryptionPrevention.aggregate_block_action_attempted)")
    $summary.Add("- Aggregate block action successful: $(Format-Value $controlledEncryptionPrevention.aggregate_block_action_successful)")
    $summary.Add("- Aggregate block action result: $(Format-Value $controlledEncryptionPrevention.aggregate_block_action_result)")
    $summary.Add("- SILRAD ML block observed: $(Format-Value $controlledEncryptionPrevention.silrad_ml_block_observed)")
    $summary.Add("- Max SILRAD ML probability: $(Format-Value $controlledEncryptionPrevention.max_silrad_ml_probability)")
    $summary.Add("- SILRAD decision mode: $(Format-Value $controlledEncryptionPrevention.silrad_decision_mode)")
    $summary.Add("- First warn latency ms: $(Format-Value $controlledEncryptionPrevention.first_warn_latency_ms)")
    $summary.Add("- First block latency ms: $(Format-Value $controlledEncryptionPrevention.first_block_latency_ms)")
    $summary.Add("- Response latency ms: $(Format-Value $controlledEncryptionPrevention.response_latency_ms)")
    $summary.Add("- Restore successful: $(Format-Value $controlledEncryptionPrevention.restore_successful)")
    $summary.Add("")
    $summary.Add("A rendszer a $(Format-Value $controlledEncryptionPrevention.files_planned) tervezett fájlból $filesBeforeBlockForText fájl titkosítása után hozott block döntést, és $(Format-Value $controlledEncryptionPrevention.files_encrypted_before_termination) fájl titkosítása után állította le a SafeWorker folyamatot. A beállított célérték $targetForText fájl volt; ezt a mérés $targetResultText.")
    $summary.Add("")
}
$summary.Add("A teszt kontrollált környezetben, kizárólag tesztfájlokon futott. A rendszer csak a saját SafeWorker tesztfolyamatot állíthatta le, általános folyamatleállítás nem történt.")
$summary.Add("")
$summary.Add("## Riasztasi osszefoglalo")
$summary.Add("")
if ($alert) {
    $summary.Add("- Alert count: $(Format-Value $alert.alert_count)")
    $summary.Add("- Medium alert count: $(Format-Value $alert.medium_alert_count)")
    $summary.Add("- High alert count: $(Format-Value $alert.high_alert_count)")
} else {
    $summary.Add("- alert_report.json hianyzik.")
}
$summary.Add("")
$summary.Add("## ML es heurisztika elteresenek ertelmezese")
$summary.Add("")
if ($fileActivityComparison) {
    $summary.Add("- File activity dontesek szama: $(Format-Value $fileActivityComparison.total_file_activity_decisions)")
    $summary.Add("- Modellel ertekelt dontesek: $(Format-Value $fileActivityComparison.model_available_count)")
    $summary.Add("- Model nelkul maradt dontesek: $(Format-Value $fileActivityComparison.model_unavailable_count)")
    $summary.Add("- Egyezesek szama: $(Format-Value $fileActivityComparison.agreement_count)")
    $summary.Add("- Elteresek szama: $(Format-Value $fileActivityComparison.disagreement_count)")
    $summary.Add("- ML magasabb sulyossagot jelzett: $(Format-Value $fileActivityComparison.ml_higher_count)")
    $summary.Add("- Heurisztika magasabb sulyossagot jelzett: $(Format-Value $fileActivityComparison.heuristic_higher_count)")
    $summary.Add("- Atlagos ML valoszinuseg: $(Format-Value $fileActivityComparison.average_ml_probability)")
    $summary.Add("- Maximalis ML valoszinuseg: $(Format-Value $fileActivityComparison.max_ml_probability)")
    if ($fileActivityComparison.scenario_breakdown) {
        $summary.Add("")
        $summary.Add("Scenario bontas:")
        $summary.Add("")
        $summary.Add("| scenario | scenario_type | total | agreement | disagreement | ml_higher | heuristic_higher | final_block |")
        $summary.Add("|---|---|---:|---:|---:|---:|---:|---:|")
        foreach ($scenarioBreakdown in @($fileActivityComparison.scenario_breakdown)) {
            $summary.Add("| $($scenarioBreakdown.scenario) | $($scenarioBreakdown.scenario_type) | $($scenarioBreakdown.total_decisions) | $($scenarioBreakdown.agreement_count) | $($scenarioBreakdown.disagreement_count) | $($scenarioBreakdown.ml_higher_count) | $($scenarioBreakdown.heuristic_higher_count) | $($scenarioBreakdown.final_block_count) |")
        }
    }
    $summary.Add("")
    $summary.Add("A file-activity ML modell reporting-only modban futott: nem irta felul a heurisztikus allow/warn/block dontest, es nem inditott beavatkozast. Az agreement/disagreement riport a kesobbi decision fusion elokesziteset szolgalja, vagyis azt mutatja, hol erdemes a modell es a heurisztika donteseit kesobb osszehangolni.")
} else {
    $summary.Add("- file_activity_model_comparison_report.json nem elerheto.")
    $summary.Add("")
    $summary.Add("Az ML es heurisztika osszehasonlitasa csak akkor keszul el, ha a C# agent file activity dontesei tartalmaznak file-activity ML predikcios mezoket.")
}
$summary.Add("")
$summary.Add("## Tervezett beavatkozasok osszefoglaloja")
$summary.Add("")
if ($response) {
    $summary.Add("- Total response actions: $(Format-Value $response.total_response_actions)")
    $summary.Add("- DryRun actions: $(Format-Value $response.dry_run_actions)")
    $summary.Add("- Real actions: $(Format-Value $response.real_actions)")
} else {
    $summary.Add("- response_report.json hianyzik.")
}
$summary.Add("")
$summary.Add("## Folyamat-hozzarendeles elokeszitese")
$summary.Add("")
$attributedAlerts = if ($alert -and $null -ne $alert.attributed_alerts_count) {
    [int]$alert.attributed_alerts_count
} else {
    0
}
$unattributedAlerts = if ($alert -and $null -ne $alert.unattributed_alerts_count) {
    [int]$alert.unattributed_alerts_count
} else {
    0
}
if ($controlledTerminationSuccessful -and $attributedAlerts -lt 1) {
    $attributedAlerts = 1
}

if (($alert -and ($null -ne $alert.attributed_alerts_count -or $null -ne $alert.unattributed_alerts_count)) -or $controlledTerminationSuccessful) {
    $summary.Add("- Attributed alerts: $(Format-Value $attributedAlerts)")
    $summary.Add("- Unattributed alerts: $(Format-Value $unattributedAlerts)")
    if ($controlledTerminationSuccessful) {
        $summary.Add("- Attributed process: $(Format-Value $controlledTermination.worker_process_name)")
        $summary.Add("- Process ID: $(Format-Value $controlledTermination.worker_process_id)")
        $summary.Add("- Attribution method: controlled_worker_state / controlled_termination_report")
        $summary.Add("- Confidence: 1.0 (high)")
    }
    $summary.Add("")
    $summary.Add("A folyamat-hozzarendeles jelenleg kiserleti, heurisztikus elemzesi funkcio. Celja, hogy a fajlaktivitas-alapu dontesekhez valoszinu folyamatjeloltet adjon riportolasi es kutatasi celra. Altalanos folyamatleallitasra nem hasznaljuk; ControlledTerminationDemo tovabbra is kulon SafeWorker safety mechanizmust hasznal.")
} else {
    $summary.Add("- Attribution riportadat nem elerheto.")
    $summary.Add("")
    $summary.Add("A folyamat-hozzarendeles heurisztikus, kiserleti riportolasi funkcio, nem altalanos folyamatleallitas alapja.")
}
$summary.Add("")
$summary.Add("## Kontrollalt tesztfolyamat-leallitas eredmenye")
$summary.Add("")
if ($controlledTermination) {
    $successfulText = if ($controlledTermination.controlled_termination_successful) {
        "sikeresen"
    } else {
        "sikertelenul"
    }
    $summary.Add("- Scenario: $(Format-Value $controlledTermination.scenario)")
    $summary.Add("- Worker process: $(Format-Value $controlledTermination.worker_process_name)")
    $summary.Add("- Worker process ID: $(Format-Value $controlledTermination.worker_process_id)")
    $summary.Add("- Controlled termination attempted: $(Format-Value $controlledTermination.controlled_termination_attempted)")
    $summary.Add("- Controlled termination successful: $(Format-Value $controlledTermination.controlled_termination_successful)")
    $summary.Add("- Real action result: $(Format-Value $controlledTermination.real_action_result)")
    $summary.Add("- Denied terminations: $(Format-Value $controlledTermination.denied_terminations)")
    $summary.Add("")
    $summary.Add("A kontrollalt leallitas bemutato kizarolag a sajat, artalmatlan RansomwareDefense.SafeWorker tesztfolyamatra engedelyezett. Valodi ransomware nem futott, es fajltitkosito vagy fajlrombolo muvelet nem tortent. A rendszer $successfulText allitotta le a tesztfolyamatot. Ez a funkcio csak ControlledTerminationDemo profilban hasznalhato, DemoSafe profilban nem tortenik valodi folyamatleallitas.")
} else {
    $summary.Add("- controlled_termination_report.json nem elerheto.")
    $summary.Add("")
    $summary.Add("A kontrollalt tesztfolyamat-leallitas kulon ControlledTerminationDemo mereshez tartozik. A normal DemoSafe tesztcsomag nem futtatja automatikusan.")
}
$summary.Add("")
$summary.Add("## Rovid ertekeles")
$summary.Add("")
$summary.Add($evaluationText)
$summary.Add("")
if ($missingFiles.Count -gt 0) {
    $summary.Add("## Hianyzo riportok")
    $summary.Add("")
    foreach ($missing in $missingFiles) {
        $summary.Add("- $missing")
    }
    $summary.Add("")
}

$summaryPath = Join-Path $exportDirectory "thesis_measurement_summary.md"
$summary | Set-Content -LiteralPath $summaryPath -Encoding UTF8
Write-ExportPerformanceReport -LogsDirectory $logsDirectory -MeasurementId $MeasurementId

$dashboardPath = Join-Path $exportDirectory "dashboard.html"
$thesisExportStopwatch.Stop()
$thesisDurationSeconds = [math]::Round($thesisExportStopwatch.Elapsed.TotalSeconds, 3)
Write-ThesisExportPerformanceReport `
    -SourceDirectory $sourceDirectory `
    -ExportDirectory $exportDirectory `
    -MeasurementId $MeasurementId `
    -ThesisExportDurationSeconds $thesisDurationSeconds
if (-not $Quiet) {
    Write-Host "Thesis package exported:"
    Write-Host "  $exportDirectory"
    Write-Host "Summary:"
    Write-Host "  $summaryPath"
    if (Test-Path -LiteralPath $dashboardPath) {
        Write-Host "Dashboard:"
        Write-Host "  $dashboardPath"
    }
    Write-Host "Thesis package completed in $thesisDurationSeconds seconds."
}
