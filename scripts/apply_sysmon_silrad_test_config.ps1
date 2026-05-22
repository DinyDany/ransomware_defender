<#
.SYNOPSIS
Validates or explicitly applies the SILRAD test Sysmon configuration.

.DESCRIPTION
Default behavior is dry-run validation only. Use -Apply from an Administrator
PowerShell to update the Sysmon configuration. The script does not download
anything and does not guess unsafe executable paths.
#>
param(
    [string]$ConfigPath = ".\config\sysmon\sysmon_silrad_test_config.xml",
    [switch]$Apply,
    [switch]$AllowApplyWhenNoRulesInstalled,
    [bool]$BackupCurrent = $true,
    [switch]$ValidateOnly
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

    $service = Get-CimInstance Win32_Service -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -in @("Sysmon", "Sysmon64") } |
        Select-Object -First 1

    if ($service -and -not [string]::IsNullOrWhiteSpace($service.PathName)) {
        $pathName = [string]$service.PathName
        if ($pathName.StartsWith('"')) {
            $endQuote = $pathName.IndexOf('"', 1)
            if ($endQuote -gt 1) {
                $candidate = $pathName.Substring(1, $endQuote - 1)
                if (Test-Path -LiteralPath $candidate) {
                    return $candidate
                }
            }
        } else {
            $candidate = ($pathName -split "\s+")[0]
            if (Test-Path -LiteralPath $candidate) {
                return $candidate
            }
        }
    }

    return $null
}

if (-not (Test-Path -LiteralPath $resolvedConfigPath)) {
    throw "Sysmon SILRAD test config not found: $resolvedConfigPath"
}

try {
    [xml]$configXml = Get-Content -LiteralPath $resolvedConfigPath -Raw
    if ($configXml.DocumentElement.Name -ne "Sysmon") {
        throw "Root element must be <Sysmon>."
    }
} catch {
    throw "Invalid Sysmon XML config '$resolvedConfigPath': $($_.Exception.Message)"
}

$sysmonExe = Get-SysmonExecutablePath
Write-Host "SILRAD Sysmon test config validation succeeded:"
Write-Host "  $resolvedConfigPath"

if ($ValidateOnly) {
    Write-Host "ValidateOnly requested. No Sysmon configuration changes were applied."
    return
}

if (-not $Apply) {
    Write-Host "Dry run only. Use -Apply to update Sysmon configuration."
    if ([string]::IsNullOrWhiteSpace($sysmonExe)) {
        Write-Warning "Sysmon executable path could not be determined. Open Administrator PowerShell where Sysmon.exe/Sysmon64.exe is available, or inspect the Sysmon service path manually."
    } else {
        Write-Host "Detected Sysmon executable: $sysmonExe"
    }
    return
}

if (-not (Test-Administrator)) {
    throw "Applying Sysmon configuration requires an Administrator PowerShell."
}

if ([string]::IsNullOrWhiteSpace($sysmonExe)) {
    throw "Sysmon executable path could not be determined. Do not guess the path; run from a shell where Sysmon.exe/Sysmon64.exe is available or inspect the Sysmon service path manually."
}

if (-not $BackupCurrent) {
    throw "BackupCurrent=false is not supported by this safety wrapper. Keep backup enabled; no-rules baselines require -AllowApplyWhenNoRulesInstalled."
}

if ($BackupCurrent) {
    $timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $backupDirectory = Join-Path $readinessDirectory "backups"
    $null = New-Item -ItemType Directory -Force -Path $backupDirectory
    $backupOutputDirectory = Join-Path $backupDirectory $timestamp
    & (Join-Path $PSScriptRoot "export_sysmon_current_config.ps1") -OutputDirectory $backupOutputDirectory

    $backupSummaryPath = Join-Path $backupOutputDirectory "current_sysmon_config_summary.json"
    $backupSummary = if (Test-Path -LiteralPath $backupSummaryPath) {
        Get-Content -LiteralPath $backupSummaryPath -Raw | ConvertFrom-Json
    } else {
        $null
    }
    if (-not $backupSummary -or $backupSummary.export_successful -ne $true) {
        if ($backupSummary -and $backupSummary.no_rules_installed -eq $true) {
            Write-Host "Detected Sysmon no-rules baseline."
            if ($backupSummary.raw_output_path) {
                Write-Host "Raw baseline saved:"
                Write-Host "  $($backupSummary.raw_output_path)"
            }

            if (-not $AllowApplyWhenNoRulesInstalled) {
                throw "Sysmon currently has no rules installed. No XML backup can be created. To intentionally apply the SILRAD test configuration from this clean no-rules baseline, rerun with -AllowApplyWhenNoRulesInstalled."
            }

            Write-Host "No XML restore backup exists because no rules are currently installed."
            Write-Host "Applying SILRAD test configuration because -AllowApplyWhenNoRulesInstalled was provided."
        } else {
            throw "Current Sysmon configuration backup did not produce a valid exported config. Aborting apply. See $backupSummaryPath"
        }
    }
}

Write-Host "Applying Sysmon SILRAD test configuration..."
$applyOutput = & $sysmonExe -c $resolvedConfigPath 2>&1
$applyExitCode = $LASTEXITCODE
$applyLogPath = Join-Path $readinessDirectory "apply_sysmon_silrad_test_config_output.txt"
($applyOutput | ForEach-Object { [string]$_ }) -join [Environment]::NewLine |
    Set-Content -LiteralPath $applyLogPath -Encoding UTF8

if ($applyExitCode -ne 0) {
    throw "Sysmon configuration apply failed with exit code $applyExitCode. See $applyLogPath"
}

Write-Host "Sysmon configuration apply completed. Output:"
Write-Host "  $applyLogPath"

& (Join-Path $PSScriptRoot "check_sysmon_silrad_readiness.ps1") -LastMinutes 10 -OutputDirectory $readinessDirectory
$readinessReportPath = Join-Path $readinessDirectory "sysmon_silrad_readiness_report.json"
if (Test-Path -LiteralPath $readinessReportPath) {
    $readinessReport = Get-Content -LiteralPath $readinessReportPath -Raw | ConvertFrom-Json
    Write-Host ""
    Write-Host "Post-apply SILRAD readiness:"
    Write-Host "  readiness_status: $($readinessReport.readiness_status)"
    Write-Host "  observed_silrad_event_codes: $(@($readinessReport.observed_silrad_event_codes) -join ', ')"
    Write-Host "  file_related_events_observed: $($readinessReport.file_related_events_observed)"
    Write-Host "  registry_related_events_observed: $($readinessReport.registry_related_events_observed)"
}

Write-Host ""
Write-Host "Next validation command:"
Write-Host '.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 10 -OpenReport'
Write-Host ""
Write-Host "Suggested controlled measurement:"
Write-Host '.\scripts\run_measurement.ps1 `'
Write-Host '  -MeasurementName "SILRAD Sysmon coverage after config 20ms" `'
Write-Host '  -MeasurementType "SILRAD Sysmon coverage validation" `'
Write-Host '  -Profile ControlledEncryptionDemo `'
Write-Host '  -RunControlledEncryptionPrevention $true `'
Write-Host '  -ControlledEncryptionWorkerDelayMs 20 `'
Write-Host '  -RunSysmonReadinessCheck $true `'
Write-Host '  -StartAgent $true `'
Write-Host '  -AgentReadyTimeoutSeconds 60 `'
Write-Host '  -OpenDashboard $true'
