param(
    [int]$Port = 8000,
    [switch]$NoAccessLog,
    [switch]$WaitForReady,
    [ValidateSet("legacy_event_features", "silrad_process_events_v1", "silrad_process_events_v2")]
    [string]$Representation = "legacy_event_features",
    [int]$TimeoutSeconds = 30,
    [ValidateSet("random_forest", "extra_trees", "hist_gradient")]
    [string]$ModelId
)

$ErrorActionPreference = "Stop"
if ($ModelId) {
    $ModelId = $ModelId.ToLowerInvariant()
    $Representation = "silrad_process_events_v2"
}

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$mlDirectory = Join-Path $repoRoot "ml-python"
$logsDirectory = Join-Path $repoRoot "logs"
$apiScript = Join-Path $mlDirectory "run_inference_api.py"
$venvPython = Join-Path $mlDirectory ".venv\Scripts\python.exe"
$python = if (Test-Path -LiteralPath $venvPython) { $venvPython } else { "python" }
$baseUri = "http://127.0.0.1:$Port"
$pidFilePath = Join-Path $logsDirectory "python_api.pid.json"

New-Item -ItemType Directory -Force -Path $logsDirectory | Out-Null

function Get-PortOwnerPid {
    try {
        $connection = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction Stop |
            Where-Object { $_.LocalAddress -eq "127.0.0.1" -or $_.LocalAddress -eq "0.0.0.0" -or $_.LocalAddress -eq "::" } |
            Select-Object -First 1
        if ($connection) {
            return [int]$connection.OwningProcess
        }
    } catch {
    }

    try {
        $escapedPort = [regex]::Escape([string]$Port)
        $lines = @(netstat -ano -p tcp 2>$null)
        foreach ($line in $lines) {
            if ($line -match "^\s*TCP\s+\S+:$escapedPort\s+\S+\s+LISTENING\s+(\d+)\s*$") {
                return [int]$Matches[1]
            }
        }
    } catch {
    }

    return $null
}

function Read-PidFile {
    if (-not (Test-Path -LiteralPath $pidFilePath)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $pidFilePath -Raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

function Get-ValidPid {
    param([object]$Value)

    if ($null -eq $Value) {
        return $null
    }

    try {
        $processId = [int]$Value
        if ($processId -le 0) {
            return $null
        }

        if (Get-Process -Id $processId -ErrorAction SilentlyContinue) {
            return $processId
        }
    } catch {
    }

    return $null
}

function Get-PythonApiProcesses {
    try {
        return @(Get-CimInstance Win32_Process -ErrorAction Stop | Where-Object {
            $_.CommandLine -and (
                $_.CommandLine -match "run_inference_api\.py" -or
                $_.CommandLine -match "src\.inference_api" -or
                $_.CommandLine -match "uvicorn"
            )
        } | ForEach-Object {
            [pscustomobject]@{
                ProcessId = [int]$_.ProcessId
                ParentProcessId = [int]$_.ParentProcessId
                CommandLine = [string]$_.CommandLine
            }
        })
    } catch {
        Write-Warning "Could not inspect Python API parent/child processes: $($_.Exception.Message)"
        return @()
    }
}

function Get-ChildProcessIds {
    param([int]$LauncherPid)

    if ($LauncherPid -le 0) {
        return @()
    }

    $children = @((Get-PythonApiProcesses | Where-Object { $_.ParentProcessId -eq $LauncherPid }) |
        ForEach-Object { [int]$_.ProcessId })
    if ($children.Count -gt 0) {
        return $children
    }

    try {
        return @(Get-Process -ErrorAction Stop | Where-Object {
            $_.Parent -and $_.Parent.Id -eq $LauncherPid
        } | ForEach-Object { [int]$_.Id })
    } catch {
        return @()
    }
}

function Get-LauncherPidForServer {
    param([int]$ServerPid)

    if ($ServerPid -le 0) {
        return $null
    }

    $processes = @(Get-PythonApiProcesses)
    $server = $processes | Where-Object { $_.ProcessId -eq $ServerPid } | Select-Object -First 1
    if (-not $server) {
        try {
            $serverProcess = Get-Process -Id $ServerPid -ErrorAction Stop
            if ($serverProcess.Parent) {
                return [int]$serverProcess.Parent.Id
            }
        } catch {
        }

        return $null
    }

    $parent = $processes | Where-Object { $_.ProcessId -eq $server.ParentProcessId } | Select-Object -First 1
    if ($parent) {
        return [int]$parent.ProcessId
    }

    return $null
}

function Test-IndependentApiProcessWarning {
    param([int]$LauncherPid, [int]$ServerPid)

    $processes = @(Get-PythonApiProcesses)
    if ($processes.Count -le 1) {
        return
    }

    $expectedIds = [System.Collections.Generic.HashSet[int]]::new()
    if ($LauncherPid -gt 0) { [void]$expectedIds.Add($LauncherPid) }
    if ($ServerPid -gt 0) { [void]$expectedIds.Add($ServerPid) }
    foreach ($childId in @(Get-ChildProcessIds -LauncherPid $LauncherPid)) {
        [void]$expectedIds.Add([int]$childId)
    }

    $unexpected = @($processes | Where-Object { -not $expectedIds.Contains([int]$_.ProcessId) })
    if ($LauncherPid -gt 0 -and $ServerPid -gt 0 -and @(Get-ChildProcessIds -LauncherPid $LauncherPid) -contains $ServerPid) {
        Write-Host "Detected Python API launcher/server parent-child process pair."
    }

    if ($unexpected.Count -gt 0) {
        Write-Warning "Detected additional independent Python API-related process(es): $(@($unexpected | ForEach-Object { $_.ProcessId }) -join ', ')"
    }
}

function Write-PidFile {
    param(
        [Nullable[int]]$LauncherPid,
        [Nullable[int]]$ServerPid,
        [Nullable[int]]$PortOwnerPid,
        [int[]]$ChildProcessIds,
        [string]$Command
    )

    $cleanChildProcessIds = @($ChildProcessIds | Where-Object {
        $_ -and [int]$_ -gt 0
    } | ForEach-Object {
        [int]$_
    } | Select-Object -Unique)

    [ordered]@{
        started_at = (Get-Date).ToUniversalTime().ToString("o")
        port = $Port
        launcher_pid = $LauncherPid
        server_pid = $ServerPid
        port_owner_pid = $PortOwnerPid
        child_process_ids = @($cleanChildProcessIds)
        command = $Command
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $pidFilePath -Encoding UTF8
}

function Invoke-ApiModelInfo {
    try {
        return Invoke-RestMethod -Uri "$baseUri/model-info?representation=$Representation" -Method Get -TimeoutSec 2 -ErrorAction Stop
    } catch {
        return $null
    }
}

function Test-PortOpen {
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $async = $client.BeginConnect("127.0.0.1", $Port, $null, $null)
        if (-not $async.AsyncWaitHandle.WaitOne(1000)) {
            return $false
        }
        $client.EndConnect($async)
        return $true
    } catch {
        return $false
    } finally {
        $client.Dispose()
    }
}

function Wait-ApiReady {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $lastError = $null
    while ((Get-Date) -lt $deadline) {
        try {
            $health = Invoke-RestMethod -Uri "$baseUri/health?representation=$Representation" -Method Get -TimeoutSec 2 -ErrorAction Stop
            $modelInfo = Invoke-RestMethod -Uri "$baseUri/model-info?representation=$Representation" -Method Get -TimeoutSec 2 -ErrorAction Stop
            if ($Representation -in @("silrad_process_events_v1", "silrad_process_events_v2") -and
                (-not $modelInfo.silrad_model_loaded -or $modelInfo.input_representation -ne $Representation)) {
                throw "SILRAD process event model is unavailable or the API is an older version. Train the model and restart the API."
            }
            if ($ModelId -and $modelInfo.model_id -ne $ModelId) { throw "The API loaded a different SILRAD model." }
            if ($health -and $modelInfo) {
                return $modelInfo
            }
        } catch {
            $lastError = $_.Exception.Message
        }

        Start-Sleep -Seconds 1
    }

    throw "Python API did not become ready within $TimeoutSeconds seconds. Last error: $lastError"
}

$existingModelInfo = Invoke-ApiModelInfo
if ($existingModelInfo) {
    if ($ModelId -and $existingModelInfo.model_id -ne $ModelId) {
        throw "The running API uses a different model. Stop it before changing models."
    }
    $existingPidInfo = Read-PidFile
    $portOwnerPid = Get-PortOwnerPid
    if (-not $portOwnerPid -and $existingPidInfo) {
        $portOwnerPid = Get-ValidPid -Value $existingPidInfo.port_owner_pid
    }

    $serverPid = if ($portOwnerPid) { $portOwnerPid } elseif ($existingPidInfo) { Get-ValidPid -Value $existingPidInfo.server_pid } else { $null }
    $launcherPid = if ($serverPid) { Get-LauncherPidForServer -ServerPid $serverPid } else { $null }
    if (-not $launcherPid -and $existingPidInfo) {
        $launcherPid = Get-ValidPid -Value $existingPidInfo.launcher_pid
    }

    $childProcessIds = if ($launcherPid) { @(Get-ChildProcessIds -LauncherPid $launcherPid) } else { @() }
    if ($serverPid) {
        Write-PidFile `
            -LauncherPid $launcherPid `
            -ServerPid $serverPid `
            -PortOwnerPid $portOwnerPid `
            -ChildProcessIds $childProcessIds `
            -Command "$python $apiScript"
    } else {
        Write-Warning "Python API already running at $baseUri, but the server PID could not be resolved."
    }

    $serverPidText = if ($serverPid) { [string]$serverPid } else { "unknown" }
    Write-Host "Python API already running, server PID $serverPidText at $baseUri"
    Test-IndependentApiProcessWarning -LauncherPid $(if ($launcherPid) { $launcherPid } else { 0 }) -ServerPid $(if ($serverPid) { $serverPid } else { 0 })
    if ($WaitForReady) {
        Wait-ApiReady | Out-Null
    }
    return
}

if (Test-PortOpen) {
    $portOwnerPid = Get-PortOwnerPid
    throw "Port $Port is occupied by PID $portOwnerPid, but /model-info failed."
}

if (-not (Test-Path -LiteralPath $apiScript)) {
    throw "Python API script not found: $apiScript"
}

$stdoutPath = Join-Path $logsDirectory "python_api_stdout.log"
$stderrPath = Join-Path $logsDirectory "python_api_stderr.log"
$previousPort = $env:RANSOMWARE_DEFENSE_API_PORT
$previousAccessLog = $env:RANSOMWARE_DEFENSE_API_ACCESS_LOG
$previousModel = $env:RANSOMWARE_DEFENSE_PROCESS_MODEL
try {
    if ($ModelId) { $env:RANSOMWARE_DEFENSE_PROCESS_MODEL = $ModelId }
    $env:RANSOMWARE_DEFENSE_API_PORT = [string]$Port
    if ($NoAccessLog) {
        $env:RANSOMWARE_DEFENSE_API_ACCESS_LOG = "false"
    } elseif ([string]::IsNullOrWhiteSpace($env:RANSOMWARE_DEFENSE_API_ACCESS_LOG)) {
        $env:RANSOMWARE_DEFENSE_API_ACCESS_LOG = "false"
    }

    $process = Start-Process -FilePath $python `
        -ArgumentList @($apiScript) `
        -WorkingDirectory $mlDirectory `
        -WindowStyle Hidden `
        -RedirectStandardOutput $stdoutPath `
        -RedirectStandardError $stderrPath `
        -PassThru
    Write-Host "Started Python API launcher PID $($process.Id) at $baseUri"
} finally {
    $env:RANSOMWARE_DEFENSE_API_PORT = $previousPort
    $env:RANSOMWARE_DEFENSE_API_ACCESS_LOG = $previousAccessLog
    $env:RANSOMWARE_DEFENSE_PROCESS_MODEL = $previousModel
}

if ($WaitForReady) {
    $modelInfo = Wait-ApiReady
    $portOwnerPid = Get-PortOwnerPid
    $serverPid = if ($portOwnerPid) { $portOwnerPid } else { $null }
    $childProcessIds = @(Get-ChildProcessIds -LauncherPid $process.Id)
    Write-PidFile `
        -LauncherPid $process.Id `
        -ServerPid $serverPid `
        -PortOwnerPid $portOwnerPid `
        -ChildProcessIds $childProcessIds `
        -Command "$python $apiScript"
    $serverPidText = if ($serverPid) { [string]$serverPid } else { "unknown" }
    Write-Host "Started Python API launcher PID $($process.Id), server PID $serverPidText at $baseUri"
    Test-IndependentApiProcessWarning -LauncherPid $process.Id -ServerPid $(if ($serverPid) { $serverPid } else { 0 })
    Write-Host "Python API ready. SILRAD model loaded: $($modelInfo.silrad_model_loaded), feature count: $($modelInfo.feature_count)"
} else {
    $portOwnerPid = Get-PortOwnerPid
    $serverPid = if ($portOwnerPid) { $portOwnerPid } else { $null }
    $childProcessIds = @(Get-ChildProcessIds -LauncherPid $process.Id)
    Write-PidFile `
        -LauncherPid $process.Id `
        -ServerPid $serverPid `
        -PortOwnerPid $portOwnerPid `
        -ChildProcessIds $childProcessIds `
        -Command "$python $apiScript"
    $serverPidText = if ($serverPid) { [string]$serverPid } else { "unknown" }
    Write-Host "Started Python API launcher PID $($process.Id), server PID $serverPidText at $baseUri"
}
