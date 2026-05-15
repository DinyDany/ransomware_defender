param()

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$mlDirectory = Join-Path $repoRoot "ml-python"
$venvActivate = Join-Path $mlDirectory ".venv\Scripts\Activate.ps1"

Push-Location $mlDirectory
try {
    if (Test-Path -LiteralPath $venvActivate) {
        . $venvActivate
    } else {
        Write-Warning "Python virtual environment not found at $venvActivate. Using current Python environment."
    }

    python src/train_file_activity_model.py
    if ($LASTEXITCODE -ne 0) {
        throw "train_file_activity_model.py failed."
    }

    python src/evaluate_file_activity_model.py
    if ($LASTEXITCODE -ne 0) {
        throw "evaluate_file_activity_model.py failed."
    }

    $metadataPath = Join-Path $repoRoot "ml-python\models\file_activity_model_metadata.json"
    $legacyMetadataPath = Join-Path $repoRoot "ml-python\models\file_activity_window_model_metadata.json"
    if (-not (Test-Path -LiteralPath $metadataPath) -and (Test-Path -LiteralPath $legacyMetadataPath)) {
        Copy-Item -LiteralPath $legacyMetadataPath -Destination $metadataPath -Force
    }

    Write-Host "Metadata:"
    Write-Host "  $metadataPath"
}
finally {
    Pop-Location
}
