$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$runsDirectory = Join-Path $repoRoot "logs\runs"

if (-not (Test-Path -LiteralPath $runsDirectory)) {
    Write-Host "No run archives found. Directory does not exist: $runsDirectory"
    return
}

$runFolders = Get-ChildItem -LiteralPath $runsDirectory -Directory | Sort-Object Name
if ($runFolders.Count -eq 0) {
    Write-Host "No run archives found in: $runsDirectory"
    return
}

$rows = foreach ($folder in $runFolders) {
    $reportPath = Join-Path $folder.FullName "test_evaluation_report.json"
    $metadataPath = Join-Path $folder.FullName "run_metadata.json"

    $metadata = $null
    if (Test-Path -LiteralPath $metadataPath) {
        $metadata = Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json
    }

    if (Test-Path -LiteralPath $reportPath) {
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        [PSCustomObject]@{
            run_folder = $folder.Name
            generated_at = $report.generated_at
            active_profile = if ($metadata -and $metadata.active_profile) { $metadata.active_profile } elseif ($report.active_profile) { $report.active_profile } else { "unknown" }
            total_scenarios = $report.total_scenarios
            passed_scenarios = $report.passed_scenarios
            failed_scenarios = $report.failed_scenarios
        }
    } else {
        [PSCustomObject]@{
            run_folder = $folder.Name
            generated_at = ""
            active_profile = if ($metadata -and $metadata.active_profile) { $metadata.active_profile } else { "unknown" }
            total_scenarios = ""
            passed_scenarios = ""
            failed_scenarios = ""
        }
    }
}

$rows | Format-Table -AutoSize
