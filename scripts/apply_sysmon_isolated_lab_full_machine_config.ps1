<#
.SYNOPSIS
Validates or explicitly applies the isolated-lab full-machine Sysmon configuration.

.DESCRIPTION
Default behavior is validation only. Use -Apply from an Administrator PowerShell
only on isolated, network-disconnected lab machines. The script does not download
Sysmon or change configuration unless -Apply is provided.
#>
param(
    [string]$ConfigPath = ".\config\sysmon\sysmon_isolated_lab_full_machine.xml",
    [switch]$ValidateOnly,
    [switch]$Apply,
    [bool]$BackupCurrent = $true,
    [switch]$OpenReport
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$resolvedConfigPath = if ([System.IO.Path]::IsPathRooted($ConfigPath)) {
    $ConfigPath
} else {
    Join-Path $repoRoot $ConfigPath
}
$readinessDirectory = Join-Path $repoRoot "logs\sysmon_readiness"
$null = New-Item -ItemType Directory -Force -Path $readinessDirectory

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-SysmonExecutablePath {
    foreach ($commandName in @("Sysmon64.exe", "Sysmon.exe")) {
        $command = Get-Command $commandName -ErrorAction SilentlyContinue
        if ($command -and (Test-Path -LiteralPath $command.Source)) {
            return $command.Source
        }
    }

    foreach ($candidate in @("C:\Windows\Sysmon64.exe", "C:\Windows\Sysmon.exe")) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    return $null
}

if (-not (Test-Path -LiteralPath $resolvedConfigPath)) {
    throw "Isolated lab Sysmon config not found: $resolvedConfigPath"
}

try {
    [xml]$configXml = Get-Content -LiteralPath $resolvedConfigPath -Raw
    if ($configXml.DocumentElement.Name -ne "Sysmon") {
        throw "Root element must be <Sysmon>."
    }
} catch {
    throw "Invalid Sysmon XML config '$resolvedConfigPath': $($_.Exception.Message)"
}

$requiredEventNodes = @(
    "ProcessCreate",
    "ImageLoad",
    "ProcessAccess",
    "FileCreate",
    "RegistryEvent",
    "PipeEvent",
    "DnsQuery",
    "FileDelete",
    "ProcessTampering"
)
$missingNodes = @($requiredEventNodes | Where-Object { -not $configXml.Sysmon.EventFiltering.$_ })
if ($missingNodes.Count -gt 0) {
    throw "Sysmon config is missing required event nodes: $($missingNodes -join ', ')"
}

Write-Host "Isolated lab full-machine Sysmon config validation succeeded:"
Write-Host "  $resolvedConfigPath"
Write-Host ""
Write-Warning "This applies a full-machine Sysmon lab configuration. Use only on isolated lab machines."

if ($ValidateOnly -or -not $Apply) {
    Write-Host "Validation/dry-run only. No Sysmon configuration changes were applied."
    Write-Host "Use -Apply from Administrator PowerShell to apply this lab-only configuration."
    return
}

if (-not (Test-Administrator)) {
    throw "Applying Sysmon configuration requires an Administrator PowerShell."
}

$sysmonExe = Get-SysmonExecutablePath
if ([string]::IsNullOrWhiteSpace($sysmonExe)) {
    throw "Sysmon executable path could not be determined. Run from a shell where Sysmon.exe/Sysmon64.exe is available or inspect the service path manually."
}

if ($BackupCurrent) {
    $timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $backupDirectory = Join-Path $readinessDirectory "isolated_lab_backups\$timestamp"
    $null = New-Item -ItemType Directory -Force -Path $backupDirectory
    & (Join-Path $PSScriptRoot "export_sysmon_current_config.ps1") -OutputDirectory $backupDirectory
}

Write-Host "Applying isolated lab full-machine Sysmon configuration..."
$applyOutput = & $sysmonExe -c $resolvedConfigPath 2>&1
$applyExitCode = $LASTEXITCODE
$applyLogPath = Join-Path $readinessDirectory "apply_sysmon_isolated_lab_full_machine_config_output.txt"
($applyOutput | ForEach-Object { [string]$_ }) -join [Environment]::NewLine |
    Set-Content -LiteralPath $applyLogPath -Encoding UTF8

if ($applyExitCode -ne 0) {
    throw "Sysmon configuration apply failed with exit code $applyExitCode. See $applyLogPath"
}

Write-Host "Sysmon configuration apply completed. Output:"
Write-Host "  $applyLogPath"

& (Join-Path $PSScriptRoot "check_sysmon_silrad_readiness.ps1") -LastMinutes 10 -OutputDirectory $readinessDirectory

if ($OpenReport) {
    Start-Process -FilePath (Join-Path $readinessDirectory "sysmon_silrad_readiness_summary.md")
}
