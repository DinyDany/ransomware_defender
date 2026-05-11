param(
    [string]$HoldoutFile = "logs\holdout\file_activity_holdout.csv",
    [string]$TrainingFile = "logs\training\file_activity_training_windows.csv",
    [string]$OutputPath = "logs\file_activity_model_holdout_report.json",
    [Nullable[double]]$Threshold = $null
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$mlDirectory = Join-Path $repoRoot "ml-python"
$holdoutPath = if ([System.IO.Path]::IsPathRooted($HoldoutFile)) {
    $HoldoutFile
} else {
    Join-Path $repoRoot $HoldoutFile
}
$trainingPath = if ([System.IO.Path]::IsPathRooted($TrainingFile)) {
    $TrainingFile
} else {
    Join-Path $repoRoot $TrainingFile
}
$outputFile = if ([System.IO.Path]::IsPathRooted($OutputPath)) {
    $OutputPath
} else {
    Join-Path $repoRoot $OutputPath
}

if (-not (Test-Path -LiteralPath $holdoutPath)) {
    $errorMessage = @"
Holdout CSV not found: $holdoutPath

Run holdout data collection first:

  .\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent `$true

Then run this script again.
"@
    Write-Error $errorMessage
    exit 1
}

Push-Location $mlDirectory
try {
    $venvActivate = Join-Path $mlDirectory ".venv\Scripts\Activate.ps1"
    if (Test-Path -LiteralPath $venvActivate) {
        . $venvActivate
    }

    $argsList = @(
        "src/evaluate_file_activity_holdout.py",
        "--holdout", $holdoutPath,
        "--training", $trainingPath,
        "--output", $outputFile
    )
    if ($null -ne $Threshold) {
        $argsList += @("--threshold", $Threshold)
    }

    python @argsList

    if ($LASTEXITCODE -ne 0) {
        throw "File activity holdout evaluation failed."
    }
} finally {
    Pop-Location
}

Write-Host "File activity holdout report written:"
Write-Host "  $outputFile"
