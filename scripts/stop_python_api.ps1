param(
    [int]$Port = 8000,
    [switch]$ForceAll
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
$pidFilePath = Join-Path $logsDirectory "python_api.pid.json"

function Stop-PidIfRunning {
    param([object]$ProcessId, [string]$Label)

    if ($null -eq $ProcessId) {
        return
    }

    try {
        $processIdValue = [int]$ProcessId
    } catch {
        return
    }

    if ($processIdValue -le 0) {
        return
    }

    $process = Get-Process -Id $processIdValue -ErrorAction SilentlyContinue
    if (-not $process) {
        Write-Host "$Label PID $processIdValue is not running."
        return
    }

    Write-Host "Stopping $Label PID $processIdValue..."
    Stop-Process -Id $processIdValue -Force -ErrorAction Stop
}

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
        Write-Warning "Could not inspect Python API processes via CIM: $($_.Exception.Message)"
        $fallbackProcessIds = [System.Collections.Generic.HashSet[int]]::new()
        if (Test-Path -LiteralPath $pidFilePath) {
            try {
                $pidInfo = Get-Content -LiteralPath $pidFilePath -Raw | ConvertFrom-Json
                if ($pidInfo.server_pid) { [void]$fallbackProcessIds.Add([int]$pidInfo.server_pid) }
                if ($pidInfo.launcher_pid) { [void]$fallbackProcessIds.Add([int]$pidInfo.launcher_pid) }
                if ($pidInfo.port_owner_pid) { [void]$fallbackProcessIds.Add([int]$pidInfo.port_owner_pid) }
            } catch {
            }
        }

        $portOwnerPid = Get-PortOwnerPid
        if ($portOwnerPid) {
            [void]$fallbackProcessIds.Add([int]$portOwnerPid)
        }

        return @($fallbackProcessIds | ForEach-Object {
            [pscustomobject]@{
                ProcessId = [int]$_
                ParentProcessId = 0
                CommandLine = "fallback-discovered-python-api-process"
            }
        })
    }
}

if ($ForceAll) {
    $processes = @(Get-PythonApiProcesses)
    $portOwnerPid = Get-PortOwnerPid
    if ($portOwnerPid) {
        Stop-PidIfRunning -ProcessId $portOwnerPid -Label "port owner"
    }

    foreach ($process in @($processes | Sort-Object ProcessId -Descending)) {
        Stop-PidIfRunning -ProcessId ([int]$process.ProcessId) -Label "Python API-related process"
    }

    if (Test-Path -LiteralPath $pidFilePath) {
        Remove-Item -LiteralPath $pidFilePath -Force
    }
    Write-Host "Python API stop complete (-ForceAll)."
    return
}

if (-not (Test-Path -LiteralPath $pidFilePath)) {
    $portOwnerPid = Get-PortOwnerPid
    if ($portOwnerPid) {
        Write-Warning "PID file not found, but port $Port is owned by PID $portOwnerPid. Use -ForceAll to stop discovered API processes."
    } else {
        Write-Host "Python API PID file not found and port $Port is not listening."
    }
    return
}

$pidInfo = Get-Content -LiteralPath $pidFilePath -Raw | ConvertFrom-Json
Stop-PidIfRunning -ProcessId $pidInfo.server_pid -Label "server"
Start-Sleep -Milliseconds 300
Stop-PidIfRunning -ProcessId $pidInfo.launcher_pid -Label "launcher"

if (Test-Path -LiteralPath $pidFilePath) {
    Remove-Item -LiteralPath $pidFilePath -Force
}

Write-Host "Python API stop complete."
