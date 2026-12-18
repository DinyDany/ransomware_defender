param()
$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$venvPython = Join-Path $repoRoot "ml-python\.venv\Scripts\python.exe"
$python = if (Test-Path -LiteralPath $venvPython) { $venvPython } else { "python" }
& $python (Join-Path $repoRoot "ml-python\src\train_process_sequence_model.py")
if ($LASTEXITCODE -ne 0) { throw "SILRAD process event model training failed with exit code $LASTEXITCODE." }
