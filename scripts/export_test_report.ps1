param(
    [string]$OutputDirectory
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")
$inputPath = Join-Path $logsDirectory "test_evaluation_report.json"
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
$runMetadata = Read-MeasurementJson (Join-Path $logsDirectory "run_metadata.json")
if ($runMetadata) {
    $report = Set-TestReportMeasurementScope `
        -TestReport $report `
        -RunMetadata $runMetadata `
        -MeasurementId $runMetadata.measurement_id `
        -StartedAt $runMetadata.started_at `
        -FinishedAt $runMetadata.finished_at
}
$invariantCulture = [System.Globalization.CultureInfo]::InvariantCulture
$rows = @($report.scenario_results | ForEach-Object {
    [PSCustomObject]@{
        scenario = $_.scenario
        expected_result = $_.expected_result
        total_decisions = $_.total_decisions
        allow_count = $_.allow_count
        warn_count = $_.warn_count
        block_count = $_.block_count
        max_probability = ([double]$_.max_probability).ToString("G", $invariantCulture)
        test_passed = $_.test_passed
    }
})

$evaluationText = if ([int]$report.failed_scenarios -eq 0) {
    "A tesztek alapjan a prototipus a vizsgalt biztonsagos forgatokonyvekben megfeleloen kulonitette el a joindulatu es gyanus viselkedeseket."
} else {
    "A tesztek alapjan tovabbi finomhangolas szukseges."
}

$markdown = New-Object System.Collections.Generic.List[string]
$markdown.Add("# Test Evaluation Summary")
$markdown.Add("")
$markdown.Add("- Generated at: $(Format-HumanLocalDateTime $report.generated_at)")
$markdown.Add("- Total scenarios: $($report.total_scenarios)")
$markdown.Add("- Passed scenarios: $($report.passed_scenarios)")
$markdown.Add("- Failed scenarios: $($report.failed_scenarios)")
$markdown.Add("")
$markdown.Add("| scenario | expected_result | total_decisions | allow_count | warn_count | block_count | max_probability | test_passed |")
$markdown.Add("|---|---:|---:|---:|---:|---:|---:|---:|")

foreach ($row in $rows) {
    $markdown.Add("| $($row.scenario) | $($row.expected_result) | $($row.total_decisions) | $($row.allow_count) | $($row.warn_count) | $($row.block_count) | $($row.max_probability) | $($row.test_passed) |")
}

$markdown.Add("")
$markdown.Add("## Automatic Evaluation")
$markdown.Add("")
$markdown.Add($evaluationText)

$markdown | Set-Content -LiteralPath $markdownPath -Encoding UTF8
$rows | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding UTF8

Write-Host "Exported:"
Write-Host "  $markdownPath"
Write-Host "  $csvPath"

