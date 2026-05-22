param(
    [string]$InputDirectory,
    [string]$OutputDirectory
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")
Initialize-ExportPerformance

function Format-Value {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return "n/a"
    }

    return [string]$Value
}

$sourceDirectory = if ([string]::IsNullOrWhiteSpace($InputDirectory)) {
    $logsDirectory
} elseif ([System.IO.Path]::IsPathRooted($InputDirectory)) {
    $InputDirectory
} else {
    Join-Path $repoRoot $InputDirectory
}
$inputPath = Join-Path $sourceDirectory "test_evaluation_report.json"
$resolvedOutputDirectory = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $logsDirectory
} else {
    if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $OutputDirectory
    } else {
        Join-Path $repoRoot $OutputDirectory
    }
}

New-Item -ItemType Directory -Force -Path $resolvedOutputDirectory | Out-Null
$markdownPath = Join-Path $resolvedOutputDirectory "test_evaluation_summary.md"
$csvPath = Join-Path $resolvedOutputDirectory "test_evaluation_summary.csv"

if (-not (Test-Path -LiteralPath $inputPath)) {
    throw "Input report not found: $inputPath"
}

$report = Get-Content -LiteralPath $inputPath -Raw | ConvertFrom-Json
$runMetadata = Read-MeasurementJson (Join-Path $sourceDirectory "run_metadata.json")
if ($runMetadata) {
    $report = Set-TestReportMeasurementScope `
        -TestReport $report `
        -RunMetadata $runMetadata `
        -MeasurementId $runMetadata.measurement_id `
        -StartedAt $runMetadata.started_at `
        -FinishedAt $runMetadata.finished_at `
        -SourceDirectory $sourceDirectory `
        -LogsDirectory $logsDirectory
}
$report = Update-TestReportAggregateScenarioFields `
    -TestReport $report `
    -SilradProcessWindowReport (Read-MeasurementJson (Join-Path $sourceDirectory "silrad_process_window_report.json")) `
    -AdvancedRansomwareLikeReport (Read-MeasurementJson (Join-Path $sourceDirectory "advanced_ransomware_like_report.json")) `
    -IsolatedLabEnforcementReport (Read-MeasurementJson (Join-Path $sourceDirectory "isolated_lab_enforcement_report.json")) `
    -ControlledEncryptionPreventionReport (Read-MeasurementJson (Join-Path $sourceDirectory "controlled_encryption_prevention_report.json"))
$report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $inputPath -Encoding UTF8
$invariantCulture = [System.Globalization.CultureInfo]::InvariantCulture
$rows = @($report.scenario_results | ForEach-Object {
    [PSCustomObject]@{
        scenario = $_.scenario
        expected_result = $_.expected_result
        total_decisions = $_.total_decisions
        allow_count = $_.allow_count
        warn_count = $_.warn_count
        block_count = $_.block_count
        event_level_allow = if ($null -ne (Get-ObjectValue $_ "event_level_allow")) { Get-ObjectValue $_ "event_level_allow" } else { $_.allow_count }
        event_level_warn = if ($null -ne (Get-ObjectValue $_ "event_level_warn")) { Get-ObjectValue $_ "event_level_warn" } else { $_.warn_count }
        event_level_block = if ($null -ne (Get-ObjectValue $_ "event_level_block")) { Get-ObjectValue $_ "event_level_block" } else { $_.block_count }
        aggregate_allow_windows = Get-ObjectValue $_ "aggregate_allow_windows"
        aggregate_warn_windows = Get-ObjectValue $_ "aggregate_warn_windows"
        aggregate_block_windows = Get-ObjectValue $_ "aggregate_block_windows"
        aggregate_enforcement_successful = Get-ObjectValue $_ "aggregate_enforcement_successful"
        final_decision_source = Get-ObjectValue $_ "final_decision_source"
        detection_rate = $_.detection_rate
        block_rate = $_.block_rate
        allow_rate = $_.allow_rate
        evaluation_status = $_.evaluation_status
        evaluation_reason = $_.evaluation_reason
        max_probability = ([double]$_.max_probability).ToString("G", $invariantCulture)
        test_passed = $_.test_passed
    }
})

$partialCount = if ($null -ne $report.partial_scenarios) { [int]$report.partial_scenarios } else { 0 }
$evaluationText = if ([int]$report.failed_scenarios -eq 0 -and $partialCount -eq 0) {
    "A tesztek alapjan a prototipus a vizsgalt biztonsagos forgatokonyvekben megfeleloen kulonitette el a joindulatu es gyanus viselkedeseket."
} elseif ($partialCount -gt 0) {
    "A tesztek reszleges sikert is tartalmaznak: legalabb egy gyanus viselkedes detektalasa gyenge lefedettsegu volt."
} else {
    "A tesztek alapjan tovabbi finomhangolas szukseges."
}

$markdown = New-Object System.Collections.Generic.List[string]
$markdown.Add("# Test Evaluation Summary")
$markdown.Add("")
$markdown.Add("- Generated at: $(Format-HumanLocalDateTime $report.generated_at)")
$markdown.Add("- Total scenarios: $($report.total_scenarios)")
$markdown.Add("- Passed scenarios: $($report.passed_scenarios)")
$markdown.Add("- Partial scenarios: $partialCount")
$markdown.Add("- Failed scenarios: $($report.failed_scenarios)")
$markdown.Add("")
$markdown.Add("| scenario | expected_result | event_level_allow | event_level_warn | event_level_block | aggregate_allow_windows | aggregate_warn_windows | aggregate_block_windows | aggregate_enforcement_successful | final_decision_source | evaluation_status | test_passed |")
$markdown.Add("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|")

foreach ($row in $rows) {
    $markdown.Add("| $($row.scenario) | $($row.expected_result) | $(Format-Value $row.event_level_allow) | $(Format-Value $row.event_level_warn) | $(Format-Value $row.event_level_block) | $(Format-Value $row.aggregate_allow_windows) | $(Format-Value $row.aggregate_warn_windows) | $(Format-Value $row.aggregate_block_windows) | $(Format-Value $row.aggregate_enforcement_successful) | $(Format-Value $row.final_decision_source) | $($row.evaluation_status) | $($row.test_passed) |")
}

$markdown.Add("")
$markdown.Add("## Automatic Evaluation")
$markdown.Add("")
$markdown.Add($evaluationText)

$markdown | Set-Content -LiteralPath $markdownPath -Encoding UTF8
$rows | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding UTF8
Write-ExportPerformanceReport -LogsDirectory $logsDirectory -MeasurementId $(if ($runMetadata) { $runMetadata.measurement_id } else { $null })

Write-Host "Exported:"
Write-Host "  $markdownPath"
Write-Host "  $csvPath"

