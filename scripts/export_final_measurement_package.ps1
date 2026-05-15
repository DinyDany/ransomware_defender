param(
    [string]$MeasurementName,
    [string]$InputDirectory,
    [string]$OutputRoot
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")

$sourceDirectory = if ([string]::IsNullOrWhiteSpace($InputDirectory)) {
    $logsDirectory
} elseif ([System.IO.Path]::IsPathRooted($InputDirectory)) {
    $InputDirectory
} else {
    Join-Path $repoRoot $InputDirectory
}

$finalRoot = if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    Join-Path $logsDirectory "final_measurements"
} elseif ([System.IO.Path]::IsPathRooted($OutputRoot)) {
    $OutputRoot
} else {
    Join-Path $repoRoot $OutputRoot
}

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

function Format-Value {
    param($Value)

    if ($null -eq $Value) {
        return "n/a"
    }

    return [string]$Value
}

function Get-PropertyValue {
    param($Object, [string]$Name, $DefaultValue = $null)

    if ($null -eq $Object) {
        return $DefaultValue
    }

    if ($Object.PSObject.Properties.Name -contains $Name) {
        return $Object.$Name
    }

    return $DefaultValue
}

function Copy-IfExists {
    param(
        [string]$SourcePath,
        [string]$DestinationDirectory,
        [string]$DestinationName = $null
    )

    if (-not (Test-Path -LiteralPath $SourcePath)) {
        return $false
    }

    $name = if ([string]::IsNullOrWhiteSpace($DestinationName)) {
        Split-Path -Leaf $SourcePath
    } else {
        $DestinationName
    }

    Copy-Item -LiteralPath $SourcePath -Destination (Join-Path $DestinationDirectory $name) -Force
    return $true
}

function Get-LatestThesisExportDirectory {
    param([string]$BaseDirectory)

    $candidateRoot = Join-Path $BaseDirectory "thesis_exports"
    if (-not (Test-Path -LiteralPath $candidateRoot)) {
        return $null
    }

    $latest = Get-ChildItem -LiteralPath $candidateRoot -Directory |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1

    if ($latest) {
        return $latest.FullName
    }

    return $null
}

function Get-ProfileFolderName {
    param([string]$Profile)

    if ([string]::Equals($Profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase)) {
        return "DemoSafe"
    }

    if ([string]::Equals($Profile, "ControlledTerminationDemo", [StringComparison]::OrdinalIgnoreCase)) {
        return "ControlledTerminationDemo"
    }

    return "OtherProfile"
}

function Get-MeasurementType {
    param(
        [string]$Profile,
        $ControlledTermination,
        $BenignBaseline,
        $FileActivityMetrics,
        $Response
    )

    $hasControlledData = $ControlledTermination -or
        ($Response -and $null -ne $Response.successful_test_terminations -and [int]$Response.successful_test_terminations -gt 0) -or
        ($Response -and $null -ne $Response.real_actions -and [int]$Response.real_actions -gt 0)

    if ([string]::Equals($Profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase) -and $hasControlledData) {
        return "Mixed/stale measurement data"
    }

    if ([string]::Equals($Profile, "ControlledTerminationDemo", [StringComparison]::OrdinalIgnoreCase) -and $ControlledTermination) {
        return "Controlled termination demo"
    }

    if ([string]::Equals($Profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase) -and $BenignBaseline) {
        return "Benign baseline"
    }

    if ($FileActivityMetrics) {
        return "File activity ML training/evaluation"
    }

    if ([string]::Equals($Profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase)) {
        return "DemoSafe safe test"
    }

    return "Unknown/mixed measurement"
}

$health = Read-OptionalJson (Join-Path $sourceDirectory "health_status.json")
$testReport = Read-OptionalJson (Join-Path $sourceDirectory "test_evaluation_report.json")
$benignBaseline = Read-OptionalJson (Join-Path $sourceDirectory "benign_baseline_report.json")
$detection = Read-OptionalJson (Join-Path $sourceDirectory "detection_report.json")
$alert = Read-OptionalJson (Join-Path $sourceDirectory "alert_report.json")
$response = Read-OptionalJson (Join-Path $sourceDirectory "response_report.json")
$fileActivityComparison = Read-OptionalJson (Join-Path $sourceDirectory "file_activity_model_comparison_report.json")
$controlledTermination = Read-OptionalJson (Join-Path $sourceDirectory "controlled_termination_report.json")
$fileActivityMetrics = Read-OptionalJson (Join-Path $repoRoot "ml-python\reports\file_activity_model_metrics.json")
$fileActivityEvaluation = Read-OptionalJson (Join-Path $repoRoot "ml-python\reports\file_activity_model_evaluation.json")
$fileActivityHoldout = Read-OptionalJson (Join-Path $sourceDirectory "file_activity_model_holdout_report.json")
if (-not $fileActivityHoldout) {
    $fileActivityHoldout = Read-OptionalJson (Join-Path $logsDirectory "file_activity_model_holdout_report.json")
}

$runMetadata = Get-MeasurementMetadata `
    -SourceDirectory $sourceDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $MeasurementName `
    -CreateIfMissing
if ([string]::IsNullOrWhiteSpace($MeasurementName)) {
    $MeasurementName = [string]$runMetadata.measurement_id
}

$activeProfile = if ($health -and $health.active_profile) {
    [string]$health.active_profile
} elseif ($controlledTermination -and $controlledTermination.active_profile) {
    [string]$controlledTermination.active_profile
} elseif ($detection -and $detection.active_profile) {
    [string]$detection.active_profile
} elseif ($response -and $response.active_profile) {
    [string]$response.active_profile
} else {
    "unknown"
}

$profileFolderName = Get-ProfileFolderName $activeProfile
$measurementType = Get-MeasurementType `
    -Profile $activeProfile `
    -ControlledTermination $controlledTermination `
    -BenignBaseline $benignBaseline `
    -FileActivityMetrics $fileActivityMetrics `
    -Response $response
$containsControlledTerminationData = [bool]($controlledTermination -or ($response -and $null -ne $response.successful_test_terminations -and [int]$response.successful_test_terminations -gt 0) -or ($response -and $null -ne $response.real_actions -and [int]$response.real_actions -gt 0))
$containsBenignBaselineData = [bool]$benignBaseline
$containsFileActivityMlMetrics = [bool]($fileActivityMetrics -or $fileActivityEvaluation)
$mixedDataWarning = [string]::Equals($activeProfile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase) -and $containsControlledTerminationData
$measurementDirectory = Join-Path $finalRoot $MeasurementName
$profileDirectory = Join-Path $measurementDirectory $profileFolderName
New-Item -ItemType Directory -Force -Path $profileDirectory | Out-Null
$copiedFiles = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

$copyFiles = @(
    "dashboard.html",
    "test_evaluation_summary.md",
    "test_evaluation_summary.csv",
    "thesis_measurement_summary.md",
    "health_status.json",
    "test_evaluation_report.json",
    "detection_report.json",
    "alert_report.json",
    "response_report.json",
    "file_activity_model_comparison_report.json",
    "file_activity_model_holdout_report.json",
    "controlled_termination_report.json",
    "controlled_worker_state.json",
    "current_measurement_context.json",
    "events.jsonl",
    "alerts.jsonl",
    "response_actions.jsonl"
)

$missingFiles = [System.Collections.Generic.List[string]]::new()
foreach ($fileName in $copyFiles) {
    $sourcePath = Join-Path $sourceDirectory $fileName
    if (Copy-IfExists -SourcePath $sourcePath -DestinationDirectory $profileDirectory) {
        [void]$copiedFiles.Add($fileName)
    } else {
        $missingFiles.Add($fileName)
    }
}

$benignBaselineSourcePath = Join-Path $sourceDirectory "benign_baseline_report.json"
if (Copy-IfExists -SourcePath $benignBaselineSourcePath -DestinationDirectory $profileDirectory) {
    [void]$copiedFiles.Add("benign_baseline_report.json")
}

foreach ($fileActivityReport in @(
    "ml-python\reports\file_activity_model_metrics.json",
    "ml-python\reports\file_activity_model_evaluation.json",
    "ml-python\reports\file_activity_threshold_evaluation.csv",
    "ml-python\models\file_activity_model_metadata.json",
    "logs\file_activity_model_holdout_report.json",
    "logs\training\file_activity_training_windows.csv"
)) {
    $sourcePath = Join-Path $repoRoot $fileActivityReport
    if (Test-Path -LiteralPath $sourcePath) {
        Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $profileDirectory (Split-Path -Leaf $sourcePath)) -Force
    }
}

$latestThesisDirectory = Get-LatestThesisExportDirectory $sourceDirectory
if ($latestThesisDirectory) {
    foreach ($fileName in @("dashboard.html", "test_evaluation_summary.md", "test_evaluation_summary.csv", "thesis_measurement_summary.md")) {
        $sourcePath = Join-Path $latestThesisDirectory $fileName
        if (Test-Path -LiteralPath $sourcePath) {
            Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $profileDirectory $fileName) -Force
            [void]$copiedFiles.Add($fileName)
        }
    }
}

$dryRun = if ($health -and $null -ne $health.dry_run) {
    [bool]$health.dry_run
} else {
    $null
}

$metadata = [ordered]@{
    measurement_name = $runMetadata.measurement_name
    measurement_type = $measurementType
    measurement_id = $runMetadata.measurement_id
    generated_at = (Get-Date).ToUniversalTime().ToString("o")
    exported_at = (Get-Date).ToUniversalTime().ToString("o")
    active_profile = $activeProfile
    dry_run = $dryRun
    total_scenarios = if ($testReport -and $null -ne $testReport.total_scenarios) { [int]$testReport.total_scenarios } else { 0 }
    passed_scenarios = if ($testReport -and $null -ne $testReport.passed_scenarios) { [int]$testReport.passed_scenarios } else { 0 }
    failed_scenarios = if ($testReport -and $null -ne $testReport.failed_scenarios) { [int]$testReport.failed_scenarios } else { 0 }
    benign_total_scenarios = if ($benignBaseline -and $null -ne $benignBaseline.total_benign_scenarios) { [int]$benignBaseline.total_benign_scenarios } else { 0 }
    benign_failed_scenarios = if ($benignBaseline -and $null -ne $benignBaseline.failed_benign_scenarios) { [int]$benignBaseline.failed_benign_scenarios } else { 0 }
    false_positive_blocks = if ($benignBaseline -and $null -ne $benignBaseline.false_positive_blocks) { [int]$benignBaseline.false_positive_blocks } else { 0 }
    false_positive_warnings = if ($benignBaseline -and $null -ne $benignBaseline.false_positive_warnings) { [int]$benignBaseline.false_positive_warnings } else { 0 }
    file_activity_training_rows = if ($fileActivityMetrics -and $null -ne $fileActivityMetrics.total_rows) { [int]$fileActivityMetrics.total_rows } else { 0 }
    file_activity_model_accuracy = if ($fileActivityEvaluation -and $null -ne $fileActivityEvaluation.accuracy) { [double]$fileActivityEvaluation.accuracy } elseif ($fileActivityMetrics -and $null -ne $fileActivityMetrics.accuracy) { [double]$fileActivityMetrics.accuracy } else { $null }
    file_activity_model_split_strategy = if ($fileActivityEvaluation -and $fileActivityEvaluation.split_strategy) { [string]$fileActivityEvaluation.split_strategy } elseif ($fileActivityMetrics -and $fileActivityMetrics.split_strategy) { [string]$fileActivityMetrics.split_strategy } else { "n/a" }
    file_activity_model_group_column = if ($fileActivityEvaluation -and $fileActivityEvaluation.group_column) { [string]$fileActivityEvaluation.group_column } elseif ($fileActivityMetrics -and $fileActivityMetrics.group_column) { [string]$fileActivityMetrics.group_column } else { "n/a" }
    file_activity_model_possible_leakage_warning = if ($fileActivityEvaluation -and $fileActivityEvaluation.possible_leakage_warning) { [string]$fileActivityEvaluation.possible_leakage_warning } elseif ($fileActivityMetrics -and $fileActivityMetrics.possible_leakage_warning) { [string]$fileActivityMetrics.possible_leakage_warning } else { $null }
    file_activity_holdout_rows = if ($fileActivityHoldout -and $null -ne $fileActivityHoldout.rows) { [int]$fileActivityHoldout.rows } else { 0 }
    file_activity_holdout_accuracy = if ($fileActivityHoldout -and $null -ne $fileActivityHoldout.accuracy) { [double]$fileActivityHoldout.accuracy } else { $null }
    file_activity_model_available_count = if ($fileActivityComparison -and $null -ne $fileActivityComparison.model_available_count) { [int]$fileActivityComparison.model_available_count } else { 0 }
    file_activity_model_agreement_count = if ($fileActivityComparison -and $null -ne $fileActivityComparison.agreement_count) { [int]$fileActivityComparison.agreement_count } else { 0 }
    file_activity_model_disagreement_count = if ($fileActivityComparison -and $null -ne $fileActivityComparison.disagreement_count) { [int]$fileActivityComparison.disagreement_count } else { 0 }
    real_actions = if ($response -and $null -ne $response.real_actions) { [int]$response.real_actions } else { 0 }
    successful_test_terminations = if ($response -and $null -ne $response.successful_test_terminations) { [int]$response.successful_test_terminations } else { 0 }
    controlled_termination_successful = if ($controlledTermination -and $null -ne $controlledTermination.controlled_termination_successful) { [bool]$controlledTermination.controlled_termination_successful } else { $false }
    source_directory = [System.IO.Path]::GetFullPath($sourceDirectory)
    export_directory = [System.IO.Path]::GetFullPath($profileDirectory)
    contains_controlled_termination_data = $containsControlledTerminationData
    contains_benign_baseline_data = $containsBenignBaselineData
    contains_file_activity_ml_metrics = $containsFileActivityMlMetrics
    mixed_data_warning = $mixedDataWarning
}

$metadataPath = Join-Path $profileDirectory "profile_measurement_metadata.json"
$metadata | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $metadataPath -Encoding UTF8

if ($profileFolderName -eq "DemoSafe" -and $metadata.real_actions -gt 0) {
    Write-Warning "DemoSafe measurement contains real_actions > 0. Verify that the input directory belongs to the intended profile."
}

if ($profileFolderName -eq "ControlledTerminationDemo" -and $controlledTermination -and $controlledTermination.denied_terminations -gt 0) {
    Write-Warning "ControlledTerminationDemo report contains denied terminations: $($controlledTermination.denied_terminations)"
}

function Read-ProfileMetadata {
    param([string]$MeasurementDirectory, [string]$ProfileFolder)

    $path = Join-Path (Join-Path $MeasurementDirectory $ProfileFolder) "profile_measurement_metadata.json"
    return Read-OptionalJson $path
}

$demoMetadata = Read-ProfileMetadata -MeasurementDirectory $measurementDirectory -ProfileFolder "DemoSafe"
$controlledMetadata = Read-ProfileMetadata -MeasurementDirectory $measurementDirectory -ProfileFolder "ControlledTerminationDemo"

$controlledReport = Read-OptionalJson (Join-Path (Join-Path $measurementDirectory "ControlledTerminationDemo") "controlled_termination_report.json")

$overview = [System.Collections.Generic.List[string]]::new()
$overview.Add("# Final Measurement Overview")
$overview.Add("")
$overview.Add("- Meres neve: $MeasurementName")
$overview.Add("- Export ideje: $(Format-HumanLocalDateTime (Get-Date).ToUniversalTime())")
$overview.Add("- Forras konyvtar: $([System.IO.Path]::GetFullPath($sourceDirectory))")
$overview.Add("- Export gyoker: $([System.IO.Path]::GetFullPath($measurementDirectory))")
$overview.Add("")
$overview.Add("## Biztonsagi megjegyzesek")
$overview.Add("")
$overview.Add("- Valodi ransomware nem futott, malware minta nem kerult letoltesre.")
$overview.Add("- A SafeSimulator es SafeWorker csak artalmatlan, szoveges tesztfajlokkal dolgozik.")
$overview.Add("- ControlledTerminationDemo csak a `RansomwareDefense.SafeWorker` tesztfolyamatra vonatkozik; altalanos folyamatleallitas nincs engedelyezve.")
$overview.Add("")
$overview.Add("## DemoSafe meres")
$overview.Add("")
if ($demoMetadata) {
    $overview.Add("- Statusz: elerheto")
    $overview.Add("- DryRun: $(Format-Value $demoMetadata.dry_run)")
    $overview.Add("- Valodi folyamatleallitas: nincs")
    $overview.Add("- Szenariok: $(Format-Value $demoMetadata.passed_scenarios) / $(Format-Value $demoMetadata.total_scenarios) sikeres")
    $overview.Add("- Sikertelen szenariok: $(Format-Value $demoMetadata.failed_scenarios)")
    if ([int]$demoMetadata.benign_total_scenarios -gt 0) {
        $overview.Add("- Joindulatu baseline: $($demoMetadata.benign_total_scenarios) szcenario, teves block: $($demoMetadata.false_positive_blocks), warning: $($demoMetadata.false_positive_warnings)")
    }
    if ([int]$demoMetadata.file_activity_training_rows -gt 0) {
        $overview.Add("- File activity ML training rows: $($demoMetadata.file_activity_training_rows), accuracy: $(Format-Value $demoMetadata.file_activity_model_accuracy)")
        $overview.Add("- File activity ML validation split: $(Format-Value $demoMetadata.file_activity_model_split_strategy), group column: $(Format-Value $demoMetadata.file_activity_model_group_column)")
        if ($demoMetadata.file_activity_model_possible_leakage_warning) {
            $overview.Add("- File activity ML leakage warning: $(Format-Value $demoMetadata.file_activity_model_possible_leakage_warning)")
        }
        if ([int]$demoMetadata.file_activity_holdout_rows -gt 0) {
            $overview.Add("- File activity holdout validation: rows: $($demoMetadata.file_activity_holdout_rows), accuracy: $(Format-Value $demoMetadata.file_activity_holdout_accuracy)")
        }
    }
    if ([int]$demoMetadata.file_activity_model_available_count -gt 0 -or [int]$demoMetadata.file_activity_model_disagreement_count -gt 0) {
        $overview.Add("- File activity ML comparison: modellel ertekelt dontesek: $($demoMetadata.file_activity_model_available_count), egyezes: $($demoMetadata.file_activity_model_agreement_count), elteres: $($demoMetadata.file_activity_model_disagreement_count)")
    }
    if ([int]$demoMetadata.real_actions -gt 0) {
        $overview.Add("- Figyelmeztetes: DemoSafe exportban `real_actions > 0` latszik, ez ellenorzest igenyel.")
    }
} else {
    $overview.Add("- Statusz: meg nincs exportalva ehhez a meresnevhez")
}
$overview.Add("")
$overview.Add("## ControlledTerminationDemo meres")
$overview.Add("")
if ($controlledMetadata) {
    $overview.Add("- Statusz: elerheto")
    $overview.Add("- DryRun: $(Format-Value $controlledMetadata.dry_run)")
    $overview.Add("- Csak SafeWorker leallitas engedelyezett: igen")
    $overview.Add("- Controlled termination successful: $(Format-Value $controlledMetadata.controlled_termination_successful)")
    $overview.Add("- Successful test terminations: $(Format-Value $controlledMetadata.successful_test_terminations)")
    $overview.Add("- Real actions: $(Format-Value $controlledMetadata.real_actions)")
    if ($controlledReport) {
        $overview.Add("- Real action result: $(Format-Value $controlledReport.real_action_result)")
        $overview.Add("- Target process name: $(Format-Value $controlledReport.worker_process_name)")
        $overview.Add("- Denied terminations: $(Format-Value $controlledReport.denied_terminations)")
    }
} else {
    $overview.Add("- Statusz: meg nincs exportalva ehhez a meresnevhez")
}
$overview.Add("")
$overview.Add("## Rovid ertekeles")
$overview.Add("")
if ($demoMetadata -and $controlledMetadata) {
    $overview.Add("A ketlepcsos meresi csomag mindket profilt tartalmazza. A DemoSafe meres a DryRun detektalasi es riportolasi kepesseget dokumentalja, a ControlledTerminationDemo pedig azt mutatja be, hogy a response engine szigoruan kontrollalt feltetelek mellett kizarolag a SafeWorker tesztfolyamatot kepes leallitani.")
} elseif ($demoMetadata) {
    $overview.Add("A csomag jelenleg a DemoSafe merest tartalmazza. Ez a DryRun detektalasi es riportolasi ag szakdolgozati bizonyiteka; a controlled termination meres kulon exportalando ugyanazzal a MeasurementName ertekkel.")
} elseif ($controlledMetadata) {
    $overview.Add("A csomag jelenleg a ControlledTerminationDemo merest tartalmazza. Ez a SafeWorker-only kontrollalt beavatkozasi demonstracio; a DemoSafe meres kulon exportalando ugyanazzal a MeasurementName ertekkel.")
} else {
    $overview.Add("Meg nincs ertelmezheto profilmetadata ehhez a mereshez.")
}
$overview.Add("")
$overview.Add("## Profilok jelentese")
$overview.Add("")
$overview.Add("- DemoSafe: DryRun alapu biztonsagos detektalasi meres, valodi folyamatleallitas nelkul.")
$overview.Add("- ControlledTerminationDemo: kulon demonstracio, ahol csak a sajat SafeWorker tesztfolyamat allithato le.")

$overviewPath = Join-Path $measurementDirectory "final_measurement_overview.md"
$overview | Set-Content -LiteralPath $overviewPath -Encoding UTF8

Write-Host "Final measurement profile export created:"
Write-Host "  $profileDirectory"
Write-Host "Profile metadata:"
Write-Host "  $metadataPath"
Write-Host "Final overview:"
Write-Host "  $overviewPath"
Write-Host "Detected profile: $activeProfile -> $profileFolderName"
if ($profileFolderName -eq "DemoSafe") {
    Write-Host "Next step: for the second stage, manually switch appsettings.json to ControlledTerminationDemo, restart the agent, run controlled-termination-demo, then export again with the same MeasurementName."
} elseif ($profileFolderName -eq "ControlledTerminationDemo") {
    Write-Host "Next step: switch appsettings.json back to DemoSafe after the controlled demonstration and restart the agent."
} else {
    Write-Warning "Unknown or unsupported active profile. Exported to OtherProfile. Manually switch appsettings.json to DemoSafe or ControlledTerminationDemo for the final thesis workflow."
}
$reportedMissingFiles = @($missingFiles | Where-Object { -not $copiedFiles.Contains([string]$_) })
if ($reportedMissingFiles.Count -gt 0) {
    Write-Host "Optional/missing files not copied:"
    foreach ($missing in $reportedMissingFiles) {
        Write-Host "  $missing"
    }
}

