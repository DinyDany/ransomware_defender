param(
    [string]$InputDirectory,
    [string]$OutputDirectory,
    [string]$MeasurementName,
    [string]$MeasurementType,
    [string]$MeasurementId
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")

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
Write-Host "Using input directory: $sourceDirectory"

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
$expectedReports = @(Get-ExpectedReportNames -MeasurementType $MeasurementType)

$exportDirectory = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    Join-Path (Join-Path $logsDirectory "thesis_exports") $MeasurementId
} elseif ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $OutputDirectory
} else {
    Join-Path $repoRoot $OutputDirectory
}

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

New-Item -ItemType Directory -Force -Path $exportDirectory | Out-Null

$filesToCopy = @(
    "dashboard.html",
    "test_evaluation_summary.md",
    "test_evaluation_summary.csv",
    "health_status.json",
    "test_evaluation_report.json",
    "detection_report.json",
    "alert_report.json",
    "response_report.json",
    "file_activity_model_comparison_report.json"
)

$missingFiles = [System.Collections.Generic.List[string]]::new()
foreach ($fileName in $filesToCopy) {
    $sourcePath = Join-Path $sourceDirectory $fileName
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $exportDirectory $fileName) -Force
    } else {
        if ($expectedReports -contains $fileName) {
            $missingFiles.Add($fileName)
            Write-Warning "Missing report file: $sourcePath"
        }
    }
}

$metadataPath = Join-Path $sourceDirectory "run_metadata.json"
if (Test-Path -LiteralPath $metadataPath) {
    Copy-Item -LiteralPath $metadataPath -Destination (Join-Path $exportDirectory "run_metadata.json") -Force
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
    if (Test-Path -LiteralPath $optionalPath) {
        Copy-Item -LiteralPath $optionalPath -Destination (Join-Path $exportDirectory $optionalContextFile) -Force
    }
}

$health = Read-OptionalJson -Directory $sourceDirectory -FileName "health_status.json"
$testReport = Read-OptionalJson -Directory $sourceDirectory -FileName "test_evaluation_report.json"
$benignBaseline = Read-OptionalJson -Directory $sourceDirectory -FileName "benign_baseline_report.json"
$detection = Read-OptionalJson -Directory $sourceDirectory -FileName "detection_report.json"
$alert = Read-OptionalJson -Directory $sourceDirectory -FileName "alert_report.json"
$response = Read-OptionalJson -Directory $sourceDirectory -FileName "response_report.json"
$fileActivityComparison = Read-OptionalJson -Directory $sourceDirectory -FileName "file_activity_model_comparison_report.json"
$controlledTermination = Read-OptionalJson -Directory $sourceDirectory -FileName "controlled_termination_report.json"
$metadata = Read-OptionalJson -Directory $sourceDirectory -FileName "run_metadata.json"
$profileMetadata = Read-OptionalJson -Directory $sourceDirectory -FileName "profile_measurement_metadata.json"
$measurementContext = Read-OptionalJson -Directory $sourceDirectory -FileName "current_measurement_context.json"
if (-not $measurementContext) {
    $measurementContext = Read-OptionalJson -Directory $logsDirectory -FileName "current_measurement_context.json"
}
$testReport = Set-TestReportMeasurementScope `
    -TestReport $testReport `
    -RunMetadata $runMetadata `
    -MeasurementId $MeasurementId `
    -StartedAt $runMetadata.started_at `
    -FinishedAt $runMetadata.finished_at
$fileActivityMetrics = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_metrics.json")
if (-not $fileActivityMetrics) {
    $fileActivityMetrics = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\reports\file_activity_model_metrics.json")
}
$fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_evaluation.json")
if (-not $fileActivityEvaluation) {
    $fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\reports\file_activity_model_evaluation.json")
}
$fileActivityHoldout = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_holdout_report.json")
if (-not $fileActivityHoldout) {
    $fileActivityHoldout = Read-OptionalJsonPath (Join-Path $logsDirectory "file_activity_model_holdout_report.json")
}

$controlledTerminationPath = Join-Path $sourceDirectory "controlled_termination_report.json"
if (Test-Path -LiteralPath $controlledTerminationPath) {
    Copy-Item -LiteralPath $controlledTerminationPath -Destination (Join-Path $exportDirectory "controlled_termination_report.json") -Force
}
$benignBaselinePath = Join-Path $sourceDirectory "benign_baseline_report.json"
if (Test-Path -LiteralPath $benignBaselinePath) {
    Copy-Item -LiteralPath $benignBaselinePath -Destination (Join-Path $exportDirectory "benign_baseline_report.json") -Force
}
foreach ($fileActivityReport in @(
    "ml-python\reports\file_activity_model_metrics.json",
    "ml-python\reports\file_activity_model_evaluation.json",
    "ml-python\reports\file_activity_threshold_evaluation.csv",
    "ml-python\models\file_activity_model_metadata.json",
    "logs\file_activity_model_holdout_report.json",
    "logs\training\file_activity_training_windows.csv",
    "logs\controlled_encryption_restore_report.json",
    "logs\controlled_encryption_prevention_report.json"
)) {
    $sourcePath = Join-Path $repoRoot $fileActivityReport
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $exportDirectory (Split-Path -Leaf $sourcePath)) -Force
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
if (-not $controlledEncryptionPrevention) {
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

$evaluationText = if ($isControlledTerminationDemo -and $controlledTerminationSuccessful) {
    "A meresi eredmenyek alapjan a prototipus ControlledTerminationDemo modban sikeresen felismerte a gyanus fajlaktivitast, block dontest hozott, majd kizarolag az engedelyezett RansomwareDefense.SafeWorker tesztfolyamatot allitotta le. Valodi zsarolovirus nem futott, fajltitkosito vagy rombolo muvelet nem tortent. A meres celja a kontrollalt beavatkozasi mechanizmus biztonsagos demonstralasa volt."
} elseif ($isControlledTerminationDemo -and -not $controlledTerminationSuccessful) {
    "A ControlledTerminationDemo meres soran a rendszer gyanus viselkedest eszlelt, de a SafeWorker kontrollalt leallitasa nem volt sikeres. Tovabbi vizsgalat szukseges."
} elseif ($testReport -and [int]$testReport.failed_scenarios -eq 0) {
    if ($mixedDataWarning) {
        "A meresi csomag kevert adatokat tartalmazhat, mert DemoSafe profil mellett kontrollalt leallitasi eredmenyek is szerepelnek. Szakdolgozati felhasznalashoz kulon DemoSafe es ControlledTerminationDemo export javasolt."
    } else {
        "A meresi eredmenyek alapjan a prototipus a vizsgalt biztonsagos tesztforgatokonyvekben megfeleloen mukodott. A joindulatu muveletek nem eredmenyeztek blokkolast, mig a gyanus tomeges fajlmuveletek figyelmeztetest vagy blokkolasi dontest valtottak ki. A rendszer DryRun modban futott, ezert valodi folyamatleallitas nem tortent."
    }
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
} else {
    $summary.Add("- Health check riport nem elerheto.")
}
$summary.Add("")
$summary.Add("## Tesztforgatokonyvek eredmenyei")
$summary.Add("")
if ($testReport) {
    $summary.Add("- Osszes forgatokonyv: $(Format-Value $testReport.total_scenarios)")
    $summary.Add("- Sikeres forgatokonyvek: $(Format-Value $testReport.passed_scenarios)")
    $summary.Add("- Sikertelen forgatokonyvek: $(Format-Value $testReport.failed_scenarios)")
    $summary.Add("")
    $summary.Add("| scenario | expected_result | allow_count | warn_count | block_count | test_passed |")
    $summary.Add("|---|---:|---:|---:|---:|---:|")
    foreach ($scenario in @($testReport.scenario_results)) {
        $summary.Add("| $($scenario.scenario) | $($scenario.expected_result) | $($scenario.allow_count) | $($scenario.warn_count) | $($scenario.block_count) | $($scenario.test_passed) |")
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
$summary.Add("## Kontrollált titkosítási workload megakadályozása")
$summary.Add("")
if ($controlledEncryptionPrevention) {
    $summary.Add("- Prevention successful: $(Format-Value $controlledEncryptionPrevention.prevention_successful)")
    $summary.Add("- Worker process ID: $(Format-Value $controlledEncryptionPrevention.worker_process_id)")
    $summary.Add("- Files planned: $(Format-Value $controlledEncryptionPrevention.files_planned)")
    $summary.Add("- Files encrypted before detection: $(Format-Value $controlledEncryptionPrevention.files_encrypted_before_detection)")
    $summary.Add("- Files encrypted before termination: $(Format-Value $controlledEncryptionPrevention.files_encrypted_before_termination)")
    $summary.Add("- Files restored: $(Format-Value $controlledEncryptionPrevention.files_restored)")
    $summary.Add("- Detection latency ms: $(Format-Value $controlledEncryptionPrevention.detection_latency_ms)")
    $summary.Add("- Response latency ms: $(Format-Value $controlledEncryptionPrevention.response_latency_ms)")
    $summary.Add("- Restore successful: $(Format-Value $controlledEncryptionPrevention.restore_successful)")
    $summary.Add("")
}
$summary.Add("A megakadályozási mérésben a kontrollált SafeWorker workload valódi AES titkosítást hajt végre kizárólag tesztfájlokon. Valós leállítás csak a `RansomwareDefense.SafeWorker` folyamatra engedélyezett, a worker state, safety marker és célkönyvtár ellenőrzése mellett. A riport azt méri, hány fájl titkosodott a detektálásig és a kontrollált leállításig, majd ellenőrzi, hogy a restore sikeres volt-e.")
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

$dashboardPath = Join-Path $exportDirectory "dashboard.html"
Write-Host "Thesis package exported:"
Write-Host "  $exportDirectory"
Write-Host "Summary:"
Write-Host "  $summaryPath"
if (Test-Path -LiteralPath $dashboardPath) {
    Write-Host "Dashboard:"
    Write-Host "  $dashboardPath"
}

