param([Parameter(Mandatory = $true)][string]$ParametersFile)
$ErrorActionPreference = "Stop"
$values = Get-Content -LiteralPath $ParametersFile -Raw | ConvertFrom-Json -AsHashtable
$runtime = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Test-Path -LiteralPath (Join-Path $runtime 'measurement_request.json') -PathType Leaf)) {
    throw 'Hiányzik a vezérlő mérési kérése.'
}
$env:RANSOMWARE_DEFENSE_CONTROLLER_RUN = '1'
Set-Location -LiteralPath $runtime
# ParametersFile is created by the controller, never supplied by the browser.
# Splatting preserves booleans and literal strings without command evaluation.
& (Join-Path $PSScriptRoot "run_measurement.ps1") @values
if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
