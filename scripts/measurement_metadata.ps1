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

function Set-TestReportMeasurementScope {
    param(
        $TestReport,
        $RunMetadata,
        [string]$MeasurementId,
        $StartedAt,
        $FinishedAt
    )

    if (-not $TestReport -or -not $TestReport.scenario_results) {
        return $TestReport
    }

    $metadataRunIds = @()
    if ($RunMetadata -and $RunMetadata.scenario_run_ids) {
        $metadataRunIds = @($RunMetadata.scenario_run_ids | ForEach-Object { [string]$_ })
    }

    $scopedResults = @($TestReport.scenario_results | Where-Object {
        ($_.run_id -and ($metadataRunIds -contains [string]$_.run_id)) -or
            (Test-BelongsToMeasurementScope `
                -Object $_ `
                -MeasurementId $MeasurementId `
                -StartedAt $StartedAt `
                -FinishedAt $FinishedAt `
                -TimestampProperties @("started_at", "timestamp", "finished_at"))
    })

    $TestReport.PSObject.Properties["scenario_results"].Value = $scopedResults
    if ($TestReport.PSObject.Properties.Name -contains "total_scenarios") {
        $TestReport.PSObject.Properties["total_scenarios"].Value = $scopedResults.Count
    }
    if ($TestReport.PSObject.Properties.Name -contains "passed_scenarios") {
        $TestReport.PSObject.Properties["passed_scenarios"].Value = @($scopedResults | Where-Object { $_.test_passed -eq $true }).Count
    }
    if ($TestReport.PSObject.Properties.Name -contains "failed_scenarios") {
        $TestReport.PSObject.Properties["failed_scenarios"].Value = @($scopedResults | Where-Object { $_.test_passed -ne $true }).Count
    }

    return $TestReport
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
        $AgentStartedByScript = $null,
        $AgentReusedExisting = $null,
        $AgentProcessId = $null,
        $AgentStoppedByScript = $null,
        [string]$AgentStopResult = $null,
        [string]$AgentStdoutLog = $null,
        [string]$AgentStderrLog = $null,
        [string]$TargetDirectory = "C:\RansomwareDefenseTest",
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

    $scenarioRunIds = @(Get-ScenarioRunIds -SourceDirectory $SourceDirectory -MeasurementId $resolvedId -StartedAt $resolvedStartedAt -FinishedAt $resolvedFinishedAt)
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
        source_directory = [System.IO.Path]::GetFullPath($SourceDirectory)
        target_directory = $TargetDirectory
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
    param([string]$MeasurementType)

    $type = ([string]$MeasurementType).ToLowerInvariant()
    if ($type.Contains("controlled")) {
        return @("test_evaluation_report.json", "detection_report.json", "alert_report.json", "response_report.json", "controlled_termination_report.json")
    }

    if ($type.Contains("benign baseline")) {
        return @("benign_baseline_report.json", "detection_report.json", "alert_report.json", "response_report.json", "health_status.json")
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

    return @("health_status.json", "test_evaluation_report.json", "detection_report.json", "alert_report.json", "response_report.json")
}
