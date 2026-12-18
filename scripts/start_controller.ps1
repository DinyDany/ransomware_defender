param([int]$Port = 8765, [switch]$NoBrowser)
$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$python = Join-Path $repoRoot "ml-python\.venv\Scripts\python.exe"
if (-not (Test-Path -LiteralPath $python)) {
    throw "A projekt Python-környezete hiányzik: ml-python\.venv. A telepítés leírása a README-ben található."
}
$controllerArguments = @((Join-Path $repoRoot "ml-python\run_controller.py"), "--port", [string]$Port)
if ($NoBrowser) { $controllerArguments += "--no-browser" }
Push-Location $repoRoot
$controllerPreviousEncoding = $env:PYTHONIOENCODING
try {
    $env:PYTHONIOENCODING = "utf-8"
    & $python @controllerArguments
    if ($LASTEXITCODE -eq 2) { return }
    if ($LASTEXITCODE -ne 0) { throw "A vezérlő hibával állt le ($LASTEXITCODE)." }
} finally {
    $env:PYTHONIOENCODING = $controllerPreviousEncoding
    Pop-Location
}
