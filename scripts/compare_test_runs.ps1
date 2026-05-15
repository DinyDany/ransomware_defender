param(
    [Parameter(Mandatory = $true)]
    [string]$RunA,

    [Parameter(Mandatory = $true)]
    [string]$RunB
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "report_formatting.ps1")
$runsDirectory = Join-Path $logsDirectory "runs"

function Resolve-RunDirectory {
    param([string]$Run)

    if ([System.IO.Path]::IsPathRooted($Run) -and (Test-Path -LiteralPath $Run)) {
        return (Resolve-Path -LiteralPath $Run).Path
    }

    if (Test-Path -LiteralPath $Run) {
        return (Resolve-Path -LiteralPath $Run).Path
    }

    $candidate = Join-Path $runsDirectory $Run
    if (Test-Path -LiteralPath $candidate) {
        return (Resolve-Path -LiteralPath $candidate).Path
    }

    throw "Run archive not found: $Run"
}

function Read-TestReport {
    param([string]$RunDirectory)

    $path = Join-Path $RunDirectory "test_evaluation_report.json"
    if (-not (Test-Path -LiteralPath $path)) {
        throw "test_evaluation_report.json not found in run archive: $RunDirectory"
    }

    return Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
}

$runADirectory = Resolve-RunDirectory $RunA
$runBDirectory = Resolve-RunDirectory $RunB
$reportA = Read-TestReport $runADirectory
$reportB = Read-TestReport $runBDirectory
$runAName = Split-Path -Leaf $runADirectory
$runBName = Split-Path -Leaf $runBDirectory

$scenarioNames = @(
    @($reportA.scenario_results | ForEach-Object { $_.scenario })
    @($reportB.scenario_results | ForEach-Object { $_.scenario })
) | Select-Object -Unique | Sort-Object

$rows = foreach ($scenario in $scenarioNames) {
    $a = @($reportA.scenario_results | Where-Object { $_.scenario -eq $scenario } | Select-Object -First 1)
    $b = @($reportB.scenario_results | Where-Object { $_.scenario -eq $scenario } | Select-Object -First 1)

    [PSCustomObject]@{
        scenario = $scenario
        run_a_allow = if ($a.Count -gt 0) { $a[0].allow_count } else { "" }
        run_a_warn = if ($a.Count -gt 0) { $a[0].warn_count } else { "" }
        run_a_block = if ($a.Count -gt 0) { $a[0].block_count } else { "" }
        run_a_passed = if ($a.Count -gt 0) { $a[0].test_passed } else { "" }
        run_b_allow = if ($b.Count -gt 0) { $b[0].allow_count } else { "" }
        run_b_warn = if ($b.Count -gt 0) { $b[0].warn_count } else { "" }
        run_b_block = if ($b.Count -gt 0) { $b[0].block_count } else { "" }
        run_b_passed = if ($b.Count -gt 0) { $b[0].test_passed } else { "" }
    }
}

$rows | Format-Table -AutoSize

$timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$comparisonPath = Join-Path $logsDirectory "run_comparison_$timestamp.md"
$markdown = New-Object System.Collections.Generic.List[string]
$markdown.Add("# Run Comparison")
$markdown.Add("")
$markdown.Add("- Generated at: $(Format-HumanLocalDateTime (Get-Date).ToUniversalTime())")
$markdown.Add("- Run A: $runAName")
$markdown.Add("- Run B: $runBName")
$markdown.Add("- Run A generated_at: $(Format-HumanLocalDateTime $reportA.generated_at)")
$markdown.Add("- Run B generated_at: $(Format-HumanLocalDateTime $reportB.generated_at)")
$markdown.Add("")
$markdown.Add("| scenario | A allow | A warn | A block | A passed | B allow | B warn | B block | B passed |")
$markdown.Add("|---|---:|---:|---:|---:|---:|---:|---:|---:|")

foreach ($row in $rows) {
    $markdown.Add("| $($row.scenario) | $($row.run_a_allow) | $($row.run_a_warn) | $($row.run_a_block) | $($row.run_a_passed) | $($row.run_b_allow) | $($row.run_b_warn) | $($row.run_b_block) | $($row.run_b_passed) |")
}

$markdown | Set-Content -LiteralPath $comparisonPath -Encoding UTF8

Write-Host ""
Write-Host "Comparison report written:"
Write-Host "  $comparisonPath"

