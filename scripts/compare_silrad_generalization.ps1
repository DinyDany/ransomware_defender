param([string]$OutputDirectory)
$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$venvPython = Join-Path $repoRoot "ml-python\.venv\Scripts\python.exe"
$python = if (Test-Path -LiteralPath $venvPython) { $venvPython } else { "python" }
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot ("artifacts\silrad_generalization_" + (Get-Date -Format "yyyyMMdd_HHmmss"))
}
Write-Output "SILRAD experiment output: $OutputDirectory"
Push-Location $repoRoot
try {
    & $python "ml-python\src\improve_process_event_model.py" --output-dir $OutputDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "SILRAD generalization experiment failed with exit code $LASTEXITCODE. Prior results were preserved."
    }
} finally {
    Pop-Location
}
