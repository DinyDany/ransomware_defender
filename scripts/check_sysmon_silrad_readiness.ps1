<#
.SYNOPSIS
Checks whether the local Sysmon event stream is ready for SILRAD runtime scoring.

.DESCRIPTION
Reads recent events from Microsoft-Windows-Sysmon/Operational and reports whether
the SILRAD-relevant event codes are actually present. This script does not install
Sysmon, download configuration, or change system-level Sysmon settings.
#>
param(
    [int]$LastMinutes = 60,
    [int]$MaxEvents = 5000,
    [string]$StartedAt,
    [string]$FinishedAt,
    [string]$OutputDirectory = ".\logs\sysmon_readiness",
    [switch]$OpenReport
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$resolvedOutputDirectory = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $OutputDirectory
} else {
    Join-Path $repoRoot $OutputDirectory
}
$null = New-Item -ItemType Directory -Force -Path $resolvedOutputDirectory

$reportPath = Join-Path $resolvedOutputDirectory "sysmon_silrad_readiness_report.json"
$summaryPath = Join-Path $resolvedOutputDirectory "sysmon_silrad_readiness_summary.md"
$logName = "Microsoft-Windows-Sysmon/Operational"
$silradExpectedEventCodes = @(1, 7, 10, 11, 12, 13, 17, 22, 23, 25)
$agentConfiguredScoredEventCodes = $silradExpectedEventCodes
$safetyExcludedFromSimulatorEventCodes = @(25)
$generatedAt = (Get-Date).ToUniversalTime().ToString("o")

function Convert-CodesToCounts {
    param($Codes)

    $counts = [ordered]@{}
    foreach ($code in @($Codes | Where-Object { $null -ne $_ } | Sort-Object)) {
        $key = [string]$code
        if (-not $counts.Contains($key)) {
            $counts[$key] = 0
        }
        $counts[$key] = [int]$counts[$key] + 1
    }
    return $counts
}

function Test-ServiceExists {
    param([string]$Name)

    return $null -ne (Get-Service -Name $Name -ErrorAction SilentlyContinue)
}

function Get-ReadinessRecommendations {
    param(
        [bool]$SysmonLogAvailable,
        [int]$TotalEventsChecked,
        [bool]$HasProcessCreate,
        [bool]$HasFileRelated,
        [bool]$HasRegistryRelated,
        [bool]$HasProcessAccess,
        [bool]$HasImageLoad,
        [bool]$HasDns,
        [object[]]$MissingCodes,
        [object[]]$SafetyExcludedCodes
    )

    $items = [System.Collections.Generic.List[string]]::new()
    if (-not $SysmonLogAvailable) {
        $items.Add("Sysmon Operational log is not available. Install/start Sysmon before relying on SILRAD runtime scoring.")
        return $items
    }
    if ($TotalEventsChecked -eq 0) {
        $items.Add("No recent Sysmon events were available in the selected time window. Increase -LastMinutes or verify Sysmon is running.")
        return $items
    }
    if (-not $HasProcessCreate) {
        $items.Add("Event ID 1 Process Create was not observed. SILRAD runtime attribution will be weak without process creation events.")
    }
    if (-not $HasFileRelated) {
        $items.Add("File-related Sysmon events are missing. Enable/verify FileCreate Event ID 11 and FileDelete Event ID 23 coverage for the test directory.")
    }
    if (-not $HasRegistryRelated) {
        $items.Add("Registry-related Sysmon events are missing. Enable/verify Registry Object Create/Delete Event ID 12 and Registry Value Set Event ID 13 coverage.")
    }
    if (-not $HasProcessAccess) {
        $items.Add("Process Access Event ID 10 was not observed. This can reduce SILRAD similarity to ransomware samples.")
    }
    if (-not $HasImageLoad) {
        $items.Add("Image Loaded Event ID 7 was not observed. This is optional but present in SILRAD ransomware samples.")
    }
    if (-not $HasDns) {
        $items.Add("DNS Query Event ID 22 was not observed. This is optional for controlled encryption but part of SILRAD coverage.")
    }
    if ($MissingCodes.Count -gt 0) {
        $items.Add("Configured SILRAD event codes not observed in the sampled window: $($MissingCodes -join ', '). This describes sample coverage, not Agent scoring capability.")
    }
    if ($SafetyExcludedCodes.Count -gt 0) {
        $items.Add("Agent is configured to score Event ID $($SafetyExcludedCodes -join ', ') if observed. The safe simulator intentionally does not generate process tampering events.")
    }
    if ($items.Count -eq 0) {
        $items.Add("Sysmon event coverage appears ready for SILRAD runtime scoring.")
    }

    return $items
}

$sysmonServiceAvailable = (Test-ServiceExists "Sysmon") -or (Test-ServiceExists "Sysmon64")
$sysmonLogAvailable = $false
$logError = $null
$events = @()

try {
    $null = Get-WinEvent -ListLog $logName -ErrorAction Stop
    $sysmonLogAvailable = $true
} catch {
    $logError = $_.Exception.Message
}

if ($sysmonLogAvailable) {
    try {
        $startTime = if ($StartedAt) { [DateTimeOffset]::Parse($StartedAt).LocalDateTime } else { (Get-Date).AddMinutes(-[Math]::Abs($LastMinutes)) }
        $filter = @{
            LogName = $logName
            StartTime = $startTime
        }
        if ($FinishedAt) { $filter.EndTime = [DateTimeOffset]::Parse($FinishedAt).LocalDateTime }
        $events = @(Get-WinEvent -FilterHashtable $filter -MaxEvents $MaxEvents -ErrorAction Stop)
    } catch {
        $logError = $_.Exception.Message
        $events = @()
    }
}

$eventCodes = @($events | ForEach-Object { $_.Id })
$eventCodeCounts = Convert-CodesToCounts $eventCodes
$observedSilradEventCodes = @($agentConfiguredScoredEventCodes | Where-Object { $eventCodes -contains $_ })
$missingSilradEventCodes = @($agentConfiguredScoredEventCodes | Where-Object { $eventCodes -notcontains $_ })
$configuredButNotObservedEventCodes = $missingSilradEventCodes
$missingNonSafetyExcludedEventCodes = @($missingSilradEventCodes | Where-Object { $_ -notin $safetyExcludedFromSimulatorEventCodes })
$fileRelatedEventsObserved = ($eventCodes -contains 11) -or ($eventCodes -contains 23)
$registryRelatedEventsObserved = ($eventCodes -contains 12) -or ($eventCodes -contains 13)
$processAccessEventsObserved = $eventCodes -contains 10
$imageLoadEventsObserved = $eventCodes -contains 7
$dnsEventsObserved = $eventCodes -contains 22
$processCreateObserved = $eventCodes -contains 1

$readinessStatus = if (-not $sysmonLogAvailable -or $events.Count -eq 0) {
    "insufficient"
} elseif (($processCreateObserved -and $fileRelatedEventsObserved -and $registryRelatedEventsObserved) -or ($processCreateObserved -and $observedSilradEventCodes.Count -ge 4)) {
    "ready"
} elseif ($processCreateObserved) {
    "partial"
} else {
    "insufficient"
}

$recommendations = Get-ReadinessRecommendations `
    -SysmonLogAvailable $sysmonLogAvailable `
    -TotalEventsChecked $events.Count `
    -HasProcessCreate $processCreateObserved `
    -HasFileRelated $fileRelatedEventsObserved `
    -HasRegistryRelated $registryRelatedEventsObserved `
    -HasProcessAccess $processAccessEventsObserved `
    -HasImageLoad $imageLoadEventsObserved `
    -HasDns $dnsEventsObserved `
    -MissingCodes $missingNonSafetyExcludedEventCodes `
    -SafetyExcludedCodes $safetyExcludedFromSimulatorEventCodes

$report = [ordered]@{
    generated_at = $generatedAt
    log_name = $logName
    last_minutes = if ($StartedAt) { $null } else { $LastMinutes }
    sample_scope = if ($StartedAt) { "measurement_time_window" } else { "environment_last_minutes" }
    sample_started_at = if ($StartedAt) { $StartedAt } else { $null }
    sample_finished_at = if ($FinishedAt) { $FinishedAt } else { $null }
    max_events = $MaxEvents
    sample_limit_reached = $events.Count -ge $MaxEvents
    sysmon_installed_or_service_present = $sysmonServiceAvailable
    sysmon_log_available = $sysmonLogAvailable
    log_error = $logError
    total_events_checked = $events.Count
    event_code_counts = $eventCodeCounts
    agent_configured_scored_event_codes = $agentConfiguredScoredEventCodes
    silrad_expected_event_codes = $silradExpectedEventCodes
    observed_silrad_event_codes = $observedSilradEventCodes
    missing_silrad_event_codes = $missingSilradEventCodes
    observed_event_codes = @($eventCodes | Sort-Object -Unique)
    configured_but_not_observed_event_codes = $configuredButNotObservedEventCodes
    safety_excluded_from_simulator_event_codes = $safetyExcludedFromSimulatorEventCodes
    process_tampering_safety_note = "Agent is configured to score Event ID 25 if observed. The safe simulator intentionally does not generate process tampering events."
    file_related_events_observed = $fileRelatedEventsObserved
    registry_related_events_observed = $registryRelatedEventsObserved
    process_access_events_observed = $processAccessEventsObserved
    image_load_events_observed = $imageLoadEventsObserved
    dns_events_observed = $dnsEventsObserved
    readiness_status = $readinessStatus
    recommendations = @($recommendations)
}

$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8

$summary = [System.Collections.Generic.List[string]]::new()
$summary.Add("# Sysmon SILRAD readiness summary")
$summary.Add("")
$summary.Add("- Generated at: $generatedAt")
$summary.Add("- Sysmon service present: $sysmonServiceAvailable")
$summary.Add("- Sysmon log available: $sysmonLogAvailable")
$summary.Add("- Total events checked: $($events.Count)")
$summary.Add("- Readiness status: $readinessStatus")
$summary.Add("- Event code counts: $($eventCodeCounts | ConvertTo-Json -Compress)")
$summary.Add("- Agent configured scored event codes: $($agentConfiguredScoredEventCodes -join ', ')")
$summary.Add("- SILRAD expected event codes: $($silradExpectedEventCodes -join ', ')")
$summary.Add("- Observed SILRAD event codes: $($observedSilradEventCodes -join ', ')")
$summary.Add("- Configured but not observed event codes: $($configuredButNotObservedEventCodes -join ', ')")
$summary.Add("- Safety-excluded simulator event codes: $($safetyExcludedFromSimulatorEventCodes -join ', ')")
$summary.Add("- Process tampering safety note: Agent is configured to score Event ID 25 if observed. The safe simulator intentionally does not generate process tampering events.")
$summary.Add("- File-related events observed: $fileRelatedEventsObserved")
$summary.Add("- Registry-related events observed: $registryRelatedEventsObserved")
$summary.Add("- Process access events observed: $processAccessEventsObserved")
$summary.Add("- Image load events observed: $imageLoadEventsObserved")
$summary.Add("- DNS events observed: $dnsEventsObserved")
$summary.Add("")
$summary.Add("## Recommendations")
$summary.Add("")
foreach ($recommendation in $recommendations) {
    $summary.Add("- $recommendation")
}
$summary.Add("")
$summary.Add("This check is read-only. It does not download Sysmon configuration and does not modify system-level Sysmon settings.")
$summary | Set-Content -LiteralPath $summaryPath -Encoding UTF8

Write-Host "Sysmon SILRAD readiness report:"
Write-Host "  $reportPath"
Write-Host "  $summaryPath"
Write-Host "Readiness status: $readinessStatus"

if ($OpenReport) {
    Start-Process -FilePath $summaryPath
}
