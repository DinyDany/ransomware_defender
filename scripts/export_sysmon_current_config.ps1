<#
.SYNOPSIS
Exports the current local Sysmon configuration for SILRAD readiness review.

.DESCRIPTION
This script is read-only. It tries to locate the Sysmon executable, runs the
configuration dump command, and writes XML plus JSON/Markdown summaries under
logs\sysmon_readiness. Administrator PowerShell may be required on some hosts.
#>
param(
    [string]$OutputDirectory = ".\logs\sysmon_readiness"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$resolvedOutputDirectory = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $OutputDirectory
} else {
    Join-Path $repoRoot $OutputDirectory
}
$null = New-Item -ItemType Directory -Force -Path $resolvedOutputDirectory

$configPath = Join-Path $resolvedOutputDirectory "current_sysmon_config.xml"
$jsonSummaryPath = Join-Path $resolvedOutputDirectory "current_sysmon_config_summary.json"
$markdownSummaryPath = Join-Path $resolvedOutputDirectory "current_sysmon_config_summary.md"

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

function Get-XmlTextFromSysmonOutput {
    param([string]$Text)

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return $null
    }

    $xmlDeclarationIndex = $Text.IndexOf("<?xml", [System.StringComparison]::OrdinalIgnoreCase)
    if ($xmlDeclarationIndex -ge 0) {
        return $Text.Substring($xmlDeclarationIndex).Trim()
    }

    $sysmonIndex = $Text.IndexOf("<Sysmon", [System.StringComparison]::OrdinalIgnoreCase)
    if ($sysmonIndex -ge 0) {
        return $Text.Substring($sysmonIndex).Trim()
    }

    return $null
}

$generatedAt = (Get-Date).ToUniversalTime().ToString("o")
$sysmonExe = Get-SysmonExecutablePath
$sysmonExecutableFound = -not [string]::IsNullOrWhiteSpace($sysmonExe)
$success = $false
$errorMessage = $null
$xmlText = $null
$rawOutputPath = Join-Path $resolvedOutputDirectory "current_sysmon_config_raw.txt"
$noRulesInstalled = $false
$humanReadableConfigOnly = $false
$exportStatus = "failed"

if (-not $sysmonExecutableFound) {
    $errorMessage = "Sysmon executable path could not be determined from the Sysmon/Sysmon64 service or PATH. Run this from a shell where Sysmon.exe/Sysmon64.exe is available, or inspect the service path manually."
} else {
    try {
        $output = & $sysmonExe -c 2>&1
        $rawText = ($output | ForEach-Object { [string]$_ }) -join [Environment]::NewLine
        $normalizedRawText = $rawText -replace "`0", ""
        $normalizedRawText | Set-Content -LiteralPath $rawOutputPath -Encoding UTF8
        $noRulesInstalled = $normalizedRawText -match "(?i)No\s+rules\s+installed"
        $humanReadableConfigOnly = -not $noRulesInstalled -and $normalizedRawText -match "(?i)Rule\s+configuration"
        $xmlText = Get-XmlTextFromSysmonOutput -Text $normalizedRawText
        if ($noRulesInstalled) {
            $errorMessage = "Sysmon is installed, but no XML rules are currently installed. There is no restorable XML configuration to back up."
            $exportStatus = "no_rules_installed_baseline"
        } elseif ($humanReadableConfigOnly) {
            $errorMessage = "Sysmon returned the current rules in human-readable form, but did not return restorable XML. Raw configuration output was saved."
            $exportStatus = "human_readable_config_only"
        } elseif ([string]::IsNullOrWhiteSpace($xmlText)) {
            $errorMessage = "Sysmon command ran, but no XML configuration was found in the output. Administrator PowerShell may be required."
        } else {
            [xml]$parsed = $xmlText
            $parsed.OuterXml | Set-Content -LiteralPath $configPath -Encoding UTF8
            $success = $true
            $exportStatus = "xml_exported"
        }
    } catch {
        $errorMessage = $_.Exception.Message
    }
}

$summary = [ordered]@{
    generated_at = $generatedAt
    sysmon_executable_found = $sysmonExecutableFound
    sysmon_executable_path = $sysmonExe
    export_successful = $success
    export_status = $exportStatus
    xml_backup_available = $success
    no_rules_installed = $noRulesInstalled
    human_readable_config_only = $humanReadableConfigOnly
    backup_usable_for_restore = $success
    raw_output_available = Test-Path -LiteralPath $rawOutputPath
    config_path = if ($success) { $configPath } else { $null }
    raw_output_path = if (Test-Path -LiteralPath $rawOutputPath) { $rawOutputPath } else { $null }
    error = $errorMessage
    recommendation = if ($success) {
        "Current Sysmon configuration exported successfully. Review event filtering for SILRAD-relevant Event IDs 11, 23, 12, and 13."
    } elseif ($noRulesInstalled) {
        "Sysmon is installed, but no XML rules are currently installed. There is no restorable XML configuration to back up. To apply the SILRAD test config from this clean baseline, use apply_sysmon_silrad_test_config.ps1 -Apply -AllowApplyWhenNoRulesInstalled from Administrator PowerShell."
    } elseif ($humanReadableConfigOnly) {
        "Sysmon rules are installed and raw configuration output was saved, but Sysmon did not return restorable XML. Keep the original applied XML file for restore or re-apply a known-good XML configuration manually."
    } else {
        "Open an Administrator PowerShell and verify that Sysmon.exe or Sysmon64.exe is available. Then rerun scripts\\export_sysmon_current_config.ps1."
    }
}

$summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $jsonSummaryPath -Encoding UTF8

$markdown = [System.Collections.Generic.List[string]]::new()
$markdown.Add("# Current Sysmon configuration export")
$markdown.Add("")
$markdown.Add("- Generated at: $generatedAt")
$markdown.Add("- Sysmon executable found: $sysmonExecutableFound")
$markdown.Add("- Sysmon executable path: $sysmonExe")
$markdown.Add("- Export successful: $success")
$markdown.Add("- Export status: $exportStatus")
$markdown.Add("- XML backup available: $success")
$markdown.Add("- No rules installed: $noRulesInstalled")
$markdown.Add("- Human-readable config only: $humanReadableConfigOnly")
$markdown.Add("- Backup usable for restore: $success")
$markdown.Add("- Raw output available: $(Test-Path -LiteralPath $rawOutputPath)")
$markdown.Add("- Config path: $($summary.config_path)")
$markdown.Add("- Raw output path: $($summary.raw_output_path)")
$markdown.Add("- Error: $errorMessage")
$markdown.Add("")
$markdown.Add("## Recommendation")
$markdown.Add("")
$markdown.Add($summary.recommendation)
$markdown | Set-Content -LiteralPath $markdownSummaryPath -Encoding UTF8

Write-Host "Sysmon current configuration export summary:"
Write-Host "  $jsonSummaryPath"
Write-Host "  $markdownSummaryPath"
if ($success) {
    Write-Host "  $configPath"
} elseif ($noRulesInstalled) {
    Write-Host "Detected Sysmon no-rules baseline."
    Write-Host "Raw baseline saved:"
    Write-Host "  $rawOutputPath"
    Write-Warning $summary.recommendation
} elseif ($humanReadableConfigOnly) {
    Write-Host "Detected Sysmon rules in human-readable output."
    Write-Host "Raw configuration output saved:"
    Write-Host "  $rawOutputPath"
    Write-Warning $summary.recommendation
} else {
    Write-Warning $summary.recommendation
}
