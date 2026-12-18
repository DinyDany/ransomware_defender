# Exporters deliberately use a stricter contract than the live log readers.
# An archive directory can contain copied, stale reports: location/mtime alone
# never proves that a report belongs to a measurement.
function Initialize-MeasurementExportScope {
    param([string]$SourceDirectory, [string]$RequestedMeasurementId)

    $source = (Resolve-Path -LiteralPath $SourceDirectory).Path
    $metadataPath = Join-Path $source "run_metadata.json"
    if (-not (Test-Path -LiteralPath $metadataPath -PathType Leaf)) {
        throw "Measurement export requires run_metadata.json in the selected directory."
    }
    $metadata = Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json
    $id = [string]$metadata.measurement_id
    if ([string]::IsNullOrWhiteSpace($id)) { throw "Measurement ID is missing." }
    if ($RequestedMeasurementId -and $RequestedMeasurementId -cne $id) {
        throw "Requested measurement ID does not match the selected source."
    }
    $start = ConvertTo-ExportTimestamp $metadata.started_at
    $finish = ConvertTo-ExportTimestamp $metadata.finished_at
    if ($null -eq $start -or $null -eq $finish -or $finish -lt $start) {
        throw "Export requires valid measurement start and finish timestamps."
    }
    $script:measurementExportScope = @{
        source = $source; id = $id; start = $start; finish = $finish
        profile = [string]$metadata.active_profile
        mode = $metadata.mode
        holdoutHash = $metadata.holdout_sha256
        modelHash = $metadata.model_sha256
        scenarioIds = @($metadata.scenario_run_ids)
        files = [ordered]@{}; cache = @{}; bytes = @{}
    }
    $null = Read-MeasurementExportReport $metadataPath
    return $metadata
}

function ConvertTo-ExportTimestamp {
    param($Value)
    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) { return $null }
    # PowerShell 7.5 deserializes ISO timestamps as DateTime. A string cast
    # loses Kind/offset and fractional seconds, shifting UTC on Hungarian hosts.
    if ($Value -is [DateTimeOffset]) { return $Value.ToUniversalTime() }
    if ($Value -is [DateTime]) { return [DateTimeOffset]::new($Value).ToUniversalTime() }
    try { return [DateTimeOffset]::Parse([string]$Value, [cultureinfo]::InvariantCulture).ToUniversalTime() }
    catch { return $null }
}

function Test-ExportObjectScope {
    param($Object)
    if ($null -eq $Object -or $Object -is [string] -or $Object -is [ValueType]) { return $true }
    if ($Object -is [System.Collections.IEnumerable] -and $Object -isnot [System.Collections.IDictionary]) {
        foreach ($entry in $Object) { if (-not (Test-ExportObjectScope $entry)) { return $false } }
        return $true
    }
    foreach ($property in $Object.PSObject.Properties) {
        $key = $property.Name
        $value = $property.Value
        if ($key -in @("measurement_id", "measurementId") -and $value -and [string]$value -cne $script:measurementExportScope.id) {
            $script:measurementExportViolation = "Foreign measurement ID"; return $false
        }
        if ($key -eq "active_profile" -and $value -and $script:measurementExportScope.profile -and [string]$value -cne $script:measurementExportScope.profile) {
            $script:measurementExportViolation = "Different active profile"; return $false
        }
        if ($key -in @("timestamp", "event_time", "started_at", "finished_at", "first_event_at", "last_event_at",
            "window_start", "window_end", "first_seen_at", "last_seen_at", "first_early_block_at",
            "first_aggregate_block_at", "first_enforced_block_at", "first_decision_at", "first_response_at", "first_block_at") -and $value) {
            $time = ConvertTo-ExportTimestamp $value
            if ($null -eq $time -or $time -lt $script:measurementExportScope.start -or $time -gt $script:measurementExportScope.finish) {
                $script:measurementExportViolation = "Event timestamp outside measurement: $key ($value)"; return $false
            }
        }
        if ($key -in @("run_id", "scenario_run_id", "scenario_run_ids") -and $value -and $script:measurementExportScope.scenarioIds.Count -gt 0) {
            foreach ($runId in @($value)) { if ($runId -cnotin $script:measurementExportScope.scenarioIds) {
                $script:measurementExportViolation = "Unlisted scenario run ID"; return $false
            } }
        }
        if (-not (Test-ExportObjectScope $value)) { return $false }
    }
    return $true
}

function Read-MeasurementExportReport {
    param([string]$Path)
    $scope = $script:measurementExportScope
    if (-not $scope) { throw "Export scope has not been initialized." }
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    # No global fallbacks, including ML training/evaluation results.
    if (-not $fullPath.StartsWith($scope.source.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { return $null }
    if ($scope.cache.ContainsKey($fullPath)) { return $scope.cache[$fullPath] }
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) { return $null }
    $relative = [System.IO.Path]::GetRelativePath($scope.source, $fullPath)
    if ([System.IO.Path]::GetDirectoryName($relative) -and [System.IO.Path]::GetDirectoryName($relative) -ne "simulator_runs") { return $null }
    $scope.cache[$fullPath] = $null
    $reason = $null
    $report = $null
    try {
        # Reject links rather than following them out of the selected source.
        $item = Get-Item -LiteralPath $fullPath
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { throw "Linked source file" }
        $item = $item.Directory
        while ($item) {
            if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { throw "Linked source file" }
            if ($item.FullName -eq $scope.source) { break }
            $item = $item.Parent
        }
        $raw = [System.IO.File]::ReadAllBytes($fullPath)
        $report = [System.Text.Encoding]::UTF8.GetString($raw).TrimStart([char]0xFEFF) | ConvertFrom-Json
        $hasId = [string]$report.measurement_id -ceq $scope.id
        $isMetadata = $relative -eq "run_metadata.json"
        if ($scope.mode -eq "holdout_evaluation" -and -not $isMetadata -and $relative -ne "file_activity_model_holdout_report.json") {
            $reason = "Live reports are outside the saved holdout evaluation"
        }
        if ($relative -in @("advanced_ransomware_like_report.json", "controlled_encryption_prevention_report.json")) {
            $tests = Read-MeasurementExportReport (Join-Path $scope.source "test_evaluation_report.json")
            $scenario = @($tests.scenario_results | Where-Object { $_.run_id -ceq $report.run_id })
            if ($tests -and ($scenario.Count -ne 1 -or ($scenario[0].worker_process_id -gt 0 -and
                    $scenario[0].worker_process_id -ne $report.worker_process_id))) {
                $reason = "No matching scenario and worker in the test report"
            }
        }
        $timeBoundSnapshot = $relative -in @("health_status.json", "sysmon_silrad_readiness_report.json", "file_activity_model_comparison_report.json", "logger_diagnostics.json", "measurement_shutdown.json")
        if (-not (Test-ExportObjectScope $report)) { $reason = $script:measurementExportViolation }
        if ($scope.mode -eq "holdout_evaluation" -and $relative -eq "file_activity_model_holdout_report.json" -and
            ($scope.holdoutHash -notmatch '^[a-f0-9]{64}$' -or $scope.modelHash -notmatch '^[a-f0-9]{64}$' -or
             $report.holdout_sha256 -cne $scope.holdoutHash -or $report.model_sha256 -cne $scope.modelHash -or $report.rows -lt 1)) {
            $reason = "Missing rows or mismatched holdout/model hashes"
        }
        $hasTime = $false
        foreach ($key in @("generated_at", "timestamp", "started_at", "finished_at", "created_at", "checked_at")) {
            if ($isMetadata -and $key -eq "created_at") { continue }
            if ($report.PSObject.Properties.Name -contains $key -and $report.$key) {
                $time = ConvertTo-ExportTimestamp $report.$key
                if ($null -eq $time -or $time -lt $scope.start -or $time -gt $scope.finish) {
                    # A summary explicitly bound to this measurement can be
                    # generated later; its event times are still checked above.
                    if ($key -ne "generated_at" -or -not $hasId -or $time -lt $scope.start -or $timeBoundSnapshot) { $reason = "Report timestamp outside measurement" }
                } else { $hasTime = $true }
            }
        }
        # Only these runtime snapshots support time-based attribution without an
        # explicit ID. Unbound model metrics and generic copied reports do not.
        $listedScenario = $relative.StartsWith("simulator_runs" + [System.IO.Path]::DirectorySeparatorChar) -and $report.run_id -and $report.run_id -cin $scope.scenarioIds
        if ($relative -eq "controlled_encryption_restore_report.json") {
            # Older restore records only identify the scenario. Require its in-scope summary and check time.
            if (-not $report.checked_at -or -not $report.run_id -or $report.run_id -cnotin $scope.scenarioIds -or
                $report.run_id -notmatch '^[a-zA-Z0-9_-]+$') {
                $reason = "Missing restore time or unlisted scenario"
            } elseif (-not $hasId) {
                $scenario = Read-MeasurementExportReport (Join-Path $scope.source "simulator_runs/$($report.run_id).json")
                $listedScenario = $scenario.measurement_id -ceq $scope.id -and $scenario.run_id -ceq $report.run_id
            }
        }
        if (-not $isMetadata -and -not $hasId -and -not ($hasTime -and ($timeBoundSnapshot -or $listedScenario))) { $reason = "No verifiable measurement binding" }
        if (-not $reason) {
            $sha = [System.Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($sha.ComputeHash($raw)).Replace("-", "").ToLowerInvariant() } finally { $sha.Dispose() }
            $scope.files[$relative] = [ordered]@{ status = "included"; sha256 = $hash; binding = $(if ($hasId) { "measurement_id" } elseif ($listedScenario) { "scenario_run_id" } else { "measurement_time_window" }) }
            $scope.cache[$fullPath] = $report
            $scope.bytes[$fullPath] = $raw
            return $report
        }
    } catch { $reason = "Unreadable or invalid JSON report" }
    $scope.files[$relative] = [ordered]@{ status = "excluded"; reason = $reason }
    return $null
}

function Write-MeasurementExportManifest {
    param([string]$Path)
    $scope = $script:measurementExportScope
    [ordered]@{
        schema_version = 1; measurement_id = $scope.id; source_directory = $scope.source
        started_at = $scope.start.ToString("o"); finished_at = $scope.finish.ToString("o")
        generated_at = [DateTimeOffset]::UtcNow.ToString("o")
        policy = "Selected source only; explicit measurement/scenario ID or approved runtime snapshot within measurement time window; no global fallbacks or filesystem-time inference."
        files = $scope.files
        data_quality = $scope.quality
    } | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $Path -Encoding UTF8
}

function Get-MeasurementExportQuality {
    param($Metadata, $TestReport)
    $scope = $script:measurementExportScope
    if ($scope.mode -eq "holdout_evaluation") {
        $report = Read-MeasurementExportReport (Join-Path $scope.source "file_activity_model_holdout_report.json")
        $scope.quality = if ($report -and $Metadata.status -eq "completed") {
            [pscustomobject]@{ status = "complete"; reasons = @() }
        } else {
            [pscustomobject]@{ status = "incomplete"; reasons = @("A mentett adatok értékelése nem igazolható.") }
        }
        return $scope.quality
    }
    $shutdown = Read-MeasurementExportReport (Join-Path $scope.source "measurement_shutdown.json")
    $diagnostics = Read-MeasurementExportReport (Join-Path $scope.source "logger_diagnostics.json")
    $quality = if ($Metadata.data_quality) { [string]$Metadata.data_quality } elseif ($shutdown.data_quality) { [string]$shutdown.data_quality } else { "unknown" }
    if ($quality -eq "complete" -and -not $shutdown) { $quality = "unknown" }
    $reasons = [System.Collections.Generic.List[string]]::new()
    if ($Metadata.active_profile -eq "DemoSafe" -or $Metadata.dry_run -eq $true) {
        $response = Read-MeasurementExportReport (Join-Path $scope.source "response_report.json")
        $termination = Read-MeasurementExportReport (Join-Path $scope.source "controlled_termination_report.json")
        if ($response.successful_test_terminations -gt 0 -or $response.real_actions -gt 0 -or
            $termination.controlled_termination_successful -eq $true -or $termination.controlled_termination_attempted -eq $true) {
            $quality = "incomplete"
            $reasons.Add("A naplózott beavatkozás ellentmond a megfigyelő profilnak. Ellenőrizd a mérés forrását.")
        }
    }
    if ($diagnostics -and $diagnostics.logging_write_failures -gt 0) {
        $quality = "incomplete"
        $reasons.Add("Naplóírási hibák: $($diagnostics.logging_write_failures).")
    }
    if ($shutdown -and (-not $shutdown.drain_completed -or $shutdown.collection_health.data_loss_or_processing_failure)) {
        $quality = "incomplete"
        foreach ($failure in @($shutdown.collection_health.failures)) { $reasons.Add([string]$failure) }
        if (-not $shutdown.drain_completed) { $reasons.Add("A feldolgozási sorok kiürítése nem igazolt.") }
    }
    $expected = if ($null -ne $Metadata.scenario_run_ids) { @($Metadata.scenario_run_ids).Count } elseif ($Metadata.scenario_run_count) { [int]$Metadata.scenario_run_count } else { 0 }
    if ($expected -gt 0 -and (-not $TestReport -or $TestReport.total_scenarios -ne $expected)) {
        $quality = "incomplete"
        $actual = if ($TestReport) { $TestReport.total_scenarios } else { "hiányzó összesítő" }
        $reasons.Add("Forgatókönyvek: $actual értékelt / $expected futtatott.")
    }
    if ($quality -eq "unknown") { $reasons.Add("Ehhez a méréshez nincs teljes adatgyűjtést és sorürítést igazoló lezárási jegyzék.") }
    $result = [pscustomobject]@{ status = $quality; reasons = @($reasons) }
    $scope.quality = $result
    return $result
}
