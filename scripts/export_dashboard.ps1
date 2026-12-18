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
. (Join-Path $PSScriptRoot "measurement_export_scope.ps1")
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
        $report = Read-MeasurementExportReport $path
        if (-not $report -and $MissingReports) { $MissingReports.Add("$FileName (not bound to this measurement)") }
        return $report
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
    if ($text -in @("healthy", "passed", "allow")) {
        return "good"
    }

    if ($text -in @("warning", "warn", "degraded", "medium", "partial", "partial_pass", "inconclusive")) {
        return "warn"
    }

    if ($text -in @("block", "high", "failed", "unhealthy", "insufficient")) {
        return "bad"
    }

    return "neutral"
}

function Badge {
    param($Value)

    $text = Format-Value $Value
    $class = BadgeClass $text
    if ($text -eq "partial_pass") { $text = "partial pass" }
    return "<span class=""badge $class"">$(HtmlEncode $text)</span>"
}

function Format-ProcessName {
    param($Image)
    if ([string]::IsNullOrWhiteSpace([string]$Image)) { return "—" }
    return ([string]$Image -split '[\\/]')[-1]
}

function Format-ReportTime {
    param($Value)
    $formatted = Format-HumanLocalDateTime $Value
    if ($formatted -match ' (\d{2}:\d{2}:\d{2})$') { return $Matches[1] }
    return $formatted
}

function Add-ReportMetrics {
    param([System.Collections.IDictionary]$Values)
    $html.Add('<dl class="facts">')
    foreach ($entry in $Values.GetEnumerator()) {
        if ($null -eq $entry.Value -or [string]::IsNullOrWhiteSpace([string]$entry.Value)) { continue }
        $html.Add("<div><dt>$(HtmlEncode $entry.Key)</dt><dd>$(HtmlEncode (Format-Value $entry.Value))</dd></div>")
    }
    $html.Add('</dl>')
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
        return Read-MeasurementExportReport $Path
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

$runMetadata = Initialize-MeasurementExportScope -SourceDirectory $sourceDirectory -RequestedMeasurementId $MeasurementId
$MeasurementName = [string]$runMetadata.measurement_name
$MeasurementType = [string]$runMetadata.measurement_type
$MeasurementId = [string]$runMetadata.measurement_id
$measurementScope = Get-CurrentMeasurementScope -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory -MeasurementId $MeasurementId
$expectedReports = @(Get-ExpectedReportNames -MeasurementType $MeasurementType -Metadata $runMetadata)

$missingReports = [System.Collections.Generic.List[string]]::new()
$health = Read-OptionalJson -Directory $sourceDirectory -FileName "health_status.json" -MissingReports $(if ($expectedReports -contains "health_status.json") { $missingReports } else { $null })
$testReport = Read-OptionalJson -Directory $sourceDirectory -FileName "test_evaluation_report.json" -MissingReports $(if ($expectedReports -contains "test_evaluation_report.json") { $missingReports } else { $null })
$detection = Read-OptionalJson -Directory $sourceDirectory -FileName "detection_report.json" -MissingReports $(if ($expectedReports -contains "detection_report.json") { $missingReports } else { $null })
$alert = Read-OptionalJson -Directory $sourceDirectory -FileName "alert_report.json" -MissingReports $(if ($expectedReports -contains "alert_report.json") { $missingReports } else { $null })
$response = Read-OptionalJson -Directory $sourceDirectory -FileName "response_report.json" -MissingReports $(if ($expectedReports -contains "response_report.json") { $missingReports } else { $null })
# The shared export reader already validates the complete report, including
# nested rows. Never reconstruct missing results from shared live JSONL logs.
$fileActivityMetrics = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_metrics.json")
$fileActivityEvaluation = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_evaluation.json")
$fileActivityMetadata = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_metadata.json")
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
if (-not $fileActivityHoldout -and $expectedReports -contains "file_activity_model_holdout_report.json") {
    $missingReports.Add("file_activity_model_holdout_report.json")
}
$fileActivityComparison = Read-OptionalJsonPath (Join-Path $sourceDirectory "file_activity_model_comparison_report.json")
if (-not $fileActivityComparison -and $expectedReports -contains "file_activity_model_comparison_report.json") {
    $missingReports.Add("file_activity_model_comparison_report.json")
}
$benignBaselinePath = Join-Path $sourceDirectory "benign_baseline_report.json"
$benignBaseline = if (Test-Path -LiteralPath $benignBaselinePath) {
    try {
        Read-MeasurementExportReport $benignBaselinePath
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
        Read-MeasurementExportReport $controlledTerminationPath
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
$controlledEncryptionPrevention = Read-OptionalJsonPath (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json")
$advancedRansomwareLikeReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "advanced_ransomware_like_report.json")
$isolatedLabEnforcementReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "isolated_lab_enforcement_report.json")
$silradDecisionReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "silrad_ml_decision_report.json")
$silradProcessWindowReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "silrad_process_window_report.json")
$sysmonCoverageReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "sysmon_event_coverage_report.json")
$sysmonReadinessReport = Read-OptionalJsonPath (Join-Path $sourceDirectory "sysmon_silrad_readiness_report.json")
$testReport = Update-TestReportAggregateScenarioFields `
    -TestReport $testReport `
    -SilradProcessWindowReport $silradProcessWindowReport `
    -AdvancedRansomwareLikeReport $advancedRansomwareLikeReport `
    -IsolatedLabEnforcementReport $isolatedLabEnforcementReport `
    -ControlledEncryptionPreventionReport $controlledEncryptionPrevention
$profileMetadata = Read-OptionalJsonPath (Join-Path $sourceDirectory "profile_measurement_metadata.json")
$measurementContext = Read-OptionalJsonPath (Join-Path $sourceDirectory "current_measurement_context.json")

$controlledEncryptionRuns = @()
$simulatorRunDirectory = Join-Path $sourceDirectory "simulator_runs"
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
$measurementStartedAt = Format-HumanLocalDateTime $runMetadata.started_at
$measurementFinishedAt = Format-HumanLocalDateTime $runMetadata.finished_at
if ($measurementStartedAt -match '^\S+ ' -and $measurementFinishedAt.StartsWith($Matches[0])) {
    $measurementFinishedAt = Format-ReportTime $runMetadata.finished_at
}
$measurementDuration = if ($runMetadata -and $null -ne $runMetadata.duration_seconds) { "$($runMetadata.duration_seconds)s" } else { "unknown" }
$isFinalMeasurementSource = Test-FinalMeasurementSource -SourceDirectory $sourceDirectory -LogsDirectory $logsDirectory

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
$exportQuality = Get-MeasurementExportQuality -Metadata $runMetadata -TestReport $testReport
$inconclusiveCount = @($testReport.scenario_results | Where-Object evaluation_status -eq "inconclusive").Count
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
.meta { display: flex; gap: 6px 12px; flex-wrap: wrap; color: #dbeafe; font-size: 14px; }
.meta span { min-width: 0; }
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
  display: inline-block;
  padding: 2px 6px;
  border-radius: 4px;
  font-weight: 650;
  font-size: 13px;
  white-space: nowrap;
}
.good { color: var(--good); background: var(--good-bg); }
.warn { color: var(--warn); background: var(--warn-bg); }
.bad { color: var(--bad); background: var(--bad-bg); }
.neutral { color: var(--neutral); background: var(--neutral-bg); }
table { width: 100%; border-collapse: collapse; font-size: 14px; font-variant-numeric: tabular-nums; }
th, td { text-align: left; padding: 9px 10px; border-bottom: 1px solid var(--line); vertical-align: top; }
th { color: var(--muted); font-size: 13px; white-space: nowrap; }
.table-scroll { overflow-x: auto; margin: 0 -4px; padding: 0 4px; }
.table-scroll:focus-visible { outline: 2px solid #0969da; outline-offset: 3px; }
.sample td { white-space: nowrap; }
.sample td:last-child { white-space: normal; }
.sample .process { max-width: 24rem; overflow-wrap: break-word; white-space: normal; }
.scenario-results th:first-child { min-width: 9rem; }
.scenario-results th:last-child { min-width: 16rem; }
.facts { display: flex; flex-wrap: wrap; column-gap: 32px; row-gap: 12px; margin: 0 0 12px; }
.facts dt { color: var(--muted); font-size: 13px; }
.facts dd { margin: 2px 0 0; font-size: 15px; font-weight: 600; }
details { margin-top: 12px; }
summary { color: #155096; cursor: pointer; }
details[open] summary { margin-bottom: 8px; }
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
$html.Add("<style>header,main,.section{min-width:0;max-width:100%}.meta span,.value,.note{overflow-wrap:break-word}@media(max-width:600px){header,main,.section{padding:16px}h1{font-size:23px}}</style>")
$html.Add("</head>")
$html.Add("<body>")
$html.Add("<header>")
$html.Add("<h1>$(HtmlEncode $MeasurementName)</h1>")
if ($runMetadata.reconstructed_from_existing_logs) {
    $html.Add('<div class="meta">Újraértékelés a mérés eredeti naplóiból</div>')
}
if ($runMetadata.mode -ne "holdout_evaluation") {
$html.Add("<div class=""meta"">")
$html.Add("<span>$(HtmlEncode $activeProfile)</span>")
if ($dryRun -eq $true) { $html.Add("<span>· Dry run</span>") }
$html.Add("</div>")
}
$html.Add("<div class=""meta secondary"">")
$html.Add("<span>Export source: $(HtmlEncode $exportSourceRelative)</span>")
$html.Add("<span>$(HtmlEncode $measurementStartedAt) – $(HtmlEncode $measurementFinishedAt)</span>")
if ($measurementDuration -ne "unknown") { $html.Add("<span>($(HtmlEncode $measurementDuration))</span>") }
$html.Add("</div>")
$qualityLabel = if ($exportQuality.status -eq "complete") { "Teljes" } elseif ($exportQuality.status -eq "incomplete") { "Hiányos" } else { "Nem igazolt" }
if ($runMetadata.mode -eq "holdout_evaluation") {
    $html.Add("<div class=""meta secondary"">Offline értékelés · $(HtmlEncode $runMetadata.holdout_source)</div>")
} elseif ($exportQuality.status -eq "complete" -and -not $exportQuality.reasons.Count) {
    $html.Add('<div class="meta secondary">Adatgyűjtés teljessége: Teljes</div>')
}
$html.Add("</header>")
$html.Add("<main>")
if ($exportQuality.status -ne "complete" -or $exportQuality.reasons.Count) {
    $html.Add("<section class=""section""><h2>Adatgyűjtés teljessége: $(HtmlEncode $qualityLabel)</h2>")
    foreach ($reason in $exportQuality.reasons) { $html.Add("<p class=""note"">$(HtmlEncode $reason)</p>") }
    $html.Add("</section>")
}

if ($missingReports.Count -gt 0) {
    $html.Add("<section class=""section""><h2>Missing Reports</h2>")
    foreach ($missing in $missingReports) {
        $html.Add((MissingSection $missing))
    }
    $html.Add("</section>")
}

if ($testReport -and $testReport.scenario_results) {
    $html.Add('<section class="section"><h2>Test Summary</h2>')
    Add-ReportMetrics ([ordered]@{
        'Test cases' = @($testReport.scenario_results).Count
        'Passed' = $testReport.passed_scenarios
        'Partial' = @($testReport.scenario_results | Where-Object evaluation_status -eq 'partial_pass').Count
        'Failed' = $testReport.failed_scenarios
        'Inconclusive' = if ($inconclusiveCount) { $inconclusiveCount }
    })
    $html.Add('<table class="scenario-results"><thead><tr><th>Scenario</th><th>Result</th><th>Allow</th><th>Warn</th><th>Block</th><th>Explanation</th></tr></thead><tbody>')
    foreach ($scenario in $testReport.scenario_results) {
        $html.Add("<tr><td>$(HtmlEncode $scenario.scenario)</td><td>$(Badge $scenario.evaluation_status)</td><td>$(HtmlEncode (Format-Value $scenario.allow_count))</td><td>$(HtmlEncode (Format-Value $scenario.warn_count))</td><td>$(HtmlEncode (Format-Value $scenario.block_count))</td><td>$(HtmlEncode $scenario.evaluation_reason)</td></tr>")
    }
    $html.Add('</tbody></table>')
    if ($dryRun -eq $true) {
        $html.Add('<p class="note">Block decisions in this dry run represent proposed actions.</p>')
    }
    $html.Add('</section>')
}

$readinessStatus = Get-OptionalProperty $sysmonReadinessReport 'readiness_status'
$readinessObservedCodes = @($sysmonReadinessReport.observed_silrad_event_codes) -join ', '
if ($sysmonCoverageReport -or $sysmonReadinessReport -or ($health -and $health.overall_status -ne 'healthy')) {
    $html.Add('<section class="section"><h2>Sysmon Event Coverage</h2>')
    Add-ReportMetrics ([ordered]@{
        'Readiness' = $readinessStatus
        'Events received by agent' = $sysmonCoverageReport.total_sysmon_events_seen
        'Events in test directory' = $sysmonCoverageReport.test_directory_event_count
        'File events' = $sysmonCoverageReport.file_related_event_count
    })
    if ($sysmonReadinessReport.log_error) {
        $html.Add("<p class=""note"">$(HtmlEncode $sysmonReadinessReport.log_error)</p>")
    }
    if ($sysmonCoverageReport.file_event_coverage_warning -and $sysmonCoverageReport.warning_text) {
        $html.Add("<p class=""note"">$(HtmlEncode $sysmonCoverageReport.warning_text)</p>")
    }
    if ($health -and $health.overall_status -ne 'healthy') {
        foreach ($warning in @($health.warnings | Where-Object { $_ })) {
            $html.Add("<p class=""note"">$(HtmlEncode $warning)</p>")
        }
    }
    $html.Add('</section>')
}

if ($silradDecisionReport) {
    $html.Add('<section class="section"><h2>Primary Detection Model</h2>')
    $modelName = Get-SilradReportModelName $silradDecisionReport
    $mode = switch ($silradDecisionReport.decision_mode) {
        'ReportingOnly' { 'Reporting only' }
        'MlAdvisory' { 'Advisory' }
        'MlEnforced' { 'Enforced' }
        default { $silradDecisionReport.decision_mode }
    }
    Add-ReportMetrics ([ordered]@{
        'Model' = $modelName
        'Features' = $silradDecisionReport.feature_count
        'Mode' = $mode
        'Predictions' = $silradDecisionReport.total_ml_decisions
        'Allow' = $silradDecisionReport.ml_allow_count
        'Warn' = $silradDecisionReport.ml_warn_count
        'Block' = $silradDecisionReport.ml_block_count
        'Highest score' = if ($silradDecisionReport.total_ml_decisions -gt 0) { $silradDecisionReport.max_ml_probability }
    })
    if ($silradDecisionReport.silrad_using_mock_model -eq $true) {
        $html.Add('<p class="note">Mock model used for this measurement.</p>')
    }
    if ($silradDecisionReport.total_ml_decisions -gt 0) {
        $thresholds = @(
            if ($null -ne $silradDecisionReport.warn_threshold) { "warn $(Format-Value $silradDecisionReport.warn_threshold)" }
            if ($null -ne $silradDecisionReport.block_threshold) { "block $(Format-Value $silradDecisionReport.block_threshold)" }
        )
        if ($thresholds.Count) {
            $html.Add("<p class=""note"">Model thresholds · $(HtmlEncode ($thresholds -join ' · '))</p>")
        }
    } elseif ($silradDecisionReport.min_events) {
        $html.Add("<p class=""note"">Inconclusive. No scored windows. Each process needs at least $(HtmlEncode $silradDecisionReport.min_events) events.</p>")
    } else {
        $html.Add('<p class="note">No model predictions recorded.</p>')
    }
    $latest = @($silradDecisionReport.latest_decisions | Where-Object { $_ } | Sort-Object timestamp -Descending | Select-Object -First 10)
    if ($latest.Count) {
        $html.Add("<details><summary>Recent model decisions ($($latest.Count))</summary>")
        $html.Add('<table class="sample"><thead><tr><th>Time</th><th>Event ID</th><th>Process</th><th>Model</th><th>Score</th><th>Final</th><th>Decision source</th></tr></thead><tbody>')
        foreach ($item in $latest) {
            $decisionSource = switch ($item.final_decision_source) {
                'HEURISTIC_BASELINE' { 'Heuristic' }
                'FILE_ACTIVITY_HEURISTIC' { 'File activity heuristic' }
                'SILRAD_ML_MODEL' { 'SILRAD model' }
                'SILRAD_PROCESS_EVENT_MODEL' { 'SILRAD v2' }
                default { ([string]$item.final_decision_source).Replace('_', ' ') }
            }
            $html.Add("<tr><td>$(HtmlEncode (Format-ReportTime $item.timestamp))</td><td>$(HtmlEncode (Format-Value $item.event_code))</td><td class=""process"">$(HtmlEncode (Format-ProcessName $item.image))</td><td>$(Badge $item.ml_decision)</td><td>$(HtmlEncode (Format-Value $item.ml_probability))</td><td>$(Badge $item.final_decision)</td><td>$(HtmlEncode $decisionSource)</td></tr>")
        }
        $html.Add('</tbody></table></details>')
    }
    $html.Add('</section>')
}

if ($silradProcessWindowReport -and ($silradProcessWindowReport.aggregation_enabled -eq $true -or $silradProcessWindowReport.total_windows -gt 0)) {
    $html.Add('<section class="section"><h2>Process Window Aggregation</h2>')
    Add-ReportMetrics ([ordered]@{
        'Windows' = $silradProcessWindowReport.total_windows
        'Allow' = $silradProcessWindowReport.allow_windows
        'Warn' = $silradProcessWindowReport.warn_windows
        'Block' = $silradProcessWindowReport.block_windows
        'Highest window score' = if ($silradProcessWindowReport.total_windows -gt 0) { $silradProcessWindowReport.max_aggregate_score }
        'Successful actions' = if ($silradProcessWindowReport.enforcement_enabled) { $silradProcessWindowReport.enforcement_success_count }
    })
    if ($silradProcessWindowReport.aggregate_block_timing -eq 'late_after_worker_exit') {
        $html.Add('<p class="note">The block signal arrived after the test process exited.</p>')
    }
    $topWindows = @($silradProcessWindowReport.top_windows |
        Where-Object { $_.aggregate_decision -in @('warn', 'block') } | Select-Object -First 10)
    if ($topWindows.Count) {
        $html.Add("<details><summary>Highest-scoring flagged windows ($($topWindows.Count))</summary>")
        $html.Add('<table class="sample"><thead><tr><th>Process</th><th>PID</th><th>Start</th><th>Events</th><th>Created</th><th>Deleted</th><th>Score</th><th>Decision</th></tr></thead><tbody>')
        foreach ($item in $topWindows) {
            $html.Add("<tr><td class=""process"">$(HtmlEncode (Format-ProcessName $item.process_name))</td><td>$(HtmlEncode (Format-Value $item.process_id))</td><td>$(HtmlEncode (Format-ReportTime $item.window_start))</td><td>$(HtmlEncode (Format-Value $item.total_event_count))</td><td>$(HtmlEncode (Format-Value $item.file_create_count))</td><td>$(HtmlEncode (Format-Value $item.file_delete_count))</td><td>$(HtmlEncode (Format-Value $item.silrad_aggregate_score))</td><td>$(Badge $item.aggregate_decision)</td></tr>")
        }
        $html.Add('</tbody></table></details>')
    }
    $html.Add('</section>')
}

if ($controlledEncryptionRuns.Count -gt 0) {
    $html.Add('<section class="section"><h2>Controlled Real Encryption</h2>')
    $latestEncryptionRun = $controlledEncryptionRuns[0]
    Add-ReportMetrics ([ordered]@{
        'Test files encrypted' = $latestEncryptionRun.files_encrypted
        'Encrypted before first window block' = if ($controlledEncryptionRuns.Count -eq 1 -and $silradProcessWindowReport.block_windows -gt 0) {
            $silradProcessWindowReport.files_encrypted_before_first_aggregate_block
        }
        'Restore available' = if ($null -ne $latestEncryptionRun.restore_available) {
            if ($latestEncryptionRun.restore_available) { 'Yes' } else { 'No' }
        }
    })
    $html.Add('</section>')
}

if ($controlledEncryptionPrevention) {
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
}

if ($isolatedLabEnforcementReport) {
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
}

if ($advancedRansomwareLikeReport) {
$html.Add("<section class=""section""><h2>Advanced Ransomware-like Simulator</h2>")
if ($advancedRansomwareLikeReport) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Scenario</div><div class=""value compact"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.scenario))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files planned</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_planned))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files encrypted</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_encrypted))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files renamed</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_renamed))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">Files deleted</div><div class=""value"">$(HtmlEncode (Format-Value $advancedRansomwareLikeReport.files_deleted))</div></div>")
    $html.Add("<div class=""metric""><div class=""label"">SafeWorker SILRAD decisions</div><div class=""value"">$(HtmlEncode (Format-Value (Get-OptionalProperty $silradDecisionReport 'total_safeworker_ml_decisions' $null)))</div></div>")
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
}

if ($benignBaseline) {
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
}

if ($fileActivitySummarySource) {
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
}

if ($fileActivityHoldout) {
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
}

if ($fileActivityComparison.model_available_count -gt 0) {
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
}

if ($detection -and -not $testReport -and -not $silradDecisionReport) {
$html.Add("<section class=""section""><h2>Detection Summary</h2>")
if ($detection) {
    $html.Add("<div class=""grid"">")
    $html.Add("<div class=""metric""><div class=""label"">Total evaluations (ML + heuristic)</div><div class=""value"">$(HtmlEncode $detection.total_decisions)</div></div>")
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
}

if ($alert -or $response) {
    $html.Add('<section class="section"><h2>Alerts and Response</h2>')
    Add-ReportMetrics ([ordered]@{
        'Alerts' = $alert.alert_count
        'High-severity alerts' = $alert.high_alert_count
        'Proposed actions' = $response.dry_run_actions
        'Real actions' = $response.real_actions
        'Confirmed terminations' = $response.successful_test_terminations
    })
    $html.Add('</section>')
}

if ($controlledTermination) {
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
}

$html.Add("</main>")
$html.Add("</body>")
$html.Add("</html>")

$dashboardDirectory = Split-Path -Parent $dashboardPath
if (-not [string]::IsNullOrWhiteSpace($dashboardDirectory)) {
    New-Item -ItemType Directory -Force -Path $dashboardDirectory | Out-Null
}

# Keep scrollbars at the table, so headings and notes remain in view on phones.
$document = ($html -join [Environment]::NewLine).Replace('<table', '<div class="table-scroll" tabindex="0" role="region" aria-label="Report table"><table').Replace('</table>', '</table></div>')
$document | Set-Content -LiteralPath $dashboardPath -Encoding UTF8
Write-MeasurementExportManifest -Path (Join-Path $dashboardDirectory "export_manifest.json")

if (-not $Quiet) {
    Write-Host "Dashboard exported:"
    Write-Host "  $dashboardPath"
}

