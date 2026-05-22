param(
    [string]$TrainCsv,
    [string]$TestCsv,
    [string]$AllCsv,
    [string]$ModelPath,
    [string]$PreprocessorPath,
    [string]$FeatureColumnsPath,
    [string]$ClassColumn,
    [string]$OutputDirectory
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$pythonDirectory = Join-Path $repoRoot "ml-python"
$pythonExe = Join-Path $pythonDirectory ".venv\Scripts\python.exe"
if (-not (Test-Path -LiteralPath $pythonExe)) {
    $pythonExe = "python"
}

if ([string]::IsNullOrWhiteSpace($TrainCsv)) {
    $TrainCsv = Join-Path $repoRoot "SILRAD-dataset-SILRAD-1.0\fasttext-trainmodel.csv"
}
if ([string]::IsNullOrWhiteSpace($TestCsv)) {
    $TestCsv = Join-Path $repoRoot "SILRAD-dataset-SILRAD-1.0\fasttext-testmodel.csv"
}
if ([string]::IsNullOrWhiteSpace($AllCsv)) {
    $AllCsv = Join-Path $repoRoot "SILRAD-dataset-SILRAD-1.0\fasttext-all-nofamily.csv"
}
if ([string]::IsNullOrWhiteSpace($ModelPath)) {
    $ModelPath = Join-Path $repoRoot "ml-python\models\silrad_random_forest.joblib"
}
if ([string]::IsNullOrWhiteSpace($PreprocessorPath)) {
    $PreprocessorPath = Join-Path $repoRoot "ml-python\models\silrad_preprocessor.joblib"
}
if ([string]::IsNullOrWhiteSpace($FeatureColumnsPath)) {
    $FeatureColumnsPath = Join-Path $repoRoot "ml-python\models\silrad_feature_columns.json"
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot "logs\silrad_verification"
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

$arguments = @(
    (Join-Path $repoRoot "ml-python\src\verify_silrad_model.py"),
    "--train-csv", $TrainCsv,
    "--test-csv", $TestCsv,
    "--all-csv", $AllCsv,
    "--model", $ModelPath,
    "--preprocessor", $PreprocessorPath,
    "--features", $FeatureColumnsPath,
    "--output-dir", $OutputDirectory
)

if (-not [string]::IsNullOrWhiteSpace($ClassColumn)) {
    $arguments += @("--class-column", $ClassColumn)
}

Push-Location $pythonDirectory
try {
    & $pythonExe @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "verify_silrad_model.py failed with exit code $LASTEXITCODE."
    }
} finally {
    Pop-Location
}

$reportPath = Join-Path $OutputDirectory "silrad_model_verification_report.json"
$summaryPath = Join-Path $OutputDirectory "silrad_model_verification_summary.md"
$predictionsPath = Join-Path $OutputDirectory "silrad_model_verification_predictions.csv"
foreach ($path in @($reportPath, $summaryPath, $predictionsPath)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Expected verification output was not created: $path"
    }
}

Write-Host "SILRAD verification outputs:"
Write-Host "  $reportPath"
Write-Host "  $summaryPath"
Write-Host "  $predictionsPath"
