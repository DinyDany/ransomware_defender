function Read-MeasurementJson {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

function Initialize-ExportPerformance {
    $script:ExportPerformanceStartedAt = Get-Date
    $script:LoadedSimulatorRunCount = 0
    $script:ScannedJsonlLineCount = 0
    $script:MatchedJsonlLineCount = 0
}

function Write-ExportPerformanceReport {
    param([string]$LogsDirectory, [string]$MeasurementId)

    if ([string]::IsNullOrWhiteSpace($LogsDirectory)) {
        return
    }

    $startedAt = if ($script:ExportPerformanceStartedAt) { $script:ExportPerformanceStartedAt } else { Get-Date }
    $durationSeconds = [math]::Round(((Get-Date) - $startedAt).TotalSeconds, 3)
    $report = [ordered]@{
        measurement_id = $MeasurementId
        loaded_simulator_run_count = [int]$script:LoadedSimulatorRunCount
        scanned_jsonl_line_count = [int]$script:ScannedJsonlLineCount
        matched_jsonl_line_count = [int]$script:MatchedJsonlLineCount
        export_duration_seconds = $durationSeconds
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
    }

    New-Item -ItemType Directory -Force -Path $LogsDirectory | Out-Null
    $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $LogsDirectory "export_performance_report.json") -Encoding UTF8
}

function New-SafeMeasurementId {
    param(
        [string]$MeasurementName,
        [string]$MeasurementType,
        [string]$ActiveProfile
    )

    $base = if (-not [string]::IsNullOrWhiteSpace($ActiveProfile) -and
        -not [string]::IsNullOrWhiteSpace($MeasurementName) -and
        -not ([string]$MeasurementName).StartsWith([string]$ActiveProfile, [System.StringComparison]::OrdinalIgnoreCase)) {
        "$ActiveProfile $MeasurementName"
    } elseif (-not [string]::IsNullOrWhiteSpace($MeasurementName)) {
        $MeasurementName
    } elseif (-not [string]::IsNullOrWhiteSpace($MeasurementType)) {
        $MeasurementType
    } elseif (-not [string]::IsNullOrWhiteSpace($ActiveProfile)) {
        $ActiveProfile
    } else {
        "measurement"
    }

    $slug = ([string]$base).ToLowerInvariant() -replace '[^a-z0-9]+', '_'
    $slug = $slug.Trim('_')
    if ([string]::IsNullOrWhiteSpace($slug)) {
        $slug = "measurement"
    }

    return "$(Get-Date -Format "yyyyMMdd_HHmmss")_$slug"
}

function Get-ObjectValue {
    param($Object, [string]$Name)

    if ($null -eq $Object) {
        return $null
    }

    if ($Object.PSObject.Properties.Name -contains $Name) {
        return $Object.$Name
    }

    return $null
}

function Convert-ToIsoUtcDateTimeString {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    try {
        if ($Value -is [DateTimeOffset]) {
            return $Value.ToUniversalTime().UtcDateTime.ToString("o")
        }

        if ($Value -is [DateTime]) {
            $dateTime = [DateTime]$Value
            if ($dateTime.Kind -eq [DateTimeKind]::Unspecified) {
                $dateTime = [DateTime]::SpecifyKind($dateTime, [DateTimeKind]::Local)
            }

            return $dateTime.ToUniversalTime().ToString("o")
        }

        return [DateTimeOffset]::Parse(
            [string]$Value,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [System.Globalization.DateTimeStyles]::AssumeLocal).ToUniversalTime().UtcDateTime.ToString("o")
    } catch {
        return (Get-Date).ToUniversalTime().ToString("o")
    }
}

function Convert-ToUtcDateTimeOffsetOrNull {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    if ($Value -is [DateTimeOffset]) { return $Value.ToUniversalTime() }
    if ($Value -is [DateTime]) { return [DateTimeOffset]::new($Value).ToUniversalTime() }
    try {
        return [DateTimeOffset]::Parse(
            [string]$Value,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [System.Globalization.DateTimeStyles]::AssumeUniversal).ToUniversalTime()
    } catch {
        return $null
    }
}

function Test-BelongsToMeasurementScope {
    param(
        $Object,
        [string]$MeasurementId,
        $StartedAt,
        $FinishedAt,
        [System.IO.FileInfo]$FileInfo = $null,
        [string[]]$TimestampProperties = @("started_at", "timestamp", "created_at", "finished_at")
    )

    $objectMeasurementId = Get-ObjectValue $Object "measurement_id"
    if (-not [string]::IsNullOrWhiteSpace([string]$objectMeasurementId)) {
        return -not [string]::IsNullOrWhiteSpace($MeasurementId) -and
            [string]::Equals([string]$objectMeasurementId, $MeasurementId, [System.StringComparison]::OrdinalIgnoreCase)
    }

    $measurementStart = Convert-ToUtcDateTimeOffsetOrNull $StartedAt
    if ($null -eq $measurementStart) {
        return $true
    }

    $measurementFinish = Convert-ToUtcDateTimeOffsetOrNull $FinishedAt
    $upperBound = if ($null -ne $measurementFinish) {
        $measurementFinish.AddSeconds(30)
    } else {
        [DateTimeOffset]::UtcNow.AddSeconds(30)
    }

    foreach ($propertyName in $TimestampProperties) {
        $timestampValue = Get-ObjectValue $Object $propertyName
        $timestamp = Convert-ToUtcDateTimeOffsetOrNull $timestampValue
        if ($null -ne $timestamp) {
            return $timestamp -ge $measurementStart -and $timestamp -le $upperBound
        }
    }

    if ($FileInfo) {
        $createdAt = [DateTimeOffset]::new($FileInfo.CreationTimeUtc)
        $writtenAt = [DateTimeOffset]::new($FileInfo.LastWriteTimeUtc)
        return ($createdAt -ge $measurementStart -and $createdAt -le $upperBound) -or
            ($writtenAt -ge $measurementStart -and $writtenAt -le $upperBound)
    }

    return $false
}

function Get-CurrentMeasurementScope {
    param(
        [string]$SourceDirectory,
        [string]$LogsDirectory,
        [string]$MeasurementId
    )

    $metadata = Read-MeasurementJson (Join-Path $SourceDirectory "run_metadata.json")
    if (-not $metadata -and -not [string]::IsNullOrWhiteSpace($LogsDirectory)) {
        $metadata = Read-MeasurementJson (Join-Path $LogsDirectory "run_metadata.json")
    }

    $resolvedId = if (-not [string]::IsNullOrWhiteSpace($MeasurementId)) {
        $MeasurementId
    } elseif ($metadata -and $metadata.measurement_id) {
        [string]$metadata.measurement_id
    } else {
        $null
    }

    $startedAt = if ($metadata -and $metadata.started_at) { [string]$metadata.started_at } else { $null }
    $finishedAt = if ($metadata -and $metadata.finished_at) { [string]$metadata.finished_at } else { $null }
    $scenarioRunIds = if ($metadata -and $metadata.scenario_run_ids) {
        @($metadata.scenario_run_ids | ForEach-Object { [string]$_ })
    } else {
        @()
    }

    return [pscustomobject]@{
        measurement_id = $resolvedId
        started_at = $startedAt
        finished_at = $finishedAt
        started_at_utc = Convert-ToUtcDateTimeOffsetOrNull $startedAt
        finished_at_utc = Convert-ToUtcDateTimeOffsetOrNull $finishedAt
        scenario_run_ids = $scenarioRunIds
        scenario_run_count = $scenarioRunIds.Count
        metadata = $metadata
    }
}

function Test-MeasurementIdMatches {
    param($Report, [string]$MeasurementId)

    $reportMeasurementId = Get-ObjectValue $Report "measurement_id"
    return -not [string]::IsNullOrWhiteSpace([string]$reportMeasurementId) -and
        -not [string]::IsNullOrWhiteSpace($MeasurementId) -and
        [string]::Equals([string]$reportMeasurementId, $MeasurementId, [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-ScenarioRunIdFromSourceFile {
    param($ScenarioResult)

    $sourceRunFile = Get-ObjectValue $ScenarioResult "source_run_file"
    if ([string]::IsNullOrWhiteSpace([string]$sourceRunFile)) {
        return $null
    }

    try {
        return [System.IO.Path]::GetFileNameWithoutExtension([string]$sourceRunFile)
    } catch {
        return $null
    }
}

function Get-ExpectedScenarioResult {
    param([string]$Scenario)

    switch ($Scenario) {
        "benign-small" { return "allow" }
        "benign-editor" { return "allow" }
        "benign-document-editing" { return "allow" }
        "benign-backup" { return "allow_or_warn" }
        "benign-photo-import" { return "allow_or_warn" }
        "benign-project-build" { return "allow_or_warn" }
        "benign-package-restore" { return "allow_or_warn" }
        "benign-log-rotation" { return "allow_or_warn" }
        "benign-backup-large" { return "allow_or_warn" }
        "suspicious-mass-write" { return "warn_or_block" }
        "suspicious-rename" { return "warn_or_block" }
        "controlled-real-encryption" { return "warn_or_block" }
        "advanced-ransomware-like" { return "process_window_warn_or_block" }
        "controlled-ransomware-like-advanced" { return "process_window_warn_or_block" }
        "controlled-termination-demo" { return "controlled_termination" }
        default { return "unknown" }
    }
}

function Set-ObjectProperty {
    param($Object, [string]$Name, $Value)

    if ($null -eq $Object) {
        return
    }

    if ($Object.PSObject.Properties.Name -contains $Name) {
        $Object.PSObject.Properties[$Name].Value = $Value
    } else {
        $Object | Add-Member -NotePropertyName $Name -NotePropertyValue $Value
    }
}

function Get-ScenarioEvaluation {
    param(
        [string]$Scenario,
        [string]$ExpectedResult,
        [int]$TotalDecisions,
        [int]$AllowCount,
        [int]$WarnCount,
        [int]$BlockCount,
        [double]$DetectionRate,
        [double]$BlockRate,
        [double]$AllowRate
    )

    if ([string]::Equals($Scenario, "controlled-real-encryption", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ($BlockCount -eq 0 -or $DetectionRate -lt 0.25) {
            return [pscustomobject]@{ status = "failed"; reason = "Controlled real encryption did not produce enough warn/block decisions." }
        }

        if ($BlockCount -ge 1 -and $DetectionRate -ge 0.60 -and $AllowRate -le 0.40) {
            return [pscustomobject]@{ status = "passed"; reason = "Controlled real encryption was detected consistently." }
        }

        return [pscustomobject]@{ status = "partial_pass"; reason = "Controlled real encryption produced block decisions, but most encryption windows were allowed." }
    }

    if ([string]::Equals($Scenario, "suspicious-mass-write", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ($DetectionRate -ge 0.60) {
            return [pscustomobject]@{ status = "passed"; reason = "Suspicious mass-write activity was detected in most decision windows." }
        }
        if ($DetectionRate -ge 0.25) {
            return [pscustomobject]@{ status = "partial_pass"; reason = "Suspicious mass-write activity was detected, but coverage was weak." }
        }
        return [pscustomobject]@{ status = "failed"; reason = "Suspicious mass-write activity was mostly allowed." }
    }

    if ([string]::Equals($Scenario, "suspicious-rename", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ($BlockCount -ge 1 -and $DetectionRate -ge 0.50) {
            return [pscustomobject]@{ status = "passed"; reason = "Suspicious rename activity produced block decisions with sufficient coverage." }
        }
        if ($BlockCount -ge 1 -or $DetectionRate -ge 0.30) {
            return [pscustomobject]@{ status = "partial_pass"; reason = "Suspicious rename activity was detected, but coverage was weak." }
        }
        return [pscustomobject]@{ status = "failed"; reason = "Suspicious rename activity was mostly allowed." }
    }

    if ([string]::Equals($ExpectedResult, "allow", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ($BlockCount -gt 0) {
            return [pscustomobject]@{ status = "failed"; reason = "Benign allow scenario produced block decisions." }
        }
        if ($WarnCount -gt 0) {
            return [pscustomobject]@{ status = "partial_pass"; reason = "Benign allow scenario produced warnings but no blocks." }
        }
        return [pscustomobject]@{ status = "passed"; reason = "Benign allow scenario stayed fully allowed." }
    }

    if ([string]::Equals($ExpectedResult, "allow_or_warn", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ([string]::Equals($Scenario, "benign-project-build", [System.StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals($Scenario, "benign-package-restore", [System.StringComparison]::OrdinalIgnoreCase)) {
            if ($BlockCount -eq 0) {
                return [pscustomobject]@{ status = "passed"; reason = "Benign build/package activity produced no block decisions." }
            }
            if ($BlockCount -eq 1 -and $DetectionRate -le 0.25 -and $BlockRate -le 0.25) {
                return [pscustomobject]@{ status = "partial_pass"; reason = "Benign build/package activity produced one low-rate block decision." }
            }
            return [pscustomobject]@{ status = "failed"; reason = "Benign build/package activity produced too many block decisions." }
        }

        if ($BlockCount -eq 0) {
            return [pscustomobject]@{ status = "passed"; reason = "Benign allow_or_warn scenario produced no block decisions." }
        }
        return [pscustomobject]@{ status = "failed"; reason = "Benign allow_or_warn scenario produced block decisions." }
    }

    if ([string]::Equals($ExpectedResult, "warn_or_block", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ($DetectionRate -ge 0.60) {
            return [pscustomobject]@{ status = "passed"; reason = "Suspicious activity was detected in most decision windows." }
        }
        if ($DetectionRate -ge 0.25) {
            return [pscustomobject]@{ status = "partial_pass"; reason = "Suspicious activity was detected, but coverage was weak." }
        }
        return [pscustomobject]@{ status = "failed"; reason = "Suspicious activity was mostly allowed." }
    }

    if ([string]::Equals($ExpectedResult, "controlled_termination", [System.StringComparison]::OrdinalIgnoreCase)) {
        if ($BlockCount -gt 0) {
            return [pscustomobject]@{ status = "partial_pass"; reason = "Block decision recorded without confirmed SafeWorker termination." }
        }
        return [pscustomobject]@{ status = "failed"; reason = "Controlled termination scenario did not reach block." }
    }

    return [pscustomobject]@{ status = "failed"; reason = "Unknown scenario expectation." }
}

function Get-AdvancedDetectionEvaluation {
    param($Scenario)
    if ($Scenario.aggregate_enforcement_successful -eq $true -or [int]$Scenario.successful_test_terminations -gt 0) {
        return [pscustomobject]@{ status = "passed"; reason = "The response log confirms worker termination." }
    }
    if ([int]$Scenario.aggregate_block_windows -gt 0 -or [int]$Scenario.aggregate_warn_windows -gt 0 -or
        [int]$Scenario.warn_count -gt 0 -or [int]$Scenario.block_count -gt 0) {
        return [pscustomobject]@{ status = "partial_pass"; reason = "The test process was detected. No termination was confirmed." }
    }
    if ([int]$Scenario.total_decisions -gt 0 -or [int]$Scenario.aggregate_allow_windows -gt 0) {
        return [pscustomobject]@{ status = "failed"; reason = "No warning or block was recorded for the test process." }
    }
    return [pscustomobject]@{ status = "inconclusive"; reason = "No decisions could be attributed to the test process." }
}

function Update-ScenarioEvaluationFields {
    param($ScenarioResult)

    $total = if ($null -ne (Get-ObjectValue $ScenarioResult "total_decisions")) { [int](Get-ObjectValue $ScenarioResult "total_decisions") } else { 0 }
    $allow = if ($null -ne (Get-ObjectValue $ScenarioResult "allow_count")) { [int](Get-ObjectValue $ScenarioResult "allow_count") } else { 0 }
    $warn = if ($null -ne (Get-ObjectValue $ScenarioResult "warn_count")) { [int](Get-ObjectValue $ScenarioResult "warn_count") } else { 0 }
    $block = if ($null -ne (Get-ObjectValue $ScenarioResult "block_count")) { [int](Get-ObjectValue $ScenarioResult "block_count") } else { 0 }
    $detection = $warn + $block
    $detectionRate = if ($total -gt 0) { [math]::Round($detection / $total, 3) }
    $blockRate = if ($total -gt 0) { [math]::Round($block / $total, 3) }
    $allowRate = if ($total -gt 0) { [math]::Round($allow / $total, 3) }
    $scenario = [string](Get-ObjectValue $ScenarioResult "scenario")
    $expected = if (Get-ObjectValue $ScenarioResult "expected_result") {
        [string](Get-ObjectValue $ScenarioResult "expected_result")
    } else {
        Get-ExpectedScenarioResult $scenario
    }
    $isAdvancedRansomwareLike = [string]::Equals($scenario, "advanced-ransomware-like", [System.StringComparison]::OrdinalIgnoreCase) -or
        [string]::Equals($scenario, "controlled-ransomware-like-advanced", [System.StringComparison]::OrdinalIgnoreCase)
    $evaluation = if ($isAdvancedRansomwareLike) {
        Get-AdvancedDetectionEvaluation $ScenarioResult
    } elseif ($expected -eq "controlled_termination" -and [int]$ScenarioResult.successful_test_terminations -gt 0) {
        [pscustomobject]@{ status = "passed"; reason = "SafeWorker termination confirmed by the response log." }
    } elseif ($total -eq 0 -and -not (Get-ObjectValue $ScenarioResult "successful_test_terminations") -and
        (Get-ObjectValue $ScenarioResult "prevention_successful") -ne $true) {
        [pscustomobject]@{ status = "inconclusive"; reason = "No measurement decisions were recorded for this scenario." }
    } else {
        Get-ScenarioEvaluation `
            -Scenario $scenario `
            -ExpectedResult $expected `
            -TotalDecisions $total `
            -AllowCount $allow `
            -WarnCount $warn `
            -BlockCount $block `
            -DetectionRate $detectionRate `
            -BlockRate $blockRate `
            -AllowRate $allowRate
    }

    Set-ObjectProperty -Object $ScenarioResult -Name "expected_result" -Value $expected
    Set-ObjectProperty -Object $ScenarioResult -Name "detection_count" -Value $detection
    Set-ObjectProperty -Object $ScenarioResult -Name "detection_rate" -Value $detectionRate
    Set-ObjectProperty -Object $ScenarioResult -Name "block_rate" -Value $blockRate
    Set-ObjectProperty -Object $ScenarioResult -Name "allow_rate" -Value $allowRate
    Set-ObjectProperty -Object $ScenarioResult -Name "evaluation_status" -Value $evaluation.status
    Set-ObjectProperty -Object $ScenarioResult -Name "evaluation_reason" -Value $evaluation.reason
    Set-ObjectProperty -Object $ScenarioResult -Name "test_passed" -Value ([string]::Equals($evaluation.status, "passed", [System.StringComparison]::OrdinalIgnoreCase))
    return $ScenarioResult
}

function New-ScenarioResultsFromSimulatorRuns {
    param(
        [string]$SourceDirectory,
        [string]$LogsDirectory,
        [string[]]$ScenarioRunIds,
        [string]$MeasurementId
    )

    $candidateDirectories = @((Join-Path $SourceDirectory "simulator_runs"))

    $results = foreach ($runId in @($ScenarioRunIds)) {
        $run = $null
        $sourcePath = $null
        foreach ($directory in $candidateDirectories) {
            $path = Join-Path $directory "$runId.json"
            if (Test-Path -LiteralPath $path) {
                $run = Read-MeasurementJson $path
                $script:LoadedSimulatorRunCount = [int]$script:LoadedSimulatorRunCount + 1
                $sourcePath = $path
                break
            }
        }

        if (-not $run -or ($run.measurement_id -and $run.measurement_id -ne $MeasurementId) -or
            ($run.run_id -and $run.run_id -ne $runId)) {
            continue
        }

        $scenario = if ($run.scenario) { [string]$run.scenario } else { "unknown" }
        $expectedResult = Get-ExpectedScenarioResult $scenario
        [pscustomobject]@{
            measurement_id = $MeasurementId
            scenario = $scenario
            run_id = $runId
            started_at = $run.started_at
            finished_at = $run.finished_at
            source_run_file = $sourcePath
            total_decisions = 0
            allow_count = 0
            warn_count = 0
            block_count = 0
            max_probability = 0
            average_probability = 0
            expected_result = $expectedResult
            detection_count = 0
            detection_rate = 0
            block_rate = 0
            allow_rate = 0
            evaluation_status = "inconclusive"
            evaluation_reason = "No scoped decisions were available for this scenario."
            test_passed = $false
        }
    }

    return @($results)
}

function Set-TestReportMeasurementScope {
    param(
        $TestReport,
        $RunMetadata,
        [string]$MeasurementId,
        $StartedAt,
        $FinishedAt,
        [string]$SourceDirectory = $null,
        [string]$LogsDirectory = $null
    )

    if (-not $TestReport -or -not $TestReport.scenario_results) {
        return $TestReport
    }

    $metadataRunIds = @()
    if ($RunMetadata -and $RunMetadata.scenario_run_ids) {
        $metadataRunIds = @($RunMetadata.scenario_run_ids | ForEach-Object { [string]$_ })
    }

    $scopedResults = @($TestReport.scenario_results | Where-Object {
        $sourceRunId = Get-ScenarioRunIdFromSourceFile $_
        $rowId = if ($_.run_id) { [string]$_.run_id } else { $sourceRunId }
        (-not $sourceRunId -or $rowId -eq $sourceRunId) -and
            ($metadataRunIds.Count -eq 0 -or $metadataRunIds -contains $rowId) -and
            (Test-BelongsToMeasurementScope `
                -Object $_ `
                -MeasurementId $MeasurementId `
                -StartedAt $StartedAt `
                -FinishedAt $FinishedAt `
                -TimestampProperties @("started_at", "timestamp", "finished_at"))
    })

    if ($scopedResults.Count -eq 0 -and $metadataRunIds.Count -gt 0 -and
        -not [string]::IsNullOrWhiteSpace($SourceDirectory)) {
        $scopedResults = @(New-ScenarioResultsFromSimulatorRuns `
            -SourceDirectory $SourceDirectory `
            -LogsDirectory $LogsDirectory `
            -ScenarioRunIds $metadataRunIds `
            -MeasurementId $MeasurementId)
    }

    $scopedResults = @($scopedResults | ForEach-Object { Update-ScenarioEvaluationFields $_ })
    $passedCount = @($scopedResults | Where-Object { [string]::Equals([string]$_.evaluation_status, "passed", [System.StringComparison]::OrdinalIgnoreCase) }).Count
    $partialCount = @($scopedResults | Where-Object { [string]::Equals([string]$_.evaluation_status, "partial_pass", [System.StringComparison]::OrdinalIgnoreCase) }).Count
    $failedCount = @($scopedResults | Where-Object { [string]::Equals([string]$_.evaluation_status, "failed", [System.StringComparison]::OrdinalIgnoreCase) }).Count
    Set-ObjectProperty -Object $TestReport -Name "inconclusive_scenarios" -Value @($scopedResults | Where-Object evaluation_status -eq "inconclusive").Count
    $TestReport.PSObject.Properties["scenario_results"].Value = $scopedResults
    if ($TestReport.PSObject.Properties.Name -contains "total_scenarios") {
        $TestReport.PSObject.Properties["total_scenarios"].Value = $scopedResults.Count
    } else {
        $TestReport | Add-Member -NotePropertyName "total_scenarios" -NotePropertyValue $scopedResults.Count
    }
    if ($TestReport.PSObject.Properties.Name -contains "passed_scenarios") {
        $TestReport.PSObject.Properties["passed_scenarios"].Value = $passedCount
    } else {
        $TestReport | Add-Member -NotePropertyName "passed_scenarios" -NotePropertyValue $passedCount
    }
    if ($TestReport.PSObject.Properties.Name -contains "partial_scenarios") {
        $TestReport.PSObject.Properties["partial_scenarios"].Value = $partialCount
    } else {
        $TestReport | Add-Member -NotePropertyName "partial_scenarios" -NotePropertyValue $partialCount
    }
    if ($TestReport.PSObject.Properties.Name -contains "failed_scenarios") {
        $TestReport.PSObject.Properties["failed_scenarios"].Value = $failedCount
    } else {
        $TestReport | Add-Member -NotePropertyName "failed_scenarios" -NotePropertyValue $failedCount
    }

    return $TestReport
}

function Update-TestReportAggregateScenarioFields {
    param(
        $TestReport,
        $SilradProcessWindowReport,
        $AdvancedRansomwareLikeReport,
        $IsolatedLabEnforcementReport,
        $ControlledEncryptionPreventionReport
    )

    if (-not $TestReport -or -not $TestReport.scenario_results) {
        return $TestReport
    }

    foreach ($scenario in @($TestReport.scenario_results)) {
        $scenarioName = [string](Get-ObjectValue $scenario "scenario")
        $isAdvanced = [string]::Equals($scenarioName, "advanced-ransomware-like", [System.StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals($scenarioName, "controlled-ransomware-like-advanced", [System.StringComparison]::OrdinalIgnoreCase)

        if (-not $isAdvanced) {
            # One evaluation for HTML and Markdown, including older snapshots.
            if ($scenarioName -eq "controlled-termination-demo") {
                Update-ScenarioEvaluationFields $scenario | Out-Null
            } elseif ($null -ne $scenario.total_decisions -and $scenario.total_decisions -eq 0 -and
                      -not $scenario.successful_test_terminations -and -not $scenario.prevention_successful -and
                      -not $scenario.aggregate_enforcement_successful -and -not $scenario.aggregate_allow_windows -and
                      -not $scenario.aggregate_warn_windows -and -not $scenario.aggregate_block_windows) {
                Set-ObjectProperty $scenario evaluation_status "inconclusive"
                Set-ObjectProperty $scenario evaluation_reason "Nincs a tesztfolyamathoz köthető döntés."
                Set-ObjectProperty $scenario test_passed $false
            }
            continue
        }

        if ($null -ne (Get-ObjectValue $scenario "allow_count") -and $null -eq (Get-ObjectValue $scenario "event_level_allow")) {
            Set-ObjectProperty -Object $scenario -Name "event_level_allow" -Value (Get-ObjectValue $scenario "allow_count")
        }

        if ($null -ne (Get-ObjectValue $scenario "warn_count") -and $null -eq (Get-ObjectValue $scenario "event_level_warn")) {
            Set-ObjectProperty -Object $scenario -Name "event_level_warn" -Value (Get-ObjectValue $scenario "warn_count")
        }

        if ($null -ne (Get-ObjectValue $scenario "block_count") -and $null -eq (Get-ObjectValue $scenario "event_level_block")) {
            Set-ObjectProperty -Object $scenario -Name "event_level_block" -Value (Get-ObjectValue $scenario "block_count")
        }

        # Only the worker-specific summary may contribute to this scenario.
        $matchesRun = $AdvancedRansomwareLikeReport -and $scenario.run_id -and
            $AdvancedRansomwareLikeReport.run_id -eq $scenario.run_id -and
            $AdvancedRansomwareLikeReport.measurement_id -eq $TestReport.measurement_id -and
            $AdvancedRansomwareLikeReport.worker_process_id -gt 0 -and
            $AdvancedRansomwareLikeReport.worker_process_id -eq $scenario.worker_process_id
        foreach ($field in @("aggregate_allow_windows", "aggregate_warn_windows", "aggregate_block_windows", "final_decision_source")) {
            $value = if ($matchesRun) { Get-ObjectValue $AdvancedRansomwareLikeReport $field }
            Set-ObjectProperty -Object $scenario -Name $field -Value $value
        }
        $success = $matchesRun -and $AdvancedRansomwareLikeReport.aggregate_block_action_successful -eq $true
        Set-ObjectProperty -Object $scenario -Name "aggregate_enforcement_successful" -Value $success
        $evaluation = Get-AdvancedDetectionEvaluation $scenario
        Set-ObjectProperty -Object $scenario -Name "evaluation_status" -Value $evaluation.status
        Set-ObjectProperty -Object $scenario -Name "evaluation_reason" -Value $evaluation.reason
        Set-ObjectProperty -Object $scenario -Name "test_passed" -Value ($evaluation.status -eq "passed")
    }

    $results = @($TestReport.scenario_results)
    $passedCount = @($results | Where-Object { [string]::Equals([string](Get-ObjectValue $_ "evaluation_status"), "passed", [System.StringComparison]::OrdinalIgnoreCase) }).Count
    $partialCount = @($results | Where-Object { [string]::Equals([string](Get-ObjectValue $_ "evaluation_status"), "partial_pass", [System.StringComparison]::OrdinalIgnoreCase) }).Count
    $failedCount = @($results | Where-Object { [string]::Equals([string](Get-ObjectValue $_ "evaluation_status"), "failed", [System.StringComparison]::OrdinalIgnoreCase) }).Count

    Set-ObjectProperty -Object $TestReport -Name "passed_scenarios" -Value $passedCount
    Set-ObjectProperty -Object $TestReport -Name "partial_scenarios" -Value $partialCount
    Set-ObjectProperty -Object $TestReport -Name "failed_scenarios" -Value $failedCount
    Set-ObjectProperty -Object $TestReport -Name "inconclusive_scenarios" -Value @($results | Where-Object evaluation_status -eq "inconclusive").Count
    Set-ObjectProperty -Object $TestReport -Name "total_scenarios" -Value $results.Count
    return $TestReport
}

function Read-MeasurementJsonLines {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return @()
    }

    return @(Get-Content -LiteralPath $Path | Where-Object {
        -not [string]::IsNullOrWhiteSpace($_)
    } | ForEach-Object {
        try {
            $_ | ConvertFrom-Json
        } catch {
            $null
        }
    } | Where-Object { $null -ne $_ })
}

function Test-JsonEventBelongsToMeasurementScope {
    param($Event, $Scope)

    $payload = Get-ObjectValue $Event "payload"
    $eventMeasurementId = Get-ObjectValue $Event "measurement_id"
    if ([string]::IsNullOrWhiteSpace([string]$eventMeasurementId) -and $payload) {
        $eventMeasurementId = Get-ObjectValue $payload "measurement_id"
    }

    if (-not [string]::IsNullOrWhiteSpace([string]$eventMeasurementId)) {
        return [string]::Equals([string]$eventMeasurementId, [string]$Scope.measurement_id, [System.StringComparison]::OrdinalIgnoreCase)
    }

    $timestamp = Get-ObjectValue $Event "timestamp"
    if ([string]::IsNullOrWhiteSpace([string]$timestamp) -and $payload) {
        $timestamp = Get-ObjectValue $payload "timestamp"
    }

    return Test-BelongsToMeasurementScope `
        -Object ([pscustomobject]@{ timestamp = $timestamp }) `
        -MeasurementId $Scope.measurement_id `
        -StartedAt $Scope.started_at `
        -FinishedAt $Scope.finished_at `
        -TimestampProperties @("timestamp")
}

function Get-JsonLineTimestampText {
    param([string]$Line)

    if ([string]::IsNullOrWhiteSpace($Line)) {
        return $null
    }

    $match = [regex]::Match($Line, '"timestamp"\s*:\s*"([^"]+)"')
    if ($match.Success) {
        return $match.Groups[1].Value
    }

    return $null
}

function Test-JsonLineCanBeSkippedByScope {
    param([string]$Line, $Scope)

    if ($null -eq $Scope) {
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace([string]$Scope.measurement_id) -and
        $Line.IndexOf([string]$Scope.measurement_id, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
        return $false
    }

    $timestampText = Get-JsonLineTimestampText -Line $Line
    if ([string]::IsNullOrWhiteSpace($timestampText)) {
        return $false
    }

    $timestamp = Convert-ToUtcDateTimeOffsetOrNull $timestampText
    if ($null -eq $timestamp) {
        return $false
    }

    if ($Scope.started_at_utc -and $timestamp -lt $Scope.started_at_utc) {
        return $true
    }

    if ($Scope.finished_at_utc -and $timestamp -gt $Scope.finished_at_utc.AddSeconds(30)) {
        return $true
    }

    return $false
}

function Get-ScopedJsonLines {
    param(
        [string]$SourceDirectory,
        [string]$LogsDirectory,
        [string]$FileName,
        $Scope
    )

    $paths = @(
        (Join-Path $SourceDirectory $FileName),
        (Join-Path $LogsDirectory $FileName)
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique

    foreach ($path in $paths) {
        if (Test-Path -LiteralPath $path) {
            $matches = [System.Collections.Generic.List[object]]::new()
            foreach ($line in [System.IO.File]::ReadLines($path)) {
                $script:ScannedJsonlLineCount = [int]$script:ScannedJsonlLineCount + 1
                if ([string]::IsNullOrWhiteSpace($line)) {
                    continue
                }

                if (Test-JsonLineCanBeSkippedByScope -Line $line -Scope $Scope) {
                    continue
                }

                try {
                    $entry = $line | ConvertFrom-Json
                } catch {
                    continue
                }

                if (Test-JsonEventBelongsToMeasurementScope -Event $entry -Scope $Scope) {
                    $script:MatchedJsonlLineCount = [int]$script:MatchedJsonlLineCount + 1
                    $matches.Add($entry)
                }
            }

            return @($matches)
        }
    }

    return @()
}

function Copy-ScopedJsonlFile {
    param(
        [string]$SourcePath,
        [string]$DestinationPath,
        $Scope
    )

    if (-not (Test-Path -LiteralPath $SourcePath)) {
        return [pscustomobject]@{
            source_path = $SourcePath
            destination_path = $DestinationPath
            scanned_jsonl_line_count = 0
            matched_jsonl_line_count = 0
        }
    }

    $destinationDirectory = Split-Path -Parent $DestinationPath
    if (-not [string]::IsNullOrWhiteSpace($destinationDirectory)) {
        New-Item -ItemType Directory -Force -Path $destinationDirectory | Out-Null
    }

    $scanned = 0
    $matched = 0
    $writer = [System.IO.StreamWriter]::new($DestinationPath, $false, [System.Text.UTF8Encoding]::new($false))
    try {
        foreach ($line in [System.IO.File]::ReadLines($SourcePath)) {
            $scanned++
            if ([string]::IsNullOrWhiteSpace($line)) {
                continue
            }

            if (Test-JsonLineCanBeSkippedByScope -Line $line -Scope $Scope) {
                continue
            }

            try {
                $entry = $line | ConvertFrom-Json
            } catch {
                continue
            }

            if (Test-JsonEventBelongsToMeasurementScope -Event $entry -Scope $Scope) {
                $writer.WriteLine($line)
                $matched++
            }
        }
    } finally {
        $writer.Dispose()
    }

    $script:ScannedJsonlLineCount = [int]$script:ScannedJsonlLineCount + $scanned
    $script:MatchedJsonlLineCount = [int]$script:MatchedJsonlLineCount + $matched
    return [pscustomobject]@{
        source_path = $SourcePath
        destination_path = $DestinationPath
        scanned_jsonl_line_count = $scanned
        matched_jsonl_line_count = $matched
    }
}

function Get-DecisionValue {
    param($Payload)

    $decision = Get-ObjectValue $Payload "decision"
    if ([string]::IsNullOrWhiteSpace([string]$decision)) {
        return "unknown"
    }

    return ([string]$decision).ToLowerInvariant()
}

function Get-NumericObjectValue {
    param($Object, [string[]]$Names)

    foreach ($name in $Names) {
        $value = Get-ObjectValue $Object $name
        if ($null -ne $value -and -not [string]::IsNullOrWhiteSpace([string]$value)) {
            try {
                return [double]$value
            } catch {
                continue
            }
        }
    }

    return $null
}

function Get-ScopedDetectionReport {
    param($DetectionReport, [string]$SourceDirectory, [string]$LogsDirectory, $Scope)

    if (Test-MeasurementIdMatches -Report $DetectionReport -MeasurementId $Scope.measurement_id) {
        return $DetectionReport
    }

    $decisionEvents = @(Get-ScopedJsonLines -SourceDirectory $SourceDirectory -LogsDirectory $LogsDirectory -FileName "events.jsonl" -Scope $Scope |
        Where-Object { $_.eventType -eq "response_decision" -and $_.payload })
    $payloads = @($decisionEvents | ForEach-Object { $_.payload })
    $probabilities = @($payloads | ForEach-Object { Get-NumericObjectValue $_ @("ransomware_probability", "risk_score") } | Where-Object { $null -ne $_ })
    $averageProbability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Average).Average } else { 0 }
    $maxProbability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Maximum).Maximum } else { 0 }
    $warnEvents = @($payloads | Where-Object { (Get-DecisionValue $_) -eq "warn" })
    $blockedEvents = @($payloads | Where-Object { (Get-DecisionValue $_) -eq "block" })

    return [pscustomobject]@{
        measurement_id = $Scope.measurement_id
        total_decisions = $payloads.Count
        allow_count = @($payloads | Where-Object { (Get-DecisionValue $_) -eq "allow" }).Count
        warn_count = $warnEvents.Count
        block_count = $blockedEvents.Count
        average_probability = $averageProbability
        max_probability = $maxProbability
        blocked_events = $blockedEvents
        warn_events = $warnEvents
    }
}

function Get-ScopedAlertReport {
    param($AlertReport, [string]$SourceDirectory, [string]$LogsDirectory, $Scope)

    if (Test-MeasurementIdMatches -Report $AlertReport -MeasurementId $Scope.measurement_id) {
        return $AlertReport
    }

    $alerts = @(Get-ScopedJsonLines -SourceDirectory $SourceDirectory -LogsDirectory $LogsDirectory -FileName "alerts.jsonl" -Scope $Scope)
    return [pscustomobject]@{
        measurement_id = $Scope.measurement_id
        alert_count = $alerts.Count
        medium_alert_count = @($alerts | Where-Object { [string]::Equals([string]$_.severity, "medium", [System.StringComparison]::OrdinalIgnoreCase) -or [string]::Equals([string]$_.decision, "warn", [System.StringComparison]::OrdinalIgnoreCase) }).Count
        high_alert_count = @($alerts | Where-Object { [string]::Equals([string]$_.severity, "high", [System.StringComparison]::OrdinalIgnoreCase) -or [string]::Equals([string]$_.decision, "block", [System.StringComparison]::OrdinalIgnoreCase) }).Count
    }
}

function Get-ScopedResponseReport {
    param($ResponseReport, [string]$SourceDirectory, [string]$LogsDirectory, $Scope)

    if (Test-MeasurementIdMatches -Report $ResponseReport -MeasurementId $Scope.measurement_id) {
        return $ResponseReport
    }

    $actions = @(Get-ScopedJsonLines -SourceDirectory $SourceDirectory -LogsDirectory $LogsDirectory -FileName "response_actions.jsonl" -Scope $Scope)
    return [pscustomobject]@{
        measurement_id = $Scope.measurement_id
        total_response_actions = $actions.Count
        dry_run_actions = @($actions | Where-Object { $_.dryRun -eq $true }).Count
        real_actions = @($actions | Where-Object { $_.dryRun -eq $false }).Count
        attempted_real_actions = @($actions | Where-Object { $_.attempted_real_action -eq $true }).Count
        successful_test_terminations = @($actions | Where-Object { [string]::Equals([string]$_.real_action_result, "controlled_test_process_terminated", [System.StringComparison]::OrdinalIgnoreCase) }).Count
        successful_controlled_encryption_terminations = @($actions | Where-Object {
            [string]::Equals([string]$_.real_action_result, "controlled_test_process_terminated", [System.StringComparison]::OrdinalIgnoreCase) -and
            [string]::Equals([string]$_.target_process_name, "RansomwareDefense.SafeWorker", [System.StringComparison]::OrdinalIgnoreCase) -and
            ([string]$_.termination_reason).IndexOf("Controlled encryption", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            ([string]$_.target_process_path).IndexOf("\simulator\RansomwareDefense.SafeWorker\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0
        }).Count
        denied_terminations = @($actions | Where-Object { $_.termination_allowed -eq $false }).Count
        latest_actions = @($actions | Sort-Object timestamp -Descending | Select-Object -First 10)
    }
}

function Get-ScopedFileActivityComparisonReport {
    param($ComparisonReport, [string]$SourceDirectory, [string]$LogsDirectory, $Scope)

    if (Test-MeasurementIdMatches -Report $ComparisonReport -MeasurementId $Scope.measurement_id) {
        return $ComparisonReport
    }

    $fileActivityPayloads = @(Get-ScopedJsonLines -SourceDirectory $SourceDirectory -LogsDirectory $LogsDirectory -FileName "events.jsonl" -Scope $Scope |
        Where-Object { $_.eventType -eq "response_decision" -and $_.payload -and ([string](Get-ObjectValue $_.payload "source")).Contains("FILE_ACTIVITY") } |
        ForEach-Object { $_.payload } |
        Where-Object {
            $null -ne (Get-ObjectValue $_ "file_activity_model_available") -or
                $null -ne (Get-ObjectValue $_ "file_activity_model_probability") -or
                $null -ne (Get-ObjectValue $_ "decision_disagreement_type")
        })

    $probabilities = @($fileActivityPayloads | ForEach-Object { Get-NumericObjectValue $_ @("file_activity_model_probability") } | Where-Object { $null -ne $_ })
    return [pscustomobject]@{
        measurement_id = $Scope.measurement_id
        total_file_activity_decisions = $fileActivityPayloads.Count
        model_available_count = @($fileActivityPayloads | Where-Object { $_.file_activity_model_available -eq $true }).Count
        model_unavailable_count = @($fileActivityPayloads | Where-Object { $_.file_activity_model_available -ne $true }).Count
        agreement_count = @($fileActivityPayloads | Where-Object { $_.decision_agreement -eq $true }).Count
        disagreement_count = @($fileActivityPayloads | Where-Object { $_.decision_agreement -eq $false }).Count
        ml_higher_count = @($fileActivityPayloads | Where-Object { [string]::Equals([string]$_.decision_disagreement_type, "ml_higher", [System.StringComparison]::OrdinalIgnoreCase) }).Count
        heuristic_higher_count = @($fileActivityPayloads | Where-Object { [string]::Equals([string]$_.decision_disagreement_type, "heuristic_higher", [System.StringComparison]::OrdinalIgnoreCase) }).Count
        average_ml_probability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Average).Average } else { 0 }
        max_ml_probability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Maximum).Maximum } else { 0 }
        scenario_breakdown = @()
        latest_disagreements = @()
    }
}

function Get-CurrentMeasurementReportOrNull {
    param($Report, $Scope, [string]$MeasurementTypeMatch = $null)

    if (Test-MeasurementIdMatches -Report $Report -MeasurementId $Scope.measurement_id) {
        return $Report
    }

    if (-not [string]::IsNullOrWhiteSpace($MeasurementTypeMatch) -and
        $Scope.metadata -and
        ([string]$Scope.metadata.measurement_type).IndexOf($MeasurementTypeMatch, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
        return $Report
    }

    return $null
}

function Get-ScenarioRunIds {
    param(
        [string]$SourceDirectory,
        [string]$MeasurementId,
        [string]$StartedAt,
        [string]$FinishedAt
    )

    $simulatorRunsDirectory = Join-Path $SourceDirectory "simulator_runs"
    if (-not (Test-Path -LiteralPath $simulatorRunsDirectory)) {
        return @()
    }

    return @(Get-ChildItem -LiteralPath $simulatorRunsDirectory -Filter "*.json" -File |
        Sort-Object Name |
        ForEach-Object {
            $file = $_
            $run = Read-MeasurementJson $_.FullName
            $belongsToMeasurement = Test-BelongsToMeasurementScope `
                -Object $run `
                -MeasurementId $MeasurementId `
                -StartedAt $StartedAt `
                -FinishedAt $FinishedAt `
                -FileInfo $file `
                -TimestampProperties @("started_at", "timestamp", "created_at", "finished_at")

            if (-not $belongsToMeasurement) {
                return
            }

            if ($run -and $run.run_id) {
                [string]$run.run_id
            } else {
                [System.IO.Path]::GetFileNameWithoutExtension($_.Name)
            }
        })
}

function Format-HumanLocalDateTimeIfAvailable {
    param($Value)

    if (Get-Command -Name Format-HumanLocalDateTime -ErrorAction SilentlyContinue) {
        return Format-HumanLocalDateTime $Value
    }

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return "unknown"
    }

    try {
        $dateTime = if ($Value -is [DateTime]) {
            [DateTime]$Value
        } else {
            [DateTime]::Parse(
                [string]$Value,
                [System.Globalization.CultureInfo]::InvariantCulture,
                [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
            )
        }

        return $dateTime.ToLocalTime().ToString("MM/dd/yyyy HH:mm:ss", [System.Globalization.CultureInfo]::InvariantCulture)
    } catch {
        return [string]$Value
    }
}

function Get-MeasurementMetadata {
    param(
        [string]$SourceDirectory,
        [string]$LogsDirectory,
        [string]$MeasurementName,
        [string]$MeasurementType,
        [string]$MeasurementId,
        [string]$ActiveProfile,
        $DryRun,
        [string]$Status,
        [string]$FailedStep,
        [string]$ErrorMessage,
        [string]$StartedAt,
        [string]$FinishedAt,
        [Nullable[int]]$Repetitions = $null,
        $RunSafeTests = $null,
        $RunHoldoutCollection = $null,
        $RunHoldoutEvaluation = $null,
        $RunControlledTerminationDemo = $null,
        $RunControlledEncryptionPrevention = $null,
        [Nullable[int]]$ControlledEncryptionWorkerDelayMs = $null,
        $AgentStartedByScript = $null,
        $AgentReusedExisting = $null,
        $AgentProcessId = $null,
        $AgentStoppedByScript = $null,
        [string]$AgentStopResult = $null,
        [string]$AgentStdoutLog = $null,
        [string]$AgentStderrLog = $null,
        [string]$TargetDirectory,
        [string]$Notes = "Auto-created measurement metadata.",
        [switch]$CreateIfMissing
    )

    if ([string]::IsNullOrWhiteSpace($SourceDirectory)) {
        $SourceDirectory = if (-not [string]::IsNullOrWhiteSpace($LogsDirectory)) {
            $LogsDirectory
        } else {
            (Get-Location).Path
        }
    }

    $metadataPath = Join-Path $SourceDirectory "run_metadata.json"
    $metadata = Read-MeasurementJson $metadataPath
    $context = Read-MeasurementJson (Join-Path $SourceDirectory "current_measurement_context.json")
    if (-not $context -and -not [string]::IsNullOrWhiteSpace($LogsDirectory)) {
        $context = Read-MeasurementJson (Join-Path $LogsDirectory "current_measurement_context.json")
    }
    $health = Read-MeasurementJson (Join-Path $SourceDirectory "health_status.json")
    $detection = Read-MeasurementJson (Join-Path $SourceDirectory "detection_report.json")
    $testReport = Read-MeasurementJson (Join-Path $SourceDirectory "test_evaluation_report.json")

    $resolvedName = if (-not [string]::IsNullOrWhiteSpace($MeasurementName)) {
        $MeasurementName
    } elseif (Get-ObjectValue $metadata "measurement_name") {
        [string](Get-ObjectValue $metadata "measurement_name")
    } elseif (Get-ObjectValue $context "measurement_name") {
        [string](Get-ObjectValue $context "measurement_name")
    } else {
        "Measurement $(Split-Path -Leaf $SourceDirectory)"
    }

    $resolvedType = if (-not [string]::IsNullOrWhiteSpace($MeasurementType)) {
        $MeasurementType
    } elseif (Get-ObjectValue $metadata "measurement_type") {
        [string](Get-ObjectValue $metadata "measurement_type")
    } elseif (Get-ObjectValue $context "measurement_type") {
        [string](Get-ObjectValue $context "measurement_type")
    } elseif ($testReport) {
        "DemoSafe safe test"
    } else {
        "Metadata validation"
    }

    $resolvedProfile = if (-not [string]::IsNullOrWhiteSpace($ActiveProfile)) {
        $ActiveProfile
    } elseif (Get-ObjectValue $metadata "active_profile") {
        [string](Get-ObjectValue $metadata "active_profile")
    } elseif (Get-ObjectValue $context "active_profile") {
        [string](Get-ObjectValue $context "active_profile")
    } elseif (Get-ObjectValue $health "active_profile") {
        [string](Get-ObjectValue $health "active_profile")
    } elseif (Get-ObjectValue $detection "active_profile") {
        [string](Get-ObjectValue $detection "active_profile")
    } else {
        "unknown"
    }

    $resolvedDryRun = if ($null -ne $DryRun -and -not [string]::IsNullOrWhiteSpace([string]$DryRun)) {
        [bool]$DryRun
    } elseif ($null -ne (Get-ObjectValue $metadata "dry_run")) {
        [bool](Get-ObjectValue $metadata "dry_run")
    } elseif ($null -ne (Get-ObjectValue $context "dry_run")) {
        [bool](Get-ObjectValue $context "dry_run")
    } elseif ($null -ne (Get-ObjectValue $health "dry_run")) {
        [bool](Get-ObjectValue $health "dry_run")
    } elseif ($null -ne (Get-ObjectValue $detection "dry_run")) {
        [bool](Get-ObjectValue $detection "dry_run")
    } else {
        $true
    }

    $resolvedId = if (-not [string]::IsNullOrWhiteSpace($MeasurementId)) {
        $MeasurementId
    } elseif (Get-ObjectValue $metadata "measurement_id") {
        [string](Get-ObjectValue $metadata "measurement_id")
    } elseif (Get-ObjectValue $context "measurement_id") {
        [string](Get-ObjectValue $context "measurement_id")
    } elseif (Get-ObjectValue $detection "measurement_id") {
        [string](Get-ObjectValue $detection "measurement_id")
    } else {
        New-SafeMeasurementId -MeasurementName $resolvedName -MeasurementType $resolvedType -ActiveProfile $resolvedProfile
    }

    $createdAt = if (Get-ObjectValue $metadata "created_at") {
        Convert-ToIsoUtcDateTimeString (Get-ObjectValue $metadata "created_at")
    } else {
        (Get-Date).ToUniversalTime().ToString("o")
    }

    $resolvedStartedAt = if (-not [string]::IsNullOrWhiteSpace($StartedAt)) {
        Convert-ToIsoUtcDateTimeString $StartedAt
    } elseif (Get-ObjectValue $metadata "started_at") {
        Convert-ToIsoUtcDateTimeString (Get-ObjectValue $metadata "started_at")
    } elseif (Get-ObjectValue $context "started_at") {
        Convert-ToIsoUtcDateTimeString (Get-ObjectValue $context "started_at")
    } else {
        $createdAt
    }

    $resolvedFinishedAt = if (-not [string]::IsNullOrWhiteSpace($FinishedAt)) {
        Convert-ToIsoUtcDateTimeString $FinishedAt
    } elseif (Get-ObjectValue $metadata "finished_at") {
        Convert-ToIsoUtcDateTimeString (Get-ObjectValue $metadata "finished_at")
    } elseif (Get-ObjectValue $context "finished_at") {
        Convert-ToIsoUtcDateTimeString (Get-ObjectValue $context "finished_at")
    } else {
        $null
    }

    $existingMetadataId = if ($metadata -and (Get-ObjectValue $metadata "measurement_id")) { [string](Get-ObjectValue $metadata "measurement_id") } else { $null }
    $existingScenarioRunIds = if ($metadata -and (Get-ObjectValue $metadata "scenario_run_ids")) {
        @((Get-ObjectValue $metadata "scenario_run_ids") | ForEach-Object { [string]$_ })
    } else {
        @()
    }
    $scenarioRunIds = if ($existingScenarioRunIds.Count -gt 0 -and
        [string]::Equals($existingMetadataId, $resolvedId, [System.StringComparison]::OrdinalIgnoreCase)) {
        $existingScenarioRunIds
    } else {
        @(Get-ScenarioRunIds -SourceDirectory $SourceDirectory -MeasurementId $resolvedId -StartedAt $resolvedStartedAt -FinishedAt $resolvedFinishedAt)
    }
    if ($scenarioRunIds.Count -eq 0 -and $testReport -and $testReport.scenario_results) {
        $scenarioRunIds = @($testReport.scenario_results |
            Where-Object {
                $_.run_id -and (Test-BelongsToMeasurementScope `
                    -Object $_ `
                    -MeasurementId $resolvedId `
                    -StartedAt $resolvedStartedAt `
                    -FinishedAt $resolvedFinishedAt `
                    -TimestampProperties @("started_at", "timestamp", "finished_at"))
            } |
            ForEach-Object { [string]$_.run_id })
    }

    $resolvedStatus = if (-not [string]::IsNullOrWhiteSpace($Status)) {
        $Status
    } elseif (Get-ObjectValue $metadata "status") {
        [string](Get-ObjectValue $metadata "status")
    } else {
        "initialized"
    }

    $resolvedFailedStep = if (-not [string]::IsNullOrWhiteSpace($FailedStep)) {
        $FailedStep
    } elseif (Get-ObjectValue $metadata "failed_step") {
        [string](Get-ObjectValue $metadata "failed_step")
    } else {
        $null
    }

    $resolvedErrorMessage = if (-not [string]::IsNullOrWhiteSpace($ErrorMessage)) {
        $ErrorMessage
    } elseif (Get-ObjectValue $metadata "error_message") {
        [string](Get-ObjectValue $metadata "error_message")
    } else {
        $null
    }

    $durationSeconds = $null
    if (-not [string]::IsNullOrWhiteSpace($resolvedStartedAt) -and -not [string]::IsNullOrWhiteSpace($resolvedFinishedAt)) {
        try {
            $start = [DateTimeOffset]::Parse([string]$resolvedStartedAt)
            $finish = [DateTimeOffset]::Parse([string]$resolvedFinishedAt)
            $durationSeconds = [math]::Max(0, [math]::Round(($finish - $start).TotalSeconds, 0))
        } catch {
            $durationSeconds = $null
        }
    } elseif ($null -ne (Get-ObjectValue $metadata "duration_seconds")) {
        $durationSeconds = Get-ObjectValue $metadata "duration_seconds"
    }

    $resolvedRepetitions = if ($null -ne $Repetitions) {
        [int]$Repetitions
    } elseif ($null -ne (Get-ObjectValue $metadata "repetitions")) {
        [int](Get-ObjectValue $metadata "repetitions")
    } else {
        $null
    }

    $resolvedRunSafeTests = if ($null -ne $RunSafeTests) { [bool]$RunSafeTests } elseif ($null -ne (Get-ObjectValue $metadata "run_safe_tests")) { [bool](Get-ObjectValue $metadata "run_safe_tests") } else { $null }
    $resolvedRunHoldoutCollection = if ($null -ne $RunHoldoutCollection) { [bool]$RunHoldoutCollection } elseif ($null -ne (Get-ObjectValue $metadata "run_holdout_collection")) { [bool](Get-ObjectValue $metadata "run_holdout_collection") } else { $null }
    $resolvedRunHoldoutEvaluation = if ($null -ne $RunHoldoutEvaluation) { [bool]$RunHoldoutEvaluation } elseif ($null -ne (Get-ObjectValue $metadata "run_holdout_evaluation")) { [bool](Get-ObjectValue $metadata "run_holdout_evaluation") } else { $null }
    $resolvedRunControlledTerminationDemo = if ($null -ne $RunControlledTerminationDemo) { [bool]$RunControlledTerminationDemo } elseif ($null -ne (Get-ObjectValue $metadata "run_controlled_termination_demo")) { [bool](Get-ObjectValue $metadata "run_controlled_termination_demo") } else { $null }
    $resolvedRunControlledEncryptionPrevention = if ($null -ne $RunControlledEncryptionPrevention) { [bool]$RunControlledEncryptionPrevention } elseif ($null -ne (Get-ObjectValue $metadata "run_controlled_encryption_prevention")) { [bool](Get-ObjectValue $metadata "run_controlled_encryption_prevention") } else { $null }
    $resolvedControlledEncryptionWorkerDelayMs = if ($null -ne $ControlledEncryptionWorkerDelayMs) {
        [int]$ControlledEncryptionWorkerDelayMs
    } elseif ($null -ne (Get-ObjectValue $metadata "controlled_encryption_worker_delay_ms")) {
        [int](Get-ObjectValue $metadata "controlled_encryption_worker_delay_ms")
    } elseif ($null -ne (Get-ObjectValue $metadata "worker_delay_ms")) {
        [int](Get-ObjectValue $metadata "worker_delay_ms")
    } else {
        $null
    }
    $resolvedAgentStartedByScript = if ($null -ne $AgentStartedByScript) { [bool]$AgentStartedByScript } elseif ($null -ne (Get-ObjectValue $metadata "agent_started_by_script")) { [bool](Get-ObjectValue $metadata "agent_started_by_script") } else { $false }
    $resolvedAgentReusedExisting = if ($null -ne $AgentReusedExisting) { [bool]$AgentReusedExisting } elseif ($null -ne (Get-ObjectValue $metadata "agent_reused_existing")) { [bool](Get-ObjectValue $metadata "agent_reused_existing") } else { $false }
    $resolvedAgentProcessId = if ($null -ne $AgentProcessId -and -not [string]::IsNullOrWhiteSpace([string]$AgentProcessId)) { [int]$AgentProcessId } elseif ($null -ne (Get-ObjectValue $metadata "agent_process_id")) { [int](Get-ObjectValue $metadata "agent_process_id") } else { $null }
    $resolvedAgentStoppedByScript = if ($null -ne $AgentStoppedByScript) { [bool]$AgentStoppedByScript } elseif ($null -ne (Get-ObjectValue $metadata "agent_stopped_by_script")) { [bool](Get-ObjectValue $metadata "agent_stopped_by_script") } else { $false }
    $resolvedAgentStopResult = if (-not [string]::IsNullOrWhiteSpace($AgentStopResult)) { $AgentStopResult } elseif (Get-ObjectValue $metadata "agent_stop_result") { [string](Get-ObjectValue $metadata "agent_stop_result") } else { $null }
    $resolvedAgentStdoutLog = if (-not [string]::IsNullOrWhiteSpace($AgentStdoutLog)) { $AgentStdoutLog } elseif (Get-ObjectValue $metadata "agent_stdout_log") { [string](Get-ObjectValue $metadata "agent_stdout_log") } else { $null }
    $resolvedAgentStderrLog = if (-not [string]::IsNullOrWhiteSpace($AgentStderrLog)) { $AgentStderrLog } elseif (Get-ObjectValue $metadata "agent_stderr_log") { [string](Get-ObjectValue $metadata "agent_stderr_log") } else { $null }

    $result = [ordered]@{
        measurement_id = $resolvedId
        measurement_name = $resolvedName
        measurement_type = $resolvedType
        active_profile = $resolvedProfile
        dry_run = $resolvedDryRun
        status = $resolvedStatus
        failed_step = $resolvedFailedStep
        error_message = $resolvedErrorMessage
        created_at = $createdAt
        started_at = $resolvedStartedAt
        finished_at = $resolvedFinishedAt
        created_at_local = Format-HumanLocalDateTimeIfAvailable $createdAt
        started_at_local = Format-HumanLocalDateTimeIfAvailable $resolvedStartedAt
        finished_at_local = Format-HumanLocalDateTimeIfAvailable $resolvedFinishedAt
        duration_seconds = $durationSeconds
        repetitions = $resolvedRepetitions
        run_safe_tests = $resolvedRunSafeTests
        run_holdout_collection = $resolvedRunHoldoutCollection
        run_holdout_evaluation = $resolvedRunHoldoutEvaluation
        run_controlled_termination_demo = $resolvedRunControlledTerminationDemo
        run_controlled_encryption_prevention = $resolvedRunControlledEncryptionPrevention
        controlled_encryption_worker_delay_ms = $resolvedControlledEncryptionWorkerDelayMs
        primary_detection_model = "SILRAD Sysmon ML model"
        model_source = "SILRAD dataset"
        decision_source_candidate = "SILRAD_ML_MODEL"
        model_scorer = "REST"
        rest_endpoint = "http://127.0.0.1:8000/predict"
        silrad_feature_count = 36
        source_directory = [System.IO.Path]::GetFullPath($SourceDirectory)
        target_directory = if ($TargetDirectory) { $TargetDirectory } elseif (Get-ObjectValue $metadata "target_directory") {
            [string](Get-ObjectValue $metadata "target_directory")
        } else { "C:\RansomwareDefenseTest" }
        agent_started_by_script = $resolvedAgentStartedByScript
        agent_reused_existing = $resolvedAgentReusedExisting
        agent_process_id = $resolvedAgentProcessId
        agent_stopped_by_script = $resolvedAgentStoppedByScript
        agent_stop_result = $resolvedAgentStopResult
        agent_stdout_log = $resolvedAgentStdoutLog
        agent_stderr_log = $resolvedAgentStderrLog
        notes = $Notes
        scenario_run_count = $scenarioRunIds.Count
        scenario_run_ids = @($scenarioRunIds)
    }

    if ($CreateIfMissing -or -not (Test-Path -LiteralPath $metadataPath)) {
        New-Item -ItemType Directory -Force -Path $SourceDirectory | Out-Null
        $result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $metadataPath -Encoding UTF8
    }

    return [pscustomobject]$result
}

function Get-ExpectedReportNames {
    param([string]$MeasurementType, $Metadata = $null)

    Get-MeasurementReportNames -MeasurementType $MeasurementType -Metadata $Metadata | Where-Object {
        # The logger creates diagnostics only on write failures.
        $_ -ne "logger_diagnostics.json" -and
            ($_ -ne "sysmon_silrad_readiness_report.json" -or $Metadata.run_sysmon_readiness_check -ne $false)
    }
}

function Get-MeasurementReportNames {
    param([string]$MeasurementType, $Metadata)

    $type = ([string]$MeasurementType).ToLowerInvariant()
    if ($Metadata.run_holdout_evaluation -eq $true) {
        return @("file_activity_model_holdout_report.json")
    }
    if ($Metadata.run_holdout_collection -eq $true -and $Metadata.run_holdout_evaluation -ne $true) {
        return @("test_evaluation_report.json", "detection_report.json")
    }
    if ($Metadata.input_representation -like "silrad_process_events_*" -or $type -in @("időzített megfigyelés", "haladó szimuláció", "biztonságos tesztcsomag")) {
        $names = @("health_status.json", "detection_report.json", "alert_report.json", "response_report.json",
                 "logger_diagnostics.json", "silrad_ml_decision_report.json", "sysmon_event_coverage_report.json")
        if ($Metadata.run_safe_tests -or $Metadata.scenario_run_count -gt 0) { $names += "test_evaluation_report.json" }
        if ($Metadata.input_representation -notlike "silrad_process_events_*") { $names += "silrad_process_window_report.json" }
        return $names
    }
    if ($Metadata.run_controlled_encryption_prevention -or $type.Contains("controlled encryption prevention")) {
        return @("test_evaluation_report.json", "detection_report.json", "alert_report.json", "response_report.json", "logger_diagnostics.json", "silrad_ml_decision_report.json", "silrad_process_window_report.json", "sysmon_event_coverage_report.json", "sysmon_silrad_readiness_report.json", "safe_worker_silrad_feature_gap_report.json", "controlled_encryption_restore_report.json", "controlled_encryption_prevention_report.json")
    }

    if ($Metadata.run_controlled_termination_demo -or $type.Contains("controlled")) {
        return @("test_evaluation_report.json", "detection_report.json", "alert_report.json", "response_report.json", "logger_diagnostics.json", "silrad_ml_decision_report.json", "silrad_process_window_report.json", "sysmon_event_coverage_report.json", "sysmon_silrad_readiness_report.json", "safe_worker_silrad_feature_gap_report.json", "controlled_termination_report.json")
    }

    if ($type.Contains("benign baseline")) {
        return @("benign_baseline_report.json", "detection_report.json", "alert_report.json", "response_report.json", "logger_diagnostics.json", "silrad_ml_decision_report.json", "silrad_process_window_report.json", "sysmon_event_coverage_report.json", "sysmon_silrad_readiness_report.json", "safe_worker_silrad_feature_gap_report.json", "health_status.json")
    }

    if ($type.Contains("holdout")) {
        return @("file_activity_model_holdout_report.json")
    }

    if ($type.Contains("comparison") -or $type.Contains("reporting-only")) {
        return @("file_activity_model_comparison_report.json")
    }

    if ($type.Contains("metadata validation")) {
        return @()
    }

    return @("health_status.json", "test_evaluation_report.json", "detection_report.json", "alert_report.json", "response_report.json", "logger_diagnostics.json", "silrad_ml_decision_report.json", "silrad_process_window_report.json", "sysmon_event_coverage_report.json", "sysmon_silrad_readiness_report.json", "safe_worker_silrad_feature_gap_report.json")
}
