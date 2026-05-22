param(
    [string]$InputDirectory,
    [string]$OutputFile,
    [string]$MeasurementName,
    [string]$MeasurementType,
    [string]$MeasurementId,
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")
Initialize-ExportPerformance
$dashboardPath = if ([string]::IsNullOrWhiteSpace($OutputFile)) {
    Join-Path $logsDirectory "dashboard.html"
} elseif ([System.IO.Path]::IsPathRooted($OutputFile)) {
    $OutputFile
} else {
    Join-Path $repoRoot $OutputFile
}

function Read-OptionalJson {
    param(
        [string]$Directory,
        [string]$FileName,
        [System.Collections.Generic.List[string]]$MissingReports
    )

    $path = Join-Path $Directory $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        if ($MissingReports) {
            $MissingReports.Add($FileName)
        }
        return $null
    }

    try {
        return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    } catch {
        if ($MissingReports) {
            $MissingReports.Add("$FileName (invalid JSON)")
        }
        return $null
    }
}

function HtmlEncode {
    param($Value)

    if ($null -eq $Value) {
        return ""
    }

    return [System.Net.WebUtility]::HtmlEncode([string]$Value)
}

function Format-Value {
    param($Value)

    if ($null -eq $Value) {
        return "n/a"
    }

    if ($Value -is [double] -or $Value -is [float] -or $Value -is [decimal]) {
        return ([double]$Value).ToString("0.###", [System.Globalization.CultureInfo]::InvariantCulture)
    }

    return [string]$Value
}

function Get-OptionalProperty {
    param($Object, [string]$Name, $DefaultValue = $null)

    if ($null -eq $Object) {
        return $DefaultValue
    }

    if ($Object -is [System.Collections.IDictionary] -and $Object.Contains($Name)) {
        return $Object[$Name]
    }

    if ($Object.PSObject.Properties.Name -contains $Name) {
        $value = $Object.$Name
        if ($null -ne $value) {
            return $value
        }
    }

    return $DefaultValue
}

function BadgeClass {
    param($Value)

    $text = ([string]$Value).ToLowerInvariant()
    if ($text -in @("healthy", "passed", "true", "allow")) {
        return "good"
    }

    if ($text -in @("warning", "warn", "degraded", "medium", "partial", "partial_pass")) {
        return "warn"
    }

    if ($text -in @("block", "high", "failed", "false", "unhealthy", "insufficient")) {
        return "bad"
    }

    return "neutral"
}

function Badge {
    param($Value)

    $text = Format-Value $Value
    $class = BadgeClass $text
    return "<span class=""badge $class"">$(HtmlEncode $text)</span>"
}

function MissingSection {
    param([string]$FileName)

    return "<div class=""missing"">Missing report: $(HtmlEncode $FileName)</div>"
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

function Get-LatestFinalMeasurementProfileDirectory {
    param([string]$LogsDirectory)

    $finalRoot = Join-Path $LogsDirectory "final_measurements"
    $latestMeasurement = Get-LatestDirectory $finalRoot
    if (-not $latestMeasurement) {
        return $null
    }

    return Get-LatestDirectory $latestMeasurement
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

    $finalProfile = Get-LatestFinalMeasurementProfileDirectory $LogsDirectory
    if ($finalProfile) {
        return $finalProfile
    }

    $latestRun = Get-LatestDirectory (Join-Path $LogsDirectory "runs")
    if ($latestRun) {
        return $latestRun
    }

    return $LogsDirectory
}

function Get-RelativePath {
    param(
        [string]$BasePath,
        [string]$TargetPath
    )

    try {
        return [System.IO.Path]::GetRelativePath(
            [System.IO.Path]::GetFullPath($BasePath),
            [System.IO.Path]::GetFullPath($TargetPath))
    } catch {
        return $TargetPath
    }
}

function Test-FinalMeasurementSource {
    param([string]$SourceDirectory, [string]$LogsDirectory)

    $finalRoot = Join-Path $LogsDirectory "final_measurements"
    $fullSource = [System.IO.Path]::GetFullPath($SourceDirectory)
    $fullFinal = [System.IO.Path]::GetFullPath($finalRoot).TrimEnd('\') + "\"
    return $fullSource.StartsWith($fullFinal, [System.StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $SourceDirectory) "final_measurement_overview.md"))
}

function Get-InferredMeasurementType {
    param(
        [string]$ActiveProfile,
        $ControlledTermination,
        $BenignBaseline,
        $FileActivityMetrics,
        $Response,
        [bool]$IsFinalMeasurementSource
    )

    $hasControlledData = $ControlledTermination -or
        ($Response -and $null -ne $Response.successful_test_terminations -and [int]$Response.successful_test_terminations -gt 0) -or
        ($Response -and $null -ne $Response.real_actions -and [int]$Response.real_actions -gt 0)

    if ([string]::Equals($ActiveProfile, "DemoSafe", [System.StringComparison]::OrdinalIgnoreCase) -and $hasControlledData) {
        return "Mixed/stale measurement data"
    }

    if ($IsFinalMeasurementSource) {
        return "Final combined measurement"
    }

    if ($ControlledTermination -and [string]::Equals($ActiveProfile, "ControlledTerminationDemo", [System.StringComparison]::OrdinalIgnoreCase)) {
        return "Controlled termination demo"
    }

    if ($BenignBaseline -and [string]::Equals($ActiveProfile, "DemoSafe", [System.StringComparison]::OrdinalIgnoreCase)) {
        return "Benign baseline"
    }

    if ($FileActivityMetrics) {
        return "File activity ML training/evaluation"
    }

    if ([string]::Equals($ActiveProfile, "DemoSafe", [System.StringComparison]::OrdinalIgnoreCase)) {
        return "DemoSafe safe test"
    }

    return "Unknown/mixed measurement"
}

$sourceDirectory = Resolve-MeasurementSourceDirectory `
    -InputDirectory $InputDirectory `
    -RepoRoot $repoRoot `
    -LogsDirectory $logsDirectory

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
$resolvedLogsDirectory = (Resolve-Path -LiteralPath $logsDirectory).Path
$resolvedSourceDirectory = if (Test-Path -LiteralPath $sourceDirectory) {
    (Resolve-Path -LiteralPath $sourceDirectory).Path
} else {
    [System.IO.Path]::GetFullPath($sourceDirectory)
}
$isRunArchiveInput = $resolvedSourceDirectory.StartsWith(
    (Join-Path $resolvedLogsDirectory "runs").TrimEnd('\') + "\",
    [StringComparison]::OrdinalIgnoreCase)
$measurementScope = Get-CurrentMeasurementScope -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -MeasurementId $MeasurementId
$expectedReports = @(Get-ExpectedReportNames -MeasurementType $MeasurementType)

$missingReports = [System.Collections.Generic.List[string]]::new()
$health = Read-OptionalJson -Directory $sourceDirectory -FileName "health_status.json" -MissingReports $(if ($expectedReports -contains "health_status.json") { $missingReports } else { $null })
$testReport = Read-OptionalJson -Directory $sourceDirectory -FileName "test_evaluation_report.json" -MissingReports $(if ($expectedReports -contains "test_evaluation_report.json") { $missingReports } else { $null })
$detection = Read-OptionalJson -Directory $sourceDirectory -FileName "detection_report.json" -MissingReports $(if ($expectedReports -contains "detection_report.json") { $missingReports } else { $null })
$alert = Read-OptionalJson -Directory $sourceDirectory -FileName "alert_report.json" -MissingReports $(if ($expectedReports -contains "alert_report.json") { $missingReports } else { $null })
$response = Read-OptionalJson -Directory $sourceDirectory -FileName "response_report.json" -MissingReports $(if ($expectedReports -contains "response_report.json") { $missingReports } else { $null })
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
$fileActivityMetrics = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_metrics.json")
if (-not $fileActivityMetrics) {
    $fileActivityMetrics = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\reports\file_activity_model_metrics.json")
}
$fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_evaluation.json")
if (-not $fileActivityEvaluation) {
    $fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\reports\file_activity_model_evaluation.json")
}
$fileActivityMetadata = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_metadata.json")
if (-not $fileActivityMetadata) {
    $fileActivityMetadata = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\models\file_activity_model_metadata.json")
}
if (-not $fileActivityMetadata) {
    $fileActivityMetadata = Read-OptionalJsonPath (Join-Path $repoRoot "ml-python\models\file_activity_window_model_metadata.json")
}
$fileActivitySummarySource = if ($fileActivityEvaluation) {
    $fileActivityEvaluation
} elseif ($fileActivityMetrics) {
    $fileActivityMetrics
} elseif ($fileActivityMetadata) {
    $fileActivityMetadata
} else {
    $null
}
$fileActivityHoldout = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_holdout_report.json")
if (-not $fileActivityHoldout -and -not $isRunArchiveInput) {
    $fileActivityHoldout = Read-OptionalJsonPath (Join-Path $logsDirectory "file_activity_model_holdout_report.json")
}
if (-not $fileActivityHoldout -and $expectedReports -contains "file_activity_model_holdout_report.json") {
    $missingReports.Add("file_activity_model_holdout_report.json")
}
$fileActivityComparison = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_comparison_report.json")
if (-not $fileActivityComparison -and -not $isRunArchiveInput) {
    $fileActivityComparison = Read-OptionalJsonPath (Join-Path $logsDirectory "file_activity_model_comparison_report.json")
}
$fileActivityComparison = Get-ScopedFileActivityComparisonReport `
    -ComparisonReport $fileActivityComparison `
    -SourceDirectory $sourceDirectory `
    -LogsDirectory $logsDirectory `
    -Scope $measurementScope
if (-not $fileActivityComparison -and $expectedReports -contains "file_activity_model_comparison_report.json") {
    $missingReports.Add("file_activity_model_comparison_report.json")
}
$benignBaselinePath = Join-Path $sourceDirectory "benign_baseline_report.json"
$benignBaseline = if (Test-Path -LiteralPath $benignBaselinePath) {
    try {
        Get-Content -LiteralPath $benignBaselinePath -Raw | ConvertFrom-Json
    } catch {
        $null
    }
} else {
    $null
}
$benignBaseline = Get-CurrentMeasurementReportOrNull `
    -Report $benignBaseline `
    -Scope $measurementScope `
    -MeasurementTypeMatch "Benign baseline"
$controlledTerminationPath = Join-Path $sourceDirectory "controlled_termination_report.json"
$controlledTermination = if (Test-Path -LiteralPath $controlledTerminationPath) {
    try {
        Get-Content -LiteralPath $controlledTerminationPath -Raw | ConvertFrom-Json
    } catch {
        $null
    }
} else {
    $null
}
$controlledTermination = Get-CurrentMeasurementReportOrNull `
    -Report $controlledTermination `
    -Scope $measurementScope `
    -MeasurementTypeMatch "Controlled termination"
if (-not $controlledTermination -and $expectedReports -contains "controlled_termination_report.json") {
    $missingReports.Add("controlled_termination_report.json")
}
$controlledTerminationSuccessful = $controlledTermination -and $controlledTermination.controlled_termination_successful
$controlledEncryptionPrevention = Read-OptionalJsonPath (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json")
if (-not $controlledEncryptionPrevention -and -not $isRunArchiveInput) {
    $controlledEncryptionPrevention = Read-OptionalJsonPath (Join-Path $logsDirectory "controlled_encryption_prevention_report.json")
}
$advancedRansomwareLikeReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "advanced_ransomware_like_report.json")
if (-not $advancedRansomwareLikeReport -and -not $isRunArchiveInput) {
    $advancedRansomwareLikeReport = Read-OptionalJsonPath (Join-Path $logsDirectory "advanced_ransomware_like_report.json")
}
$isolatedLabEnforcementReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "isolated_lab_enforcement_report.json")
if (-not $isolatedLabEnforcementReport -and -not $isRunArchiveInput) {
    $isolatedLabEnforcementReport = Read-OptionalJsonPath (Join-Path $logsDirectory "isolated_lab_enforcement_report.json")
}
$silradDecisionReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "silrad_ml_decision_report.json")
if (-not $silradDecisionReport -and -not $isRunArchiveInput) {
    $silradDecisionReport = Read-OptionalJsonPath (Join-Path $logsDirectory "silrad_ml_decision_report.json")
}
$silradProcessWindowReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "silrad_process_window_report.json")
if (-not $silradProcessWindowReport -and -not $isRunArchiveInput) {
    $silradProcessWindowReport = Read-OptionalJsonPath (Join-Path $logsDirectory "silrad_process_window_report.json")
}
$sysmonCoverageReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "sysmon_event_coverage_report.json")
if (-not $sysmonCoverageReport -and -not $isRunArchiveInput) {
    $sysmonCoverageReport = Read-OptionalJsonPath (Join-Path $logsDirectory "sysmon_event_coverage_report.json")
}
$sysmonReadinessReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "sysmon_silrad_readiness_report.json")
if (-not $sysmonReadinessReport -and -not $isRunArchiveInput) {
    $sysmonReadinessReport = Read-OptionalJsonPath (Join-Path $logsDirectory "sysmon_silrad_readiness_report.json")
}
if (-not $sysmonReadinessReport) {
    $sysmonReadinessReport = Read-OptionalJsonPath (Join-Path $logsDirectory "sysmon_readiness\sysmon_silrad_readiness_report.json")
}
$silradVerificationReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "silrad_model_verification_report.json")
if (-not $silradVerificationReport) {
    $silradVerificationReport = Read-OptionalJsonPath (Join-Path $logsDirectory "silrad_verification\silrad_model_verification_report.json")
}
$testReport = Update-TestReportAggregateScenarioFields `
    -TestReport $testReport `
    -SilradProcessWindowReport $silradProcessWindowReport `
    -AdvancedRansomwareLikeReport $advancedRansomwareLikeReport `
    -IsolatedLabEnforcementReport $isolatedLabEnforcementReport `
    -ControlledEncryptionPreventionReport $controlledEncryptionPrevention
$safeWorkerFeatureGapReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "safe_worker_silrad_feature_gap_report.json")
if (-not $safeWorkerFeatureGapReport -and -not $isRunArchiveInput) {
    $safeWorkerFeatureGapReport = Read-OptionalJsonPath (Join-Path $logsDirectory "safe_worker_silrad_feature_gap_report.json")
}
$profileMetadata = Read-OptionalJsonPath (Join-Path $sourceDirectory "profile_measurement_metadata.json")
$measurementContext = Read-OptionalJsonPath (Join-Path $sourceDirectory "current_measurement_context.json")
if (-not $measurementContext -and -not $isRunArchiveInput) {
    $measurementContext = Read-OptionalJsonPath (Join-Path $logsDirectory "current_measurement_context.json")
}

$controlledEncryptionRuns = @()
$simulatorRunDirectory = Join-Path $sourceDirectory "simulator_runs"
if (-not (Test-Path -LiteralPath $simulatorRunDirectory) -and -not $isRunArchiveInput) {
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
} elseif ($alert -and $alert.active_profile) {
    $alert.active_profile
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
} else {
    "unknown"
}
$measurementStatus = if ($runMetadata -and $runMetadata.status) { [string]$runMetadata.status } else { "unknown" }
$measurementCreatedAt = if ($runMetadata -and $runMetadata.created_at) { Format-HumanLocalDateTime $runMetadata.created_at } else { "unknown" }
$measurementStartedAt = if ($runMetadata -and $runMetadata.started_at) { Format-HumanLocalDateTime $runMetadata.started_at } else { "unknown" }
$measurementFinishedAt = if ($runMetadata -and $runMetadata.finished_at) { Format-HumanLocalDateTime $runMetadata.finished_at } else { "unknown" }
$measurementDuration = if ($runMetadata -and $null -ne $runMetadata.duration_seconds) { "$($runMetadata.duration_seconds)s" } else { "unknown" }
$generatedAtDate = (Get-Date).ToUniversalTime()
$generatedAt = Format-HumanLocalDateTime $generatedAtDate
$isFinalMeasurementSource = Test-FinalMeasurementSource -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory
$containsControlledTerminationData = [bool]($controlledTermination -or ($response -and $null -ne $response.successful_test_terminations -and [int]$response.successful_test_terminations -gt 0) -or ($response -and $null -ne $response.real_actions -and [int]$response.real_actions -gt 0))
$containsBenignBaselineData = [bool]$benignBaseline
$containsFileActivityMlMetrics = [bool]($fileActivitySummarySource)
$mixedDataWarning = [string]::Equals([string]$activeProfile, "DemoSafe", [System.StringComparison]::OrdinalIgnoreCase) -and $containsControlledTerminationData

if ([string]::IsNullOrWhiteSpace($MeasurementName)) {
    if ($profileMetadata -and $profileMetadata.measurement_name) {
        $MeasurementName = [string]$profileMetadata.measurement_name
    } elseif ($measurementContext -and $measurementContext.measurement_name) {
        $MeasurementName = [string]$measurementContext.measurement_name
    } else {
        $MeasurementName = Split-Path -Leaf $sourceDirectory
    }
}

if ([string]::IsNullOrWhiteSpace($MeasurementId)) {
    if ($profileMetadata -and $profileMetadata.measurement_id) {
        $MeasurementId = [string]$profileMetadata.measurement_id
    } elseif ($measurementContext -and $measurementContext.measurement_id) {
        $MeasurementId = [string]$measurementContext.measurement_id
    } elseif ((Split-Path -Parent $sourceDirectory) -like "*runs*") {
        $MeasurementId = Split-Path -Leaf $sourceDirectory
    } else {
        $MeasurementId = Get-Date -Format "yyyyMMdd_HHmmss"
    }
}

if ([string]::IsNullOrWhiteSpace($MeasurementType)) {
    if ($profileMetadata -and $profileMetadata.measurement_type) {
        $MeasurementType = [string]$profileMetadata.measurement_type
    } elseif ($measurementContext -and $measurementContext.measurement_type) {
        $MeasurementType = [string]$measurementContext.measurement_type
    } else {
        $MeasurementType = Get-InferredMeasurementType `
            -ActiveProfile $activeProfile `
            -ControlledTermination $controlledTermination `
            -BenignBaseline $benignBaseline `
            -FileActivityMetrics $fileActivitySummarySource `
            -Response $response `
            -IsFinalMeasurementSource $isFinalMeasurementSource
    }
}
$exportSourceRelative = Get-RelativePath -BasePath $repoRoot -TargetPath $sourceDirectory
$rawSourceDirectory = [System.IO.Path]::GetFullPath($sourceDirectory)
$healthTimestamp = $null
$healthTimestampDisplay = $null
$healthStatusAgeSeconds = $null
$healthDataFresh = $false
if ($health -and $health.timestamp) {
    try {
        $healthTimestamp = [DateTimeOffset]::Parse([string]$health.timestamp).ToUniversalTime()
        $healthTimestampDisplay = Format-HumanLocalDateTime $healthTimestamp
        $healthStatusAgeSeconds = [math]::Max(0, [math]::Round(($generatedAtDate - $healthTimestamp.UtcDateTime).TotalSeconds, 0))
        $healthDataFresh = $healthStatusAgeSeconds -lt 60
    } catch {
        $healthTimestamp = $null
        $healthTimestampDisplay = $health.timestamp
        $healthStatusAgeSeconds = $null
        $healthDataFresh = $false
    }
}
$html = [System.Collections.Generic.List[string]]::new()

$html.Add("<!doctype html>")
$html.Add("<html lang=""en"">")
$html.Add("<head>")
$html.Add("<meta charset=""utf-8"">")
$html.Add("<meta name=""viewport"" content=""width=device-width, initial-scale=1"">")
$html.Add("<title>RansomwareDefense Dashboard</title>")
$html.Add("<style>")
$html.Add(@"
:root {
  color-scheme: light;
  --bg: #f5f7fa;
  --panel: #ffffff;
  --text: #1e293b;
  --muted: #64748b;
  --line: #d9e2ec;
  --good: #0f766e;
  --good-bg: #d9f7ef;
  --warn: #9a6500;
  --warn-bg: #fff1c7;
  --bad: #b42318;
  --bad-bg: #ffe1df;
  --neutral: #475569;
  --neutral-bg: #e9eef5;
}
* { box-sizing: border-box; }
body {
  margin: 0;
  background: var(--bg);
  color: var(--text);
  font-family: "Segoe UI", Arial, sans-serif;
  line-height: 1.45;
}
header {
  padding: 28px 32px;
  background: #102033;
  color: #f8fafc;
}
h1 { margin: 0 0 8px; font-size: 28px; letter-spacing: 0; }
h2 { margin: 0 0 14px; font-size: 18px; letter-spacing: 0; }
main { padding: 24px 32px 40px; display: grid; gap: 18px; }
.meta { display: flex; gap: 10px; flex-wrap: wrap; color: #dbeafe; font-size: 14px; }
.meta.secondary { margin-top: 8px; color: #b7c6d8; font-size: 12px; }
.section {
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: 8px;
  padding: 18px;
  box-shadow: 0 1px 2px rgba(15, 23, 42, 0.05);
}
.grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 10px; }
.metric {
  border: 1px solid var(--line);
  border-radius: 6px;
  padding: 10px;
  background: #fbfdff;
}
.label { color: var(--muted); font-size: 12px; overflow-wrap: anywhere; }
.value { margin-top: 4px; font-size: 20px; font-weight: 650; overflow-wrap: anywhere; }
.value.compact { font-size: 17px; line-height: 1.35; }
.badge {
  display: inline-flex;
  align-items: center;
  min-height: 24px;
  padding: 2px 8px;
  border-radius: 999px;
  font-weight: 650;
  font-size: 13px;
}
.good { color: var(--good); background: var(--good-bg); }
.warn { color: var(--warn); background: var(--warn-bg); }
.bad { color: var(--bad); background: var(--bad-bg); }
.neutral { color: var(--neutral); background: var(--neutral-bg); }
.dryrun {
  display: inline-flex;
  padding: 4px 10px;
  border-radius: 999px;
  background: #dbeafe;
  color: #1e40af;
  font-weight: 700;
}
table { width: 100%; border-collapse: collapse; font-size: 14px; }
th, td { text-align: left; padding: 9px 10px; border-bottom: 1px solid var(--line); vertical-align: top; }
th { color: var(--muted); font-size: 12px; text-transform: uppercase; }
.missing {
  padding: 12px;
  border-radius: 6px;
  background: var(--warn-bg);
  color: var(--warn);
  font-weight: 650;
}
.warnings { margin: 12px 0 0; padding-left: 20px; color: var(--warn); }
.notice {
  margin: 0 0 14px;
  padding: 12px;
  border-radius: 6px;
  background: var(--warn-bg);
  color: var(--warn);
  font-weight: 650;
}
.note { margin-top: 6px; color: var(--muted); font-size: 12px; }
.goodnote { color: var(--good); font-weight: 700; }
.warningbox {
  margin-top: 10px;
  padding: 12px;
  border-radius: 6px;
  background: var(--warn-bg);
  color: var(--warn);
  font-weight: 650;
}
.empty { color: var(--muted); }
"@)
$html.Add("</style>")
$html.Add("</head>")
$html.Add("<body>")
$html.Add("<header>")
$html.Add("<h1>RansomwareDefense Measurement Dashboard</h1>")
$html.Add("<div class=""meta"">")
$html.Add("<span>Generated at: $(HtmlEncode $generatedAt)</span>")
$html.Add("<span>Source measurement: $(HtmlEncode $MeasurementId)</span>")
$html.Add("<span>Measurement: $(HtmlEncode $MeasurementName)</span>")
$html.Add("<span>Measurement type: $(HtmlEncode $MeasurementType)</span>")
$html.Add("<span>Measurement ID: $(HtmlEncode $MeasurementId)</span>")
$html.Add("<span>Measurement status: $(HtmlEncode $measurementStatus)</span>")
$html.Add("<span>Active profile: $(HtmlEncode $activeProfile)</span>")
$html.Add("<span class=""dryrun"">DryRun: $(HtmlEncode $dryRun)</span>")
$html.Add("</div>")
$html.Add("<div class=""meta secondary"">")
$html.Add("<span>Export source: $(HtmlEncode $exportSourceRelative)</span>")
$html.Add("<span>Raw source directory: $(HtmlEncode $rawSourceDirectory)</span>")
$html.Add("<span>Created at: $(HtmlEncode $measurementCreatedAt)</span>")
$html.Add("<span>Started at: $(HtmlEncode $measurementStartedAt)</span>")
$html.Add("<span>Finished at: $(HtmlEncode $measurementFinishedAt)</span>")
$html.Add("<span>Duration: $(HtmlEncode $measurementDuration)</span>")
$html.Add("<span>File activity ML model included: $(HtmlEncode $containsFileActivityMlMetrics)</span>")
$html.Add("</div>")
$html.Add("</header>")
$html.Add("<main>")

if ($mixedDataWarning) {
    $html.Add("<section class=""section""><div class=""notice"">Warning: The current logs appear to contain mixed results from multiple measurement types. DemoSafe and ControlledTerminationDemo should be exported separately for thesis use.</div></section>")
}

if ($missingReports.Count -gt 0) {
    $html.Add("<section class=""section""><h2>Missing Reports</h2>")
    foreach ($missing in $missingReports) {
        $html.Add((MissingSection $missing))
    }
    $html.Add("</section>")
}

$html.Add("<section class=""section""><h2>System Health</h2>")
if ($health) {
    $html.Add("<p class=""note"">Snapshot note: this section shows the last recorded health check from health_status.json, not a live status.</p>")
    if ([string]::Equals([string]$activeProfile, "ControlledTerminationDemo", [System.StringComparison]::OrdinalIgnoreCase)) {
        $html.Add("<div class=""notice"">ControlledTerminationDemo may terminate only the SafeWorker test process.</div>")
    }

    if (-not $healthDataFresh) {
        $html.Add("<div class=""notice"">Health data may be stale. The dashboard shows the last recorded health check, not a live status.</div>")
    }
    if ([string]::Equals([string]$health.overall_status, "unhealthy", [System.StringComparison]::OrdinalIgnoreCase) -and
        $controlledEncryptionPrevention -and $controlledEncryptionPrevention.prevention_successful) {
        if ($runMetadata -and (Get-ObjectValue $runMetadata "agent_stopped_by_script") -eq $true) {
            $html.Add("<div class=""notice"">Health snapshot after measurement may be unavailable because the measurement runner stopped the Agent successfully.</div>")
        } else {
            $html.Add("<div class=""notice"">Health snapshot after measurement is unhealthy, but the controlled prevention measurement completed successfully; health warnings are reported separately.</div>")
        }
    }

    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Overall status</div><div class=""value"">$(Badge $health.overall_status)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Active profile</div><div class=""value"">$(HtmlEncode $health.active_profile)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">DryRun</div><div class=""value"">$(Badge $health.dry_run)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Health check time</div><div class=""value compact"">$(HtmlEncode (Format-Value $healthTimestampDisplay))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Age (seconds)</div><div class=""value"">$(HtmlEncode (Format-Value $healthStatusAgeSeconds))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Python API</div><div class=""value"">$(Badge $health.python_api_available)</div><div class=""note"">last checked: $(HtmlEncode (Format-Value $healthTimestampDisplay))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Sysmon log</div><div class=""value"">$(Badge $health.sysmon_log_available)</div><div class=""note"">last checked: $(HtmlEncode (Format-Value $healthTimestampDisplay))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Response engine</div><div class=""value"">$(Badge $health.response_engine_enabled)</div><div class=""note"">last checked: $(HtmlEncode (Format-Value $healthTimestampDisplay))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Feature columns</div><div class=""value"">$(HtmlEncode $health.feature_column_count)</div></div>")
    $html.Add("</div>")
    $warnings = @($health.warnings)
    if ($warnings.Count -gt 0) {
        $html.Add("<ul class=""warnings"">")
        foreach ($warning in $warnings) {
            $html.Add("<li>$(HtmlEncode $warning)</li>")
        }
        $html.Add("</ul>")
    }
} else {
    $html.Add("<div class=""missing"">No health status report available.</div>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Primary Detection Model</h2>")
$primaryModelName = if ($silradDecisionReport -and $silradDecisionReport.primary_detection_model) { $silradDecisionReport.primary_detection_model } else { "SILRAD Sysmon ML model" }
$modelSource = if ($silradDecisionReport -and $silradDecisionReport.model_source) { $silradDecisionReport.model_source } else { "SILRAD dataset" }
$decisionMode = if ($silradDecisionReport -and $silradDecisionReport.decision_mode) { $silradDecisionReport.decision_mode } else { if ([string]::Equals([string]$activeProfile, "ControlledEncryptionDemo", [System.StringComparison]::OrdinalIgnoreCase)) { "MlAdvisory" } else { "ReportingOnly" } }
$totalSilradMlDecisions = [int](Get-OptionalProperty $silradDecisionReport "total_ml_decisions" 0)
$silradReportModelLoaded = Get-OptionalProperty $silradDecisionReport "silrad_model_loaded" $null
$restStatus = if ($silradDecisionReport -and $silradDecisionReport.rest_api_status) { $silradDecisionReport.rest_api_status } elseif ($totalSilradMlDecisions -gt 0 -and $silradReportModelLoaded -eq $true) { "available" } elseif ($health -and $health.python_api_available) { "available" } else { "degraded" }
$featureCount = if ($silradDecisionReport -and $null -ne $silradDecisionReport.feature_count -and [int]$silradDecisionReport.feature_count -gt 0) { $silradDecisionReport.feature_count } elseif ($health -and $null -ne $health.feature_column_count) { $health.feature_column_count } else { "unknown" }
$predictionsRecorded = if ($totalSilradMlDecisions -gt 0) { $true } elseif ($silradDecisionReport -and $null -ne $silradDecisionReport.predictions_recorded) { $silradDecisionReport.predictions_recorded } else { $false }
$silradModelLoaded = if ($silradDecisionReport -and $null -ne $silradDecisionReport.silrad_model_loaded -and ([int](Get-OptionalProperty $silradDecisionReport "total_ml_decisions" 0) -gt 0 -or $silradDecisionReport.silrad_model_loaded -eq $true)) { $silradDecisionReport.silrad_model_loaded } elseif ($health -and $health.python_api_available) { $true } else { "unknown" }
$silradUsingMock = if ($silradDecisionReport -and $null -ne $silradDecisionReport.silrad_using_mock_model -and [int](Get-OptionalProperty $silradDecisionReport "total_ml_decisions" 0) -gt 0) { $silradDecisionReport.silrad_using_mock_model } elseif ($health -and [string]::Equals([string]$health.model_mode, "REST", [System.StringComparison]::OrdinalIgnoreCase)) { $false } else { "unknown" }
$warnThreshold = if ($silradDecisionReport -and $null -ne $silradDecisionReport.warn_threshold) { $silradDecisionReport.warn_threshold } else { 0.4 }
$blockThreshold = if ($silradDecisionReport -and $null -ne $silradDecisionReport.block_threshold) { $silradDecisionReport.block_threshold } else { 0.6 }
$eventCodeCountsDisplay = if ($sysmonCoverageReport -and $sysmonCoverageReport.event_code_counts) {
    $sysmonCoverageReport.event_code_counts | ConvertTo-Json -Compress
} else {
    "n/a"
}
$scoredEventCodesDisplay = if ($sysmonCoverageReport -and $sysmonCoverageReport.configured_scored_event_codes) {
    (@($sysmonCoverageReport.configured_scored_event_codes) -join ", ")
} else {
    "1, 7, 10, 11, 12, 13, 17, 22, 23, 25"
}
$observedEventCodesDisplay = if ($sysmonCoverageReport -and $sysmonCoverageReport.observed_event_code_counts) {
    $sysmonCoverageReport.observed_event_code_counts | ConvertTo-Json -Compress
} elseif ($sysmonCoverageReport -and $sysmonCoverageReport.event_code_counts) {
    $sysmonCoverageReport.event_code_counts | ConvertTo-Json -Compress
} else {
    "n/a"
}
$configuredButNotObservedCodesDisplay = if ($silradDecisionReport -and $silradDecisionReport.configured_but_not_observed_event_codes) {
    @($silradDecisionReport.configured_but_not_observed_event_codes) -join ", "
} elseif ($sysmonCoverageReport -and $sysmonCoverageReport.configured_but_not_observed_event_codes) {
    @($sysmonCoverageReport.configured_but_not_observed_event_codes) -join ", "
} elseif ($sysmonReadinessReport -and $sysmonReadinessReport.configured_but_not_observed_event_codes) {
    @($sysmonReadinessReport.configured_but_not_observed_event_codes) -join ", "
} else {
    "n/a"
}
$safetyExcludedEventCodesDisplay = if ($sysmonReadinessReport -and $sysmonReadinessReport.safety_excluded_from_simulator_event_codes) {
    @($sysmonReadinessReport.safety_excluded_from_simulator_event_codes) -join ", "
} else {
    "25"
}
$maxProbabilityByEventCategoryDisplay = if ($silradDecisionReport) {
    "file=$(Format-Value $silradDecisionReport.file_related_max_probability), registry=$(Format-Value $silradDecisionReport.registry_related_max_probability), overall=$(Format-Value $silradDecisionReport.max_ml_probability)"
} else {
    "n/a"
}
$offlineVerificationLabel = if ($silradVerificationReport -and $silradVerificationReport.model_loaded -eq $true) { "passed" } else { "not available" }
$readinessStatus = if ($sysmonReadinessReport -and $sysmonReadinessReport.readiness_status) { $sysmonReadinessReport.readiness_status } else { "n/a" }
$readinessObservedCodes = if ($sysmonReadinessReport -and $sysmonReadinessReport.observed_silrad_event_codes) { @($sysmonReadinessReport.observed_silrad_event_codes) -join ", " } else { "n/a" }
$readinessConfiguredButNotObservedCodes = if ($sysmonReadinessReport -and $sysmonReadinessReport.configured_but_not_observed_event_codes) {
    @($sysmonReadinessReport.configured_but_not_observed_event_codes) -join ", "
} elseif ($sysmonReadinessReport -and $sysmonReadinessReport.missing_silrad_event_codes) {
    @($sysmonReadinessReport.missing_silrad_event_codes) -join ", "
} else {
    "n/a"
}
$limitedToProcessCreate = $false
if ($sysmonReadinessReport -and $sysmonReadinessReport.observed_silrad_event_codes) {
    $observedReadinessCodes = @($sysmonReadinessReport.observed_silrad_event_codes | ForEach-Object { [string]$_ })
    $limitedToProcessCreate = $observedReadinessCodes.Count -eq 1 -and $observedReadinessCodes[0] -eq "1"
} elseif ($sysmonCoverageReport -and $sysmonCoverageReport.observed_event_code_counts) {
    $observedNames = @($sysmonCoverageReport.observed_event_code_counts.PSObject.Properties.Name)
    $limitedToProcessCreate = $observedNames.Count -eq 1 -and $observedNames[0] -eq "1"
}
$html.Add("<div class=""grid"">")
$html.Add("<div class=""metric""><div class=""label"">Primary model</div><div class=""value compact"">$(HtmlEncode $primaryModelName)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Model source</div><div class=""value compact"">$(HtmlEncode $modelSource)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Decision mode</div><div class=""value"">$(Badge $decisionMode)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">REST API status</div><div class=""value"">$(Badge $restStatus)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">SILRAD model loaded</div><div class=""value"">$(Badge $silradModelLoaded)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Using mock model</div><div class=""value"">$(Badge $silradUsingMock)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Feature count</div><div class=""value"">$(HtmlEncode (Format-Value $featureCount))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Predictions recorded</div><div class=""value"">$(Badge $predictionsRecorded)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Total SILRAD ML decisions</div><div class=""value"">$(HtmlEncode (Format-Value $totalSilradMlDecisions))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Process/window aggregate decisions</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.total_windows))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">ML allow / warn / block</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradDecisionReport.ml_allow_count)) / $(HtmlEncode (Format-Value $silradDecisionReport.ml_warn_count)) / $(HtmlEncode (Format-Value $silradDecisionReport.ml_block_count))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Max ML probability</div><div class=""value"">$(HtmlEncode (Format-Value $silradDecisionReport.max_ml_probability))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Sysmon SILRAD readiness</div><div class=""value"">$(Badge $readinessStatus)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">File-related Sysmon events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.file_related_event_count -gt 0 -or $safeWorkerFeatureGapReport.file_related_sysmon_events_observed -eq $true))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Registry-related Sysmon events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.registry_related_event_count -gt 0))</div></div>")
$html.Add("</div>")
if ($limitedToProcessCreate) {
    $html.Add("<div class=""notice warning"">SILRAD runtime detection is limited because only process creation events were observed. File-related Sysmon events are missing.</div>")
} elseif ($sysmonReadinessReport -and [string]::Equals([string]$sysmonReadinessReport.readiness_status, "partial", [System.StringComparison]::OrdinalIgnoreCase)) {
    $html.Add("<div class=""notice warning"">SILRAD runtime detection is limited because file-related Sysmon events are missing.</div>")
} elseif ($sysmonReadinessReport -and [string]::Equals([string]$sysmonReadinessReport.readiness_status, "ready", [System.StringComparison]::OrdinalIgnoreCase)) {
    $html.Add("<div class=""notice"">SILRAD runtime event coverage is ready for ML-based runtime validation.</div>")
}
if ($silradDecisionReport -and @($silradDecisionReport.latest_decisions).Count -gt 0) {
    $html.Add("<table><thead><tr><th>Timestamp</th><th>Event</th><th>Image</th><th>ML</th><th>Probability</th><th>Final</th><th>Final source</th></tr></thead><tbody>")
    foreach ($item in @($silradDecisionReport.latest_decisions | Select-Object -First 10)) {
        $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(HtmlEncode (Format-Value $item.event_code))</td><td>$(HtmlEncode (Format-Value $item.image))</td><td>$(Badge $item.ml_decision)</td><td>$(HtmlEncode (Format-Value $item.ml_probability))</td><td>$(Badge $item.final_decision)</td><td>$(HtmlEncode (Format-Value $item.final_decision_source))</td></tr>")
    }
    $html.Add("</tbody></table>")
} else {
    if ($silradDecisionReport -and $silradDecisionReport.silrad_model_loaded -eq $true) {
        $html.Add("<p class=""empty"">No SILRAD decision events were persisted.</p>")
    } else {
        $html.Add("<p class=""empty"">No SILRAD Sysmon ML decisions recorded yet.</p>")
    }
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Sysmon Event Coverage</h2>")
$html.Add("<div class=""grid"">")
$html.Add("<div class=""metric""><div class=""label"">Configured scored event codes</div><div class=""value compact"">$(HtmlEncode $scoredEventCodesDisplay)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Observed event codes</div><div class=""value compact"">$(HtmlEncode $observedEventCodesDisplay)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Configured but not observed event codes</div><div class=""value compact"">$(HtmlEncode $configuredButNotObservedCodesDisplay)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Safety-excluded simulator event codes</div><div class=""value compact"">$(HtmlEncode $safetyExcludedEventCodesDisplay)</div></div>")
$html.Add("<div class=""metric""><div class=""label"">File-related events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.file_related_event_count -gt 0 -or $safeWorkerFeatureGapReport.file_related_sysmon_events_observed -eq $true))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Registry-related events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.registry_related_event_count -gt 0 -or $sysmonReadinessReport.registry_related_events_observed -eq $true))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Process access events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.process_access_event_count -gt 0 -or $sysmonReadinessReport.process_access_events_observed -eq $true))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Image load events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.image_load_event_count -gt 0 -or $sysmonReadinessReport.image_load_events_observed -eq $true))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">DNS events observed</div><div class=""value"">$(Badge ($sysmonCoverageReport.dns_event_count -gt 0 -or $sysmonReadinessReport.dns_events_observed -eq $true))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Pipe events observed</div><div class=""value"">$(Badge ($observedEventCodesDisplay -match '""17""|\b17\b'))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Process tampering observed</div><div class=""value"">$(Badge ($observedEventCodesDisplay -match '""25""|\b25\b'))</div></div>")
$html.Add("</div>")
$html.Add("<p class=""note"">Event ID 25 Process Tampering is intentionally safety-excluded from simulator generation, but the Agent is configured to score it if Sysmon observes it.</p>")
$html.Add("</section>")

$html.Add("<section class=""section""><h2>SILRAD Process Window Aggregation</h2>")
if ($silradProcessWindowReport) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Aggregation enabled</div><div class=""value"">$(Badge $silradProcessWindowReport.aggregation_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement enabled</div><div class=""value"">$(Badge $silradProcessWindowReport.enforcement_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Window seconds</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.window_seconds))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Evaluation interval ms</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.evaluation_interval_ms))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Early block enabled</div><div class=""value"">$(Badge $silradProcessWindowReport.early_block_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Min file events for early block</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.min_file_events_for_early_block))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Total windows</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.total_windows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Allow / warn / block windows</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.allow_windows)) / $(HtmlEncode (Format-Value $silradProcessWindowReport.warn_windows)) / $(HtmlEncode (Format-Value $silradProcessWindowReport.block_windows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate block observed</div><div class=""value"">$(Badge $silradProcessWindowReport.aggregate_block_observed)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate block timing</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.aggregate_block_timing))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate enforcement enabled</div><div class=""value"">$(Badge $silradProcessWindowReport.immediate_enforcement_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate action attempted</div><div class=""value"">$(Badge ($silradProcessWindowReport.immediate_enforcement_action_count -gt 0))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate action successful</div><div class=""value"">$(Badge ($silradProcessWindowReport.immediate_enforcement_success_count -gt 0))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate response latency ms</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.immediate_response_latency_ms))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Duplicate suppressions</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.duplicate_enforcement_suppressed_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement path</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.enforcement_path))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement actions</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.enforcement_action_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement successful</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.enforcement_success_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Early block count</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.early_block_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Max aggregate score</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.max_aggregate_score))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">First early block</div><div class=""value compact"">$(HtmlEncode (Format-HumanLocalDateTime $silradProcessWindowReport.first_early_block_at))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">First aggregate block time</div><div class=""value compact"">$(HtmlEncode (Format-HumanLocalDateTime $silradProcessWindowReport.first_aggregate_block_at))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">First aggregate block process</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.first_block_process_name)) ($(HtmlEncode (Format-Value $silradProcessWindowReport.first_block_process_id)))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">First enforced block process</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.first_enforced_process_name))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Worker still running at block</div><div class=""value"">$(Badge $silradProcessWindowReport.worker_still_running_at_block)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement latency ms</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.enforcement_latency_ms))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Final decision source</div><div class=""value compact"">$(HtmlEncode (Format-Value $silradProcessWindowReport.final_decision_source))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files encrypted before first aggregate block</div><div class=""value"">$(HtmlEncode (Format-Value $silradProcessWindowReport.files_encrypted_before_first_aggregate_block))</div></div>")
    $html.Add("</div>")
    if ([string]::Equals([string]$silradProcessWindowReport.aggregate_block_timing, "late_after_worker_exit", [System.StringComparison]::OrdinalIgnoreCase)) {
        $html.Add("<p class=""note"">Aggregate block was observed only after the worker had already exited; this is a detection signal but not successful prevention.</p>")
    } elseif ($silradProcessWindowReport.enforcement_success_count -gt 0) {
        $html.Add("<p class=""note"">Aggregate enforcement successfully interrupted the workload.</p>")
    }
    $topWindows = @($silradProcessWindowReport.top_windows)
    if ($topWindows.Count -gt 0) {
        $html.Add("<table><thead><tr><th>Process</th><th>PID</th><th>Window start</th><th>Events</th><th>Create</th><th>Delete</th><th>Unique targets</th><th>Event probability</th><th>Aggregate score</th><th>Decision</th><th>Early</th><th>Worker running</th><th>Enforced</th><th>Result</th><th>Reason</th></tr></thead><tbody>")
        foreach ($item in $topWindows | Select-Object -First 10) {
            $reason = if ($item.denied_reason) { $item.denied_reason } else { $item.aggregate_reason }
            $html.Add("<tr><td>$(HtmlEncode (Format-Value $item.process_name))</td><td>$(HtmlEncode (Format-Value $item.process_id))</td><td>$(HtmlEncode (Format-HumanLocalDateTime $item.window_start))</td><td>$(HtmlEncode (Format-Value $item.total_event_count))</td><td>$(HtmlEncode (Format-Value $item.file_create_count))</td><td>$(HtmlEncode (Format-Value $item.file_delete_count))</td><td>$(HtmlEncode (Format-Value $item.unique_target_object_count))</td><td>$(HtmlEncode (Format-Value $item.max_silrad_probability))</td><td>$(HtmlEncode (Format-Value $item.silrad_aggregate_score))</td><td>$(Badge $item.aggregate_decision)</td><td>$(Badge $item.early_block_triggered)</td><td>$(Badge $item.worker_running_when_decided)</td><td>$(Badge $item.enforcement_successful)</td><td>$(HtmlEncode (Format-Value $item.enforcement_result))</td><td>$(HtmlEncode (Format-Value $reason))</td></tr>")
        }
        $html.Add("</tbody></table>")
    } else {
        $html.Add("<p class=""empty"">No process/window aggregate rows recorded yet.</p>")
    }
} else {
    $html.Add("<p class=""empty"">No silrad_process_window_report.json found.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Heuristic Baseline Comparison</h2>")
$html.Add("<div class=""grid"">")
$html.Add("<div class=""metric""><div class=""label"">Heuristic decisions</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.total_file_activity_decisions))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Agreement</div><div class=""value"">$(HtmlEncode (Format-Value $silradDecisionReport.heuristic_agreement_count))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Disagreement</div><div class=""value"">$(HtmlEncode (Format-Value $silradDecisionReport.heuristic_disagreement_count))</div></div>")
$html.Add("<div class=""metric""><div class=""label"">Baseline role</div><div class=""value compact"">comparison only / safety guard</div></div>")
$html.Add("</div>")
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Test Summary</h2>")
if ($testReport) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Total scenarios</div><div class=""value"">$(HtmlEncode $testReport.total_scenarios)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Passed scenarios</div><div class=""value"">$(Badge $testReport.passed_scenarios)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Partial scenarios</div><div class=""value"">$(Badge (Get-OptionalProperty $testReport 'partial_scenarios' 0))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Failed scenarios</div><div class=""value"">$(Badge $testReport.failed_scenarios)</div></div>")
    $html.Add("</div>")
    $html.Add("<table><thead><tr><th>Scenario</th><th>Expected</th><th>Event allow</th><th>Event warn</th><th>Event block</th><th>Aggregate allow</th><th>Aggregate warn</th><th>Aggregate block</th><th>Aggregate enforcement</th><th>Final source</th><th>Status</th><th>Reason</th></tr></thead><tbody>")
    foreach ($scenario in @($testReport.scenario_results)) {
        $eventAllow = Get-OptionalProperty $scenario "event_level_allow" (Get-OptionalProperty $scenario "allow_count" $null)
        $eventWarn = Get-OptionalProperty $scenario "event_level_warn" (Get-OptionalProperty $scenario "warn_count" $null)
        $eventBlock = Get-OptionalProperty $scenario "event_level_block" (Get-OptionalProperty $scenario "block_count" $null)
        $aggregateAllow = Get-OptionalProperty $scenario "aggregate_allow_windows" $null
        $aggregateWarn = Get-OptionalProperty $scenario "aggregate_warn_windows" $null
        $aggregateBlock = Get-OptionalProperty $scenario "aggregate_block_windows" $null
        $aggregateSuccess = Get-OptionalProperty $scenario "aggregate_enforcement_successful" $null
        $finalSource = Get-OptionalProperty $scenario "final_decision_source" $null
        $html.Add("<tr><td>$(HtmlEncode $scenario.scenario)</td><td>$(HtmlEncode $scenario.expected_result)</td><td>$(HtmlEncode (Format-Value $eventAllow))</td><td>$(HtmlEncode (Format-Value $eventWarn))</td><td>$(HtmlEncode (Format-Value $eventBlock))</td><td>$(HtmlEncode (Format-Value $aggregateAllow))</td><td>$(HtmlEncode (Format-Value $aggregateWarn))</td><td>$(HtmlEncode (Format-Value $aggregateBlock))</td><td>$(Badge $aggregateSuccess)</td><td>$(HtmlEncode (Format-Value $finalSource))</td><td>$(Badge $scenario.evaluation_status)</td><td>$(HtmlEncode $scenario.evaluation_reason)</td></tr>")
    }
    $html.Add("</tbody></table>")
} else {
    $html.Add((MissingSection "test_evaluation_report.json"))
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Controlled Real Encryption</h2>")
if ($controlledEncryptionRuns.Count -gt 0) {
    $latestEncryptionRun = $controlledEncryptionRuns[0]
    $encryptionDecisions = @()
    if ($detection) {
        $encryptionDecisions = @(@($detection.blocked_events) + @($detection.warn_events) | Where-Object {
            $_.reason -like "*encryption-like*" -or
            ($_.features -and (
                (Get-OptionalProperty $_.features "encrypted_extension_count" 0) -gt 0 -or
                (Get-OptionalProperty $_.features "extension_change_count" 0) -gt 0 -or
                (Get-OptionalProperty $_.features "original_to_encrypted_rename_count" 0) -gt 0
            ))
        })
    }
    $latestDecision = $encryptionDecisions | Sort-Object timestamp -Descending | Select-Object -First 1
    $latestFeatures = if ($latestDecision) { $latestDecision.features } else { $null }
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Scenario</div><div class=""value compact"">$(HtmlEncode $latestEncryptionRun.scenario)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Real encryption used</div><div class=""value"">$(Badge $latestEncryptionRun.real_encryption_used)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Restore available</div><div class=""value"">$(Badge $latestEncryptionRun.restore_available)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Safety marker verified</div><div class=""value"">$(Badge $latestEncryptionRun.safety_marker_verified)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files encrypted</div><div class=""value"">$(HtmlEncode (Format-Value $latestEncryptionRun.files_encrypted))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted extension count</div><div class=""value"">$(HtmlEncode (Format-Value (Get-OptionalProperty $latestFeatures "encrypted_extension_count" 0)))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Extension change count</div><div class=""value"">$(HtmlEncode (Format-Value (Get-OptionalProperty $latestFeatures "extension_change_count" 0)))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encryption-like decisions</div><div class=""value"">$(HtmlEncode (Format-Value $encryptionDecisions.Count))</div></div>")
    $html.Add("</div>")
    $html.Add("<p class=""note"">encrypted_extension=$(HtmlEncode $latestEncryptionRun.encrypted_extension); key metadata=$(HtmlEncode (Format-Value $latestEncryptionRun.key_metadata_path))</p>")
} else {
    $html.Add("<p class=""empty"">No controlled-real-encryption simulator run found.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Controlled Real Encryption Prevention</h2>")
if ($controlledEncryptionPrevention) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Prevention successful</div><div class=""value"">$(Badge $controlledEncryptionPrevention.prevention_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files planned</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_planned))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Event-level SILRAD decision count</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.total_safeworker_ml_decisions))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate block observed</div><div class=""value"">$(Badge $controlledEncryptionPrevention.aggregate_block_observed)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate enforcement success</div><div class=""value"">$(Badge $controlledEncryptionPrevention.aggregate_block_action_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before aggregate block</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_encrypted_before_silrad_process_window_block))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before first warn</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_encrypted_before_first_warn))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before first block</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_encrypted_before_first_block))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before termination</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_encrypted_before_termination))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files restored</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_restored))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Prevention target</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.prevention_target_files_before_termination))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Prevention target met</div><div class=""value"">$(Badge $controlledEncryptionPrevention.prevention_target_met)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Decision source</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.decision_source))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Final decision source</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.final_decision_source))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">SILRAD ML block observed</div><div class=""value"">$(Badge $controlledEncryptionPrevention.silrad_ml_block_observed)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Max SILRAD ML probability</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.max_silrad_ml_probability))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">SILRAD decision mode</div><div class=""value"">$(Badge $controlledEncryptionPrevention.silrad_decision_mode)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before SILRAD block</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_encrypted_before_first_silrad_ml_block))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Process/window aggregation enabled</div><div class=""value"">$(Badge $controlledEncryptionPrevention.silrad_process_window_aggregation_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Process/window block observed</div><div class=""value"">$(Badge $controlledEncryptionPrevention.silrad_process_window_block_observed)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate enforcement enabled</div><div class=""value"">$(Badge $controlledEncryptionPrevention.aggregate_enforcement_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate action attempted</div><div class=""value"">$(Badge $controlledEncryptionPrevention.aggregate_block_action_attempted)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate action successful</div><div class=""value"">$(Badge $controlledEncryptionPrevention.aggregate_block_action_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate action result</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.aggregate_block_action_result))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Max process/window score</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.max_silrad_process_window_score))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before process/window block</div><div class=""value"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.files_encrypted_before_silrad_process_window_block))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">First warn latency</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.first_warn_latency_ms)) ms</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">First block latency</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.first_block_latency_ms)) ms</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Response latency</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.response_latency_ms)) ms</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Controlled termination successful</div><div class=""value"">$(Badge $controlledEncryptionPrevention.controlled_termination_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Real action result</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledEncryptionPrevention.real_action_result))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Restore successful</div><div class=""value"">$(Badge $controlledEncryptionPrevention.restore_successful)</div></div>")
    $html.Add("</div>")
    $html.Add("<p class=""note"">worker_process_id=$(HtmlEncode (Format-Value $controlledEncryptionPrevention.worker_process_id)); evaluation=$(HtmlEncode (Format-Value $controlledEncryptionPrevention.evaluation_status))</p>")
    $preventionEvents = @($controlledEncryptionPrevention.prevention_events)
    if ($preventionEvents.Count -gt 0) {
        $html.Add("<table><thead><tr><th>Timestamp</th><th>Event</th><th>Files encrypted</th><th>Decision</th><th>Action</th><th>Result</th></tr></thead><tbody>")
        foreach ($item in $preventionEvents) {
            $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(HtmlEncode (Format-Value $item.event))</td><td>$(HtmlEncode (Format-Value $item.files_encrypted))</td><td>$(Badge $item.decision)</td><td>$(HtmlEncode (Format-Value $item.action))</td><td>$(HtmlEncode (Format-Value $item.result))</td></tr>")
        }
        $html.Add("</tbody></table>")
    } else {
        $html.Add("<p class=""empty"">No prevention timeline events recorded.</p>")
    }
} else {
    $html.Add("<p class=""empty"">No controlled_encryption_prevention_report.json found.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Isolated Lab Enforcement</h2>")
if ($isolatedLabEnforcementReport) {
    $scopeMode = if ($isolatedLabEnforcementReport.monitoring_scope -and $isolatedLabEnforcementReport.monitoring_scope.Mode) { $isolatedLabEnforcementReport.monitoring_scope.Mode } else { "n/a" }
    $firstDenied = @($isolatedLabEnforcementReport.denied_actions | Select-Object -First 1)
    $deniedReason = if ($firstDenied.Count -gt 0) { $firstDenied[0].denied_reason } else { $null }
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Active profile</div><div class=""value compact"">$(HtmlEncode (Format-Value $isolatedLabEnforcementReport.active_profile))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Monitoring scope</div><div class=""value compact"">$(HtmlEncode (Format-Value $scopeMode))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Full-machine lab mode</div><div class=""value"">$(Badge $isolatedLabEnforcementReport.full_machine_lab_mode)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement enabled</div><div class=""value"">$(Badge $silradProcessWindowReport.enforcement_enabled)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Sysmon readiness</div><div class=""value"">$(Badge $readinessStatus)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Observed SILRAD event codes</div><div class=""value compact"">$(HtmlEncode $readinessObservedCodes)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate block observed</div><div class=""value"">$(Badge $isolatedLabEnforcementReport.aggregate_block_observed)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement attempted</div><div class=""value"">$(Badge $isolatedLabEnforcementReport.enforcement_attempted)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement successful</div><div class=""value"">$(Badge $isolatedLabEnforcementReport.enforcement_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement path</div><div class=""value compact"">$(HtmlEncode (Format-Value $isolatedLabEnforcementReport.enforcement_path))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate response latency ms</div><div class=""value compact"">$(HtmlEncode (Format-Value $isolatedLabEnforcementReport.immediate_response_latency_ms))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Enforcement denied count</div><div class=""value"">$(HtmlEncode (Format-Value $isolatedLabEnforcementReport.enforcement_denied_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Terminated process</div><div class=""value compact"">$(HtmlEncode (Format-Value $isolatedLabEnforcementReport.process_name))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Terminated process path</div><div class=""value compact"">$(HtmlEncode (Format-Value $isolatedLabEnforcementReport.process_path))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Denied reason</div><div class=""value compact"">$(HtmlEncode (Format-Value $deniedReason))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Action result</div><div class=""value compact"">$(HtmlEncode (Format-Value (Get-OptionalProperty $isolatedLabEnforcementReport 'first_immediate_action_result' (Get-OptionalProperty $silradProcessWindowReport 'first_immediate_action_result' $null))))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Never-kill denylist active</div><div class=""value"">$(Badge $isolatedLabEnforcementReport.never_kill_denylist_active)</div></div>")
    $html.Add("</div>")
} else {
    $html.Add("<p class=""empty"">No isolated_lab_enforcement_report.json found.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Advanced Ransomware-like Simulator</h2>")
if ($advancedRansomwareLikeReport) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Scenario</div><div class=""value compact"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.scenario))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files planned</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_planned))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files encrypted</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_encrypted))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files renamed</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_renamed))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files deleted</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_deleted))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Event-level SILRAD decision count</div><div class=""value"">$(HtmlEncode (Format-Value (Get-OptionalProperty $silradDecisionReport 'total_ml_decisions' $null)))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate block observed</div><div class=""value"">$(Badge $advancedRansomwareLikeReport.aggregate_block_observed)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate block timing</div><div class=""value compact"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.aggregate_block_timing))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Aggregate enforcement success</div><div class=""value"">$(Badge $advancedRansomwareLikeReport.aggregate_block_action_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate enforcement result</div><div class=""value compact"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.immediate_enforcement_result))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Immediate response latency ms</div><div class=""value compact"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.immediate_enforcement_response_latency_ms))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Final decision source</div><div class=""value compact"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.final_decision_source))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before aggregate block</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_encrypted_before_first_aggregate_block))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Encrypted before termination</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_encrypted_before_termination))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Restore successful</div><div class=""value"">$(Badge $advancedRansomwareLikeReport.restore_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Safety marker verified</div><div class=""value"">$(Badge $advancedRansomwareLikeReport.safety_marker_verified)</div></div>")
    $html.Add("</div>")
    if ([string]::Equals([string]$advancedRansomwareLikeReport.aggregate_block_timing, "late_after_worker_exit", [System.StringComparison]::OrdinalIgnoreCase)) {
        $html.Add("<p class=""note"">Aggregate block was observed only after the worker had already exited; this is a detection signal but not successful prevention.</p>")
    } elseif ($advancedRansomwareLikeReport.aggregate_block_action_successful -eq $true) {
        $html.Add("<p class=""note"">Aggregate enforcement successfully interrupted the workload.</p>")
    }
    $html.Add("<p class=""note"">action_result=$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.aggregate_block_action_result)); denied_reason=$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.aggregate_block_denied_reason)); latency_ms=$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.aggregate_response_latency_ms))</p>")
} else {
    $html.Add("<p class=""empty"">No advanced_ransomware_like_report.json found.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Benign Baseline Summary</h2>")
if ($benignBaseline) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Total benign scenarios</div><div class=""value"">$(HtmlEncode $benignBaseline.total_benign_scenarios)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Passed benign scenarios</div><div class=""value"">$(Badge $benignBaseline.passed_benign_scenarios)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Failed benign scenarios</div><div class=""value"">$(Badge $benignBaseline.failed_benign_scenarios)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">False positive blocks</div><div class=""value"">$(Badge $benignBaseline.false_positive_blocks)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">False positive warnings</div><div class=""value"">$(Badge $benignBaseline.false_positive_warnings)</div></div>")
    $html.Add("</div>")
    $html.Add("<table><thead><tr><th>Scenario</th><th>Expected</th><th>Allow</th><th>Warn</th><th>Block</th><th>Passed</th></tr></thead><tbody>")
    foreach ($scenario in @($benignBaseline.scenario_results)) {
        $html.Add("<tr><td>$(HtmlEncode $scenario.scenario)</td><td>$(HtmlEncode $scenario.expected_result)</td><td>$(HtmlEncode $scenario.allow_count)</td><td>$(HtmlEncode $scenario.warn_count)</td><td>$(HtmlEncode $scenario.block_count)</td><td>$(Badge $scenario.test_passed)</td></tr>")
    }
    $html.Add("</tbody></table>")
    if ($benignBaseline.false_positive_analysis) {
        $analysis = $benignBaseline.false_positive_analysis
        $html.Add("<h3>False Positive Analysis</h3>")
        $html.Add("<div class=""grid"">")
        $html.Add("<div class=""metric""><div class=""label"">False positive blocks</div><div class=""value"">$(Badge $analysis.false_positive_block_count)</div></div>")
        $html.Add("<div class=""metric""><div class=""label"">False positive warnings</div><div class=""value"">$(Badge $analysis.false_positive_warning_count)</div></div>")
        $html.Add("</div>")
        $failedBenign = @($analysis.failed_benign_scenarios)
        if ($failedBenign.Count -gt 0) {
            $html.Add("<table><thead><tr><th>Scenario</th><th>Category</th><th>Original decision</th><th>Final decision</th><th>Downgrade applied</th><th>Blocks</th><th>Max events</th><th>Max write intensity</th><th>Max creates</th><th>Max changes</th><th>Reason</th></tr></thead><tbody>")
            foreach ($item in $failedBenign) {
                $reasons = @($item.heuristic_reasons) -join "; "
                $reason = if ($item.downgrade_reason) { $item.downgrade_reason } else { $reasons }
                $html.Add("<tr><td>$(HtmlEncode $item.scenario)</td><td>$(HtmlEncode $item.likely_false_positive_category)</td><td>$(Badge $item.original_decision)</td><td>$(Badge $item.final_decision)</td><td>$(Badge $item.downgrade_applied)</td><td>$(HtmlEncode (Format-Value $item.block_count))</td><td>$(HtmlEncode (Format-Value $item.max_total_events))</td><td>$(HtmlEncode (Format-Value $item.max_estimated_write_intensity))</td><td>$(HtmlEncode (Format-Value $item.max_file_create_count))</td><td>$(HtmlEncode (Format-Value $item.max_file_change_count))</td><td>$(HtmlEncode $reason)</td></tr>")
            }
            $html.Add("</tbody></table>")
        }
        $recommendations = @($analysis.recommendations)
        if ($recommendations.Count -gt 0) {
            $html.Add("<ul class=""warnings"">")
            foreach ($recommendation in $recommendations) {
                $html.Add("<li>$(HtmlEncode $recommendation)</li>")
            }
            $html.Add("</ul>")
        }
    }
} else {
    $html.Add("<div class=""missing"">Missing report: benign_baseline_report.json</div>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Deprecated Local Experiment: File Activity ML</h2>")
$html.Add("<p class=""note"">Local File Activity ML model was evaluated as an experimental approach, but the current detection path uses the SILRAD Sysmon ML model.</p>")
if ($fileActivitySummarySource) {
    $modelAvailable = $true
    $trainingRows = if ($fileActivityMetrics -and $null -ne $fileActivityMetrics.total_rows) {
        $fileActivityMetrics.total_rows
    } elseif ($fileActivityMetadata -and $null -ne $fileActivityMetadata.total_rows) {
        $fileActivityMetadata.total_rows
    } else {
        "n/a"
    }
    $recommendedThreshold = if ($fileActivityEvaluation -and $null -ne $fileActivityEvaluation.recommended_threshold) {
        $fileActivityEvaluation.recommended_threshold
    } elseif ($fileActivityMetrics -and $null -ne $fileActivityMetrics.recommended_threshold) {
        $fileActivityMetrics.recommended_threshold
    } elseif ($fileActivityMetadata -and $null -ne $fileActivityMetadata.recommended_threshold) {
        $fileActivityMetadata.recommended_threshold
    } else {
        "n/a"
    }
    $metricSource = $fileActivitySummarySource
    $benignRows = "n/a"
    $suspiciousRows = "n/a"
    if ($fileActivityMetrics -and $fileActivityMetrics.class_distribution) {
        if ($fileActivityMetrics.class_distribution.PSObject.Properties.Name -contains "0") {
            $benignRows = $fileActivityMetrics.class_distribution."0"
        }
        if ($fileActivityMetrics.class_distribution.PSObject.Properties.Name -contains "1") {
            $suspiciousRows = $fileActivityMetrics.class_distribution."1"
        }
    }
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Model available</div><div class=""value"">$(Badge $modelAvailable)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Training rows</div><div class=""value"">$(HtmlEncode (Format-Value $trainingRows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Benign rows</div><div class=""value"">$(HtmlEncode (Format-Value $benignRows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Suspicious rows</div><div class=""value"">$(HtmlEncode (Format-Value $suspiciousRows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Accuracy</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.accuracy))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Precision</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.precision))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Recall</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.recall))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">F1-score</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.f1_score))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Recommended threshold</div><div class=""value"">$(HtmlEncode (Format-Value $recommendedThreshold))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Split strategy</div><div class=""value compact"">$(HtmlEncode (Format-Value $metricSource.split_strategy))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Group column</div><div class=""value compact"">$(HtmlEncode (Format-Value $metricSource.group_column))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Train rows</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.train_rows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Test rows</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.test_rows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Train groups</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.train_group_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Test groups</div><div class=""value"">$(HtmlEncode (Format-Value $metricSource.test_group_count))</div></div>")
    $html.Add("</div>")
    if ($metricSource.confusion_matrix) {
        $html.Add("<p class=""note"">Confusion matrix: $(HtmlEncode (($metricSource.confusion_matrix | ConvertTo-Json -Compress)))</p>")
    }
    if ($metricSource.split_strategy -eq "group_shuffle_split_by_run_id") {
        $html.Add("<p class=""note goodnote"">Validation is grouped by run_id.</p>")
    } elseif ($metricSource.possible_leakage_warning) {
        $html.Add("<div class=""warningbox"">$(HtmlEncode $metricSource.possible_leakage_warning)</div>")
    } else {
        $html.Add("<p class=""note"">Validation split: $(HtmlEncode (Format-Value $metricSource.validation_notes))</p>")
    }
} else {
    $html.Add("<div class=""missing"">Missing report: file_activity_model_metrics.json</div>")
}

$modelDecisionEvents = @()
if ($detection) {
    $modelDecisionEvents = @(@($detection.blocked_events) + @($detection.warn_events) | Where-Object {
        $null -ne $_.file_activity_model_decision -or $null -ne $_.file_activity_model_probability
    } | Sort-Object timestamp -Descending | Select-Object -First 10)
}
if ($modelDecisionEvents.Count -gt 0) {
    $html.Add("<table><thead><tr><th>Timestamp</th><th>Heuristic decision</th><th>ML decision</th><th>Probability</th><th>Threshold</th></tr></thead><tbody>")
    foreach ($item in $modelDecisionEvents) {
        $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(Badge $item.decision)</td><td>$(Badge $item.file_activity_model_decision)</td><td>$(HtmlEncode (Format-Value $item.file_activity_model_probability))</td><td>$(HtmlEncode (Format-Value $item.file_activity_model_threshold))</td></tr>")
    }
    $html.Add("</tbody></table>")
} else {
    $html.Add("<p class=""empty"">No file activity ML decisions recorded yet.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>File Activity ML Holdout Validation</h2>")
if ($fileActivityHoldout) {
    $f1Score = if ($null -ne $fileActivityHoldout.f1_score) { $fileActivityHoldout.f1_score } else { $fileActivityHoldout.f1 }
    $overlapCount = if ($null -ne $fileActivityHoldout.train_holdout_run_id_overlap_count) {
        $fileActivityHoldout.train_holdout_run_id_overlap_count
    } else {
        "n/a"
    }
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Rows</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.rows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Benign rows</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.benign_rows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Suspicious rows</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.suspicious_rows))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Accuracy</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.accuracy))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Precision</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.precision))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Recall</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.recall))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">F1-score</div><div class=""value"">$(HtmlEncode (Format-Value $f1Score))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">ROC AUC</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.roc_auc))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Threshold</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.threshold))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">False positive count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.false_positive_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">False negative count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityHoldout.false_negative_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Train/holdout overlap count</div><div class=""value"">$(HtmlEncode (Format-Value $overlapCount))</div></div>")
    $html.Add("</div>")
    if ($fileActivityHoldout.confusion_matrix) {
        $html.Add("<p class=""note"">Confusion matrix: $(HtmlEncode (($fileActivityHoldout.confusion_matrix | ConvertTo-Json -Compress)))</p>")
    }
    if ($fileActivityHoldout.possible_holdout_leakage_warning) {
        $html.Add("<div class=""warningbox"">$(HtmlEncode $fileActivityHoldout.possible_holdout_leakage_warning)</div>")
    }
    $html.Add("<p class=""note"">Holdout file: $(HtmlEncode (Format-Value $fileActivityHoldout.holdout_file))</p>")

    $scenarioBreakdown = @($fileActivityHoldout.scenario_breakdown)
    if ($scenarioBreakdown.Count -gt 0) {
        $html.Add("<h3>Scenario breakdown</h3>")
        $html.Add("<table><thead><tr><th>Scenario</th><th>Rows</th><th>Expected</th><th>Accuracy</th><th>False positives</th><th>False negatives</th><th>Avg probability</th><th>Max probability</th></tr></thead><tbody>")
        foreach ($item in $scenarioBreakdown) {
            $html.Add("<tr><td>$(HtmlEncode $item.scenario)</td><td>$(HtmlEncode (Format-Value $item.rows))</td><td>$(HtmlEncode $item.expected_result)</td><td>$(HtmlEncode (Format-Value $item.accuracy))</td><td>$(HtmlEncode (Format-Value $item.false_positive_count))</td><td>$(HtmlEncode (Format-Value $item.false_negative_count))</td><td>$(HtmlEncode (Format-Value $item.average_probability))</td><td>$(HtmlEncode (Format-Value $item.max_probability))</td></tr>")
        }
        $html.Add("</tbody></table>")
    }
} else {
    $html.Add("<p class=""empty"">Holdout validation report is not available yet.</p>")
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>File Activity ML Comparison</h2>")
if ($fileActivityComparison) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Model available count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.model_available_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Model unavailable count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.model_unavailable_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Agreement count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.agreement_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Disagreement count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.disagreement_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">ML higher count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.ml_higher_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Heuristic higher count</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.heuristic_higher_count))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Average ML probability</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.average_ml_probability))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Max ML probability</div><div class=""value"">$(HtmlEncode (Format-Value $fileActivityComparison.max_ml_probability))</div></div>")
    $html.Add("</div>")
    $disagreements = @($fileActivityComparison.latest_disagreements)
    if ($disagreements.Count -gt 0) {
        $html.Add("<table><thead><tr><th>Timestamp</th><th>Heuristic original</th><th>Heuristic final</th><th>Downgrade</th><th>ML</th><th>ML probability</th><th>Final</th><th>Total events</th><th>Write intensity</th><th>Renames</th><th>Reason</th></tr></thead><tbody>")
        foreach ($item in $disagreements | Select-Object -First 10) {
            $reason = if ($item.downgrade_reason) { $item.downgrade_reason } else { $item.reason }
            $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(Badge $item.heuristic_original_decision)</td><td>$(Badge $item.heuristic_final_decision)</td><td>$(Badge $item.downgrade_applied)</td><td>$(Badge $item.ml_decision)</td><td>$(HtmlEncode (Format-Value $item.ml_probability))</td><td>$(Badge $item.final_decision)</td><td>$(HtmlEncode (Format-Value $item.total_file_events))</td><td>$(HtmlEncode (Format-Value $item.estimated_write_intensity))</td><td>$(HtmlEncode (Format-Value $item.file_rename_count))</td><td>$(HtmlEncode $reason)</td></tr>")
        }
        $html.Add("</tbody></table>")
    } else {
        $html.Add("<p class=""empty"">No heuristic/ML disagreements recorded yet.</p>")
    }
    $scenarioBreakdown = @($fileActivityComparison.scenario_breakdown)
    if ($scenarioBreakdown.Count -gt 0) {
        $html.Add("<h3>Scenario breakdown</h3>")
        $html.Add("<table><thead><tr><th>Scenario</th><th>Type</th><th>Total</th><th>Agreement</th><th>Disagreement</th><th>ML higher</th><th>Heuristic higher</th><th>Avg ML probability</th><th>Max ML probability</th><th>Final blocks</th></tr></thead><tbody>")
        foreach ($item in $scenarioBreakdown) {
            $html.Add("<tr><td>$(HtmlEncode $item.scenario)</td><td>$(HtmlEncode $item.scenario_type)</td><td>$(HtmlEncode (Format-Value $item.total_decisions))</td><td>$(HtmlEncode (Format-Value $item.agreement_count))</td><td>$(HtmlEncode (Format-Value $item.disagreement_count))</td><td>$(HtmlEncode (Format-Value $item.ml_higher_count))</td><td>$(HtmlEncode (Format-Value $item.heuristic_higher_count))</td><td>$(HtmlEncode (Format-Value $item.average_ml_probability))</td><td>$(HtmlEncode (Format-Value $item.max_ml_probability))</td><td>$(Badge $item.final_block_count)</td></tr>")
        }
        $html.Add("</tbody></table>")
    }
} else {
    if ($expectedReports -contains "file_activity_model_comparison_report.json") {
        $html.Add("<div class=""missing"">Missing report: file_activity_model_comparison_report.json</div>")
    } else {
        $html.Add("<p class=""empty"">File activity ML comparison is not expected for this measurement type.</p>")
    }
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Detection Summary</h2>")
if ($detection) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Total decisions</div><div class=""value"">$(HtmlEncode $detection.total_decisions)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Allow</div><div class=""value"">$(Badge $detection.allow_count)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Warn</div><div class=""value"">$(Badge $detection.warn_count)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Block</div><div class=""value"">$(Badge $detection.block_count)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Average probability</div><div class=""value"">$(HtmlEncode (Format-Value $detection.average_probability))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Max probability</div><div class=""value"">$(HtmlEncode (Format-Value $detection.max_probability))</div></div>")
    $html.Add("</div>")
} else {
    $html.Add((MissingSection "detection_report.json"))
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Alert Summary</h2>")
if ($alert) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Alert count</div><div class=""value"">$(HtmlEncode $alert.alert_count)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Medium alerts</div><div class=""value"">$(Badge $alert.medium_alert_count)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">High alerts</div><div class=""value"">$(Badge $alert.high_alert_count)</div></div>")
    $html.Add("</div>")
    $latestAlerts = @($alert.latest_alerts)
    if ($latestAlerts.Count -gt 0) {
        $html.Add("<table><thead><tr><th>Timestamp</th><th>Severity</th><th>Source</th><th>Decision</th><th>Reason</th></tr></thead><tbody>")
        foreach ($item in $latestAlerts | Select-Object -First 10) {
            $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(Badge $item.severity)</td><td>$(HtmlEncode $item.source)</td><td>$(Badge $item.decision)</td><td>$(HtmlEncode $item.reason)</td></tr>")
        }
        $html.Add("</tbody></table>")
    } else {
        $html.Add("<p class=""empty"">No latest alerts.</p>")
    }
} else {
    $html.Add((MissingSection "alert_report.json"))
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Attribution Summary</h2>")
$hasAttributionSource = $alert -or $controlledTerminationSuccessful
if ($hasAttributionSource) {
    $attributedAlerts = if ($alert -and $null -ne $alert.attributed_alerts_count) { [int]$alert.attributed_alerts_count } else { 0 }
    $unattributedAlerts = if ($alert -and $null -ne $alert.unattributed_alerts_count) { [int]$alert.unattributed_alerts_count } else { 0 }
    if ($controlledTerminationSuccessful -and $attributedAlerts -lt 1) {
        $attributedAlerts = 1
    }
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Attributed alerts</div><div class=""value"">$(HtmlEncode (Format-Value $attributedAlerts))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Unattributed alerts</div><div class=""value"">$(HtmlEncode (Format-Value $unattributedAlerts))</div></div>")
    $html.Add("</div>")
    $latestAttributed = if ($alert) { @($alert.latest_attributed_events) } else { @() }
    if ($latestAttributed.Count -gt 0) {
        $html.Add("<table><thead><tr><th>Timestamp</th><th>Decision</th><th>Process</th><th>PID</th><th>Confidence</th><th>Reason</th></tr></thead><tbody>")
        foreach ($item in $latestAttributed | Select-Object -First 10) {
            $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(Badge $item.decision)</td><td>$(HtmlEncode $item.process_name)</td><td>$(HtmlEncode (Format-Value $item.process_id))</td><td>$(HtmlEncode (Format-Value $item.confidence))</td><td>$(HtmlEncode $item.reason)</td></tr>")
        }
        if ($controlledTerminationSuccessful) {
            $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $controlledTermination.generated_at))</td><td>$(Badge 'block')</td><td>$(HtmlEncode $controlledTermination.worker_process_name)</td><td>$(HtmlEncode (Format-Value $controlledTermination.worker_process_id))</td><td>1.0</td><td>controlled_worker_state / controlled_termination_report</td></tr>")
        }
        $html.Add("</tbody></table>")
    } elseif ($controlledTerminationSuccessful) {
        $html.Add("<table><thead><tr><th>Timestamp</th><th>Decision</th><th>Process</th><th>PID</th><th>Confidence</th><th>Reason</th></tr></thead><tbody>")
        $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $controlledTermination.generated_at))</td><td>$(Badge 'block')</td><td>$(HtmlEncode $controlledTermination.worker_process_name)</td><td>$(HtmlEncode (Format-Value $controlledTermination.worker_process_id))</td><td>1.0</td><td>controlled_worker_state / controlled_termination_report</td></tr>")
        $html.Add("</tbody></table>")
    } else {
        $html.Add("<p class=""empty"">No attributed alert events.</p>")
    }
} else {
    $html.Add((MissingSection "alert_report.json"))
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Controlled Termination Summary</h2>")
if ($controlledTermination) {
    $testPassed = if ($controlledTermination.evaluation_result) {
        $controlledTermination.evaluation_result.test_passed
    } else {
        $null
    }
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Scenario</div><div class=""value compact"">$(HtmlEncode $controlledTermination.scenario)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Worker process</div><div class=""value compact"">$(HtmlEncode $controlledTermination.worker_process_name)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Worker PID</div><div class=""value"">$(HtmlEncode (Format-Value $controlledTermination.worker_process_id))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Termination attempted</div><div class=""value"">$(Badge $controlledTermination.controlled_termination_attempted)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Termination successful</div><div class=""value"">$(Badge $controlledTermination.controlled_termination_successful)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Real action result</div><div class=""value compact"">$(HtmlEncode (Format-Value $controlledTermination.real_action_result))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Denied terminations</div><div class=""value"">$(HtmlEncode (Format-Value $controlledTermination.denied_terminations))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Test passed</div><div class=""value"">$(Badge $testPassed)</div></div>")
    $html.Add("</div>")
} else {
    if ($expectedReports -contains "controlled_termination_report.json") {
        $html.Add("<div class=""missing"">Missing report: controlled_termination_report.json</div>")
    } else {
        $html.Add("<p class=""empty"">Controlled termination report is not expected for this measurement type.</p>")
    }
}
$html.Add("</section>")

$html.Add("<section class=""section""><h2>Response Summary</h2>")
if ($response) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Total response actions</div><div class=""value"">$(HtmlEncode $response.total_response_actions)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">DryRun actions</div><div class=""value"">$(Badge $response.dry_run_actions)</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Real actions</div><div class=""value"">$(Badge $response.real_actions)</div></div>")
    $html.Add("</div>")
    $latestActions = @($response.latest_actions)
    if ($latestActions.Count -gt 0) {
        $html.Add("<table><thead><tr><th>Timestamp</th><th>Source</th><th>Planned action</th><th>Reason</th></tr></thead><tbody>")
        foreach ($item in $latestActions | Select-Object -First 10) {
            $html.Add("<tr><td>$(HtmlEncode (Format-HumanLocalDateTime $item.timestamp))</td><td>$(HtmlEncode $item.source)</td><td>$(HtmlEncode $item.planned_action)</td><td>$(HtmlEncode $item.reason)</td></tr>")
        }
        $html.Add("</tbody></table>")
    } else {
        $html.Add("<p class=""empty"">No latest response actions.</p>")
    }
} else {
    $html.Add((MissingSection "response_report.json"))
}
$html.Add("</section>")

$html.Add("</main>")
$html.Add("</body>")
$html.Add("</html>")

$dashboardDirectory = Split-Path -Parent $dashboardPath
if (-not [string]::IsNullOrWhiteSpace($dashboardDirectory)) {
    New-Item -ItemType Directory -Force -Path $dashboardDirectory | Out-Null
}

$html | Set-Content -LiteralPath $dashboardPath -Encoding UTF8
Write-ExportPerformanceReport -LogsDirectory $logsDirectory -MeasurementId $MeasurementId

if (-not $Quiet) {
    Write-Host "Dashboard exported:"
    Write-Host "  $dashboardPath"
}

