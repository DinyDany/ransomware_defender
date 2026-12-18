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
. (Join-Path $PSScriptRoot "measurement_export_scope.ps1")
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

$runMetadata = Initialize-MeasurementExportScope -SourceDirectory $sourceDirectory -RequestedMeasurementId $MeasurementId
$MeasurementName = [string]$runMetadata.measurement_name
$MeasurementType = [string]$runMetadata.measurement_type
$MeasurementId = [string]$runMetadata.measurement_id
$isControlledEncryptionPreventionExport = ([string]$MeasurementType).IndexOf("Controlled encryption prevention", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
    ($runMetadata -and (Get-ObjectValue $runMetadata "run_controlled_encryption_prevention") -eq $true)
$measurementScope = Get-CurrentMeasurementScope -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -MeasurementId $MeasurementId
$expectedReports = @(Get-ExpectedReportNames -MeasurementType $MeasurementType -Metadata $runMetadata)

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
        return Read-MeasurementExportReport $path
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

function Read-OptionalJsonPath {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        return Read-MeasurementExportReport $Path
    } catch {
        return $null
    }
}

function Test-JsonReportCanBeCopied {
    param([string]$Path, [string]$FileName)

    if (-not [string]::Equals([System.IO.Path]::GetExtension($FileName), ".json", [System.StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }
    return [bool](Read-MeasurementExportReport $Path)
}

function Copy-ReportFileIfDifferent {
    param(
        [string]$SourcePath,
        [string]$DestinationPath
    )

    if (-not (Test-Path -LiteralPath $SourcePath)) {
        return
    }

    # Legacy HTML/Markdown/CSV summaries have no verifiable row provenance.
    # Regenerate summaries and HTML; copy only validated JSON reports.
    if ([System.IO.Path]::GetExtension($SourcePath) -ne ".json" -or -not (Read-MeasurementExportReport $SourcePath)) { return }

    $sourceFullPath = [System.IO.Path]::GetFullPath($SourcePath)
    $destinationFullPath = [System.IO.Path]::GetFullPath($DestinationPath)
    if ([string]::Equals($sourceFullPath, $destinationFullPath, [System.StringComparison]::OrdinalIgnoreCase)) {
        return
    }

    # Copy the bytes that were validated and hashed, even if a live producer
    # replaces the source file during export.
    [System.IO.File]::WriteAllBytes($destinationFullPath, $script:measurementExportScope.bytes[$sourceFullPath])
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

if ([System.IO.Path]::GetFullPath($exportDirectory).TrimEnd('\') -ne [System.IO.Path]::GetFullPath($sourceDirectory).TrimEnd('\') -and
    (Test-Path -LiteralPath $exportDirectory) -and @(Get-ChildItem -LiteralPath $exportDirectory -Force).Count -gt 0) {
    throw "Choose an empty export directory so that reports from an earlier export cannot remain in the package."
}
New-Item -ItemType Directory -Force -Path $exportDirectory | Out-Null
$controlledEncryptionPreventionForCopy = Read-OptionalJsonPath (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json")
if ($controlledEncryptionPreventionForCopy) {
    $isControlledEncryptionPreventionExport = $true
}

$filesToCopy = @(
    "health_status.json",
    "measurement_shutdown.json",
    "logger_diagnostics.json",
    "isolated_lab_enforcement_report.json",
    "test_evaluation_report.json",
    "detection_report.json",
    "alert_report.json",
    "response_report.json",
    "silrad_ml_decision_report.json",
    "silrad_process_window_report.json",
    "sysmon_event_coverage_report.json",
    "sysmon_silrad_readiness_report.json",
    "safe_worker_silrad_feature_gap_report.json",
    "controlled_encryption_restore_report.json",
    "controlled_encryption_prevention_report.json",
    "advanced_ransomware_like_report.json",
    "controlled_termination_report.json",
    "benign_baseline_report.json",
    "silrad_model_verification_report.json",
    "file_activity_model_comparison_report.json",
    "file_activity_model_holdout_report.json"
)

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
    } elseif ($expectedReports -contains $fileName) {
        $missingFiles.Add($fileName)
    }
}

if ($isControlledEncryptionPreventionExport -and $controlledEncryptionPreventionForCopy) {
    Write-ControlledEncryptionPreventionSummaries -PreventionReport $controlledEncryptionPreventionForCopy
}

$metadataPath = Join-Path $sourceDirectory "run_metadata.json"
Copy-ReportFileIfDifferent -SourcePath $metadataPath -DestinationPath (Join-Path $exportDirectory "run_metadata.json")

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
$fileActivityComparison = Read-OptionalJson -Directory $sourceDirectory -FileName "file_activity_model_comparison_report.json"
$controlledTermination = Read-OptionalJson -Directory $sourceDirectory -FileName "controlled_termination_report.json"
$controlledEncryptionPrevention = Read-OptionalJsonPath (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json")
$metadata = Read-OptionalJson -Directory $sourceDirectory -FileName "run_metadata.json"
$profileMetadata = Read-OptionalJson -Directory $sourceDirectory -FileName "profile_measurement_metadata.json"
$measurementContext = Read-OptionalJson -Directory $sourceDirectory -FileName "current_measurement_context.json"
# Missing reports stay missing; shared live logs cannot supply archive results.
$testReport = Update-TestReportAggregateScenarioFields `
    -TestReport $testReport `
    -SilradProcessWindowReport $silradProcessWindowReport `
    -AdvancedRansomwareLikeReport $advancedRansomwareLikeReport `
    -IsolatedLabEnforcementReport $isolatedLabEnforcementReport `
    -ControlledEncryptionPreventionReport $controlledEncryptionPrevention
$benignBaseline = Get-CurrentMeasurementReportOrNull `
    -Report $benignBaseline `
    -Scope $measurementScope `
    -MeasurementTypeMatch "Benign baseline"
$controlledTermination = Get-CurrentMeasurementReportOrNull `
    -Report $controlledTermination `
    -Scope $measurementScope `
    -MeasurementTypeMatch "Controlled termination"
$fileActivityHoldout = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_holdout_report.json")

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

$measurementStatus = if ($runMetadata -and $runMetadata.status) { [string]$runMetadata.status } else { "unknown" }
$measurementStartedAt = if ($runMetadata -and $runMetadata.started_at) { Format-HumanLocalDateTime $runMetadata.started_at } else { "unknown" }
$measurementFinishedAt = if ($runMetadata -and $runMetadata.finished_at) { Format-HumanLocalDateTime $runMetadata.finished_at } else { "unknown" }
$measurementDuration = if ($runMetadata -and $null -ne $runMetadata.duration_seconds) { "$($runMetadata.duration_seconds)s" } else { "unknown" }

# Build the human-readable summary from the same validated snapshots as the HTML.
# Each section is optional. Unknown values never imply zero alerts or a successful test.
$summary = [System.Collections.Generic.List[string]]::new()
function Add-MeasurementSection {
    param([string]$Title, [System.Collections.IDictionary]$Values)
    $lines = foreach ($key in $Values.Keys) {
        $value = $Values[$key]
        if ($null -eq $value -or [string]::IsNullOrWhiteSpace([string]$value)) { continue }
        if ($value -is [bool]) { $value = if ($value) { "igen" } else { "nem" } }
        if ($value -is [double]) { $value = $value.ToString("0.####", [cultureinfo]"hu-HU") }
        "- $key – $value"
    }
    if ($lines) {
        $summary.Add("## $Title")
        $summary.Add("")
        foreach ($line in $lines) { $summary.Add($line) }
        $summary.Add("")
    }
}

$exportQuality = Get-MeasurementExportQuality -Metadata $runMetadata -TestReport $testReport
$summary.Add("# $(if ($MeasurementName) { $MeasurementName } else { $MeasurementId })")
$summary.Add("")
if ($runMetadata.reconstructed_from_existing_logs) {
    $summary.Add("Újraértékelés a mérés eredeti naplóiból.")
    $summary.Add("")
}
$offlineHoldout = $runMetadata.mode -eq "holdout_evaluation"
Add-MeasurementSection "Mérés" ([ordered]@{
    "Azonosító" = $MeasurementId
    "Mód" = $MeasurementType
    "Profil" = if (-not $offlineHoldout) { $activeProfile }
    "DryRun" = if (-not $offlineHoldout) { $dryRun }
    "Holdout forrása" = if ($offlineHoldout) { $runMetadata.holdout_source }
    "Állapot" = $measurementStatus
    "Kezdés" = $measurementStartedAt
    "Befejezés" = $measurementFinishedAt
    "Időtartam" = $measurementDuration
    "Adatminőség" = $exportQuality.status
    "Döntések a teljes mérésben" = $detection.total_decisions
    "Sysmon-események" = $sysmonCoverageReport.total_sysmon_events_seen
    "Sysmon-készültség" = $sysmonReadinessReport.readiness_status
})
foreach ($reason in $exportQuality.reasons) { $summary.Add("- $reason") }
if ($exportQuality.reasons.Count) { $summary.Add("") }
if ($testReport.scenario_results) {
    Add-MeasurementSection "Tesztforgatókönyvek" ([ordered]@{
        "Összes forgatókönyv" = $testReport.total_scenarios
        "Sikeres" = $testReport.passed_scenarios
        "Részleges" = $testReport.partial_scenarios
        "Sikertelen" = $testReport.failed_scenarios
        "Nem értékelhető" = $testReport.inconclusive_scenarios
    })
    $summary.Add("| Forgatókönyv | Engedélyezés | Figyelmeztetés | Blokkolási döntés | Eredmény |")
    $summary.Add("|---|---:|---:|---:|---|")
    foreach ($row in $testReport.scenario_results) {
        $summary.Add("| $($row.scenario) | $(Format-Value $row.allow_count) | $(Format-Value $row.warn_count) | $(Format-Value $row.block_count) | $($row.evaluation_status) |")
    }
    $summary.Add("")
}
if ($fileActivityHoldout) {
    Add-MeasurementSection "Fájlműveleti modell – holdout" ([ordered]@{
        "Értékelt ablakok" = $fileActivityHoldout.rows
        "Jóindulatú" = $fileActivityHoldout.benign_rows
        "Gyanús" = $fileActivityHoldout.suspicious_rows
        "Küszöb" = $fileActivityHoldout.threshold
        "Helyes döntések aránya" = $fileActivityHoldout.accuracy
        "Precizitás" = $fileActivityHoldout.precision
        "Felismerési arány" = $fileActivityHoldout.recall
        "F1" = $fileActivityHoldout.f1_score
        "Téves pozitív" = $fileActivityHoldout.false_positive_count
        "Téves negatív" = $fileActivityHoldout.false_negative_count
        "Közös futásazonosítók az elérhető tanítási naplóval" = $fileActivityHoldout.train_holdout_run_id_overlap_count
        "Átfedésvizsgálat" = $fileActivityHoldout.possible_holdout_leakage_warning
        "CSV SHA-256" = $fileActivityHoldout.holdout_sha256
    })
}
if ($silradDecisionReport) {
    $modelName = Get-SilradReportModelName $silradDecisionReport
    Add-MeasurementSection "Modell a teljes mérésben" ([ordered]@{
        "Modell" = $modelName
        "Modell SHA-256" = $silradDecisionReport.model_sha256
        "Jellemzők száma" = $silradDecisionReport.feature_count
        "API" = $silradDecisionReport.rest_endpoint
        "Döntési mód" = $silradDecisionReport.decision_mode
        "Figyelmeztetési küszöb" = $silradDecisionReport.warn_threshold
        "Blokkolási küszöb" = $silradDecisionReport.block_threshold
        "Értékelt bemenetek" = $silradDecisionReport.total_ml_decisions
        "Sikertelen pontozások" = $silradDecisionReport.unavailable_predictions
        "Engedélyezés" = $silradDecisionReport.ml_allow_count
        "Figyelmeztetés" = $silradDecisionReport.ml_warn_count
        "Blokkolási javaslat" = $silradDecisionReport.ml_block_count
        "Legnagyobb pontszám" = if ($silradDecisionReport.total_ml_decisions) { $silradDecisionReport.max_ml_probability }
    })
    if ($silradDecisionReport.total_ml_decisions -eq 0) {
        $summary.Add("A mérésben nem született értékelhető modelldöntés.")
        $summary.Add("")
    }
    if ($silradDecisionReport.total_safeworker_ml_decisions -or $advancedRansomwareLikeReport -or $controlledEncryptionPrevention) {
        Add-MeasurementSection "SafeWorker modelldöntései" ([ordered]@{
            "Értékelt bemenetek" = $silradDecisionReport.total_safeworker_ml_decisions
            "Engedélyezés" = $silradDecisionReport.safeworker_ml_allow_count
            "Figyelmeztetés" = $silradDecisionReport.safeworker_ml_warn_count
            "Blokkolási javaslat" = $silradDecisionReport.safeworker_ml_block_count
            "Legnagyobb pontszám" = if ($silradDecisionReport.total_safeworker_ml_decisions) { $silradDecisionReport.max_safeworker_ml_probability }
        })
    }
}
if ($silradProcessWindowReport.total_windows) {
    Add-MeasurementSection "Időablakos összesítés a teljes mérésben" ([ordered]@{
        "Ablakok" = $silradProcessWindowReport.total_windows
        "Engedélyezés" = $silradProcessWindowReport.allow_windows
        "Figyelmeztetés" = $silradProcessWindowReport.warn_windows
        "Blokkolási döntés" = $silradProcessWindowReport.block_windows
    })
}
Add-MeasurementSection "Riasztások és válaszok" ([ordered]@{
    "Riasztások" = $alert.alert_count
    "Folyamathoz rendelt riasztások" = $alert.attributed_alerts_count
    "Összes válaszművelet" = $response.total_response_actions
    "Szimulált válaszok" = $response.dry_run_actions
    "Tényleges beavatkozási kísérletek" = $response.attempted_real_actions
    "Igazolt leállítások" = $response.successful_test_terminations
    "Elutasított kérések" = $response.denied_terminations
})
if ($controlledTermination) {
    Add-MeasurementSection "Tesztfolyamat leállítása" ([ordered]@{
        "SafeWorker PID" = $controlledTermination.worker_process_id
        "Kísérlet" = $controlledTermination.controlled_termination_attempted
        "Igazolt leállítás" = $controlledTermination.controlled_termination_successful
        "Válasz" = $controlledTermination.real_action_result
    })
}
if ($advancedRansomwareLikeReport -or $controlledEncryptionPrevention) {
    $workload = if ($controlledEncryptionPrevention) { $controlledEncryptionPrevention } else { $advancedRansomwareLikeReport }
    Add-MeasurementSection "Szimuláció és beavatkozás" ([ordered]@{
        "SafeWorker PID" = $workload.worker_process_id
        "Tervezett fájlok" = $workload.files_planned
        "Titkosított fájlok" = $workload.files_encrypted
        "Időablakos blokkolási döntés" = $workload.aggregate_block_observed
        "Igazolt időablakos beavatkozás" = $workload.aggregate_block_action_successful
        "Döntés forrása" = $workload.final_decision_source
        "Az első figyelmeztetésig titkosított fájlok" = if ($workload.first_warn_at) { $workload.files_encrypted_before_first_warn }
        "Az első blokkolási döntésig titkosított fájlok" = if ($workload.first_block_at) { $workload.files_encrypted_before_first_block }
        "Leállítás előtt titkosított fájlok" = if ($workload.controlled_termination_successful -or $workload.aggregate_block_action_successful) { $workload.files_encrypted_before_termination }
        "Fájlszámcél a leállításig" = $workload.prevention_target_files_before_termination
        "Válaszidő az időablakos döntéstől (ms)" = $workload.aggregate_response_latency_ms
        "Megelőzési feltételek teljesültek" = $workload.prevention_successful
        "Fájlszámcél teljesült" = $workload.prevention_target_met
        "A szimulátor által visszaállított fájlok" = $workload.files_restored
        "A szimulátor helyreállítása sikeres" = $workload.restore_successful
    })
}
if ($benignBaseline) {
    Add-MeasurementSection "Jóindulatú tesztek" ([ordered]@{
        "Forgatókönyvek" = $benignBaseline.total_benign_scenarios
        "Téves figyelmeztetések" = $benignBaseline.false_positive_warnings
        "Téves blokkolási döntések" = $benignBaseline.false_positive_blocks
    })
}
if ($fileActivityComparison.model_available_count -gt 0) {
    Add-MeasurementSection "Fájlműveleti modell és heurisztika" ([ordered]@{
        "Egyező döntések" = $fileActivityComparison.agreement_count
        "Eltérő döntések" = $fileActivityComparison.disagreement_count
    })
}
if ($missingFiles.Count) {
    $summary.Add("## Hiányzó riportok")
    $summary.Add("")
    foreach ($missing in $missingFiles) { $summary.Add("- $missing") }
}


$summaryPath = Join-Path $exportDirectory "thesis_measurement_summary.md"
$summary | Set-Content -LiteralPath $summaryPath -Encoding UTF8
Write-MeasurementExportManifest -Path (Join-Path $exportDirectory "export_manifest.json")

$dashboardPath = Join-Path $exportDirectory "dashboard.html"
& (Join-Path $PSScriptRoot "export_dashboard.ps1") -InputDirectory $sourceDirectory -OutputFile $dashboardPath -Quiet
Write-MeasurementExportManifest -Path (Join-Path $exportDirectory "export_manifest.json")
$thesisExportStopwatch.Stop()
$thesisDurationSeconds = [math]::Round($thesisExportStopwatch.Elapsed.TotalSeconds, 3)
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
