<#
.SYNOPSIS
Runs an end-to-end RansomwareDefense measurement campaign.

.DESCRIPTION
Initializes measurement metadata, runs selected safe scenarios, exports reports, dashboard and thesis package.

.PARAMETER MeasurementName
Human-readable measurement name.

.PARAMETER MeasurementType
Measurement category, for example "Safe scenario validation", "ML holdout validation", or "Controlled termination demo".

.PARAMETER Profile
Expected active profile. Default: DemoSafe.

.PARAMETER Repetitions
Number of repetitions for supported scenario collections.

.PARAMETER RunSafeTests
Runs the safe simulator scenario set.
The safe set includes controlled-real-encryption, which uses real AES encryption only on simulator-created files under C:\RansomwareDefenseTest. Restore is available through controlled-real-encryption-restore and the safety marker is mandatory.

.PARAMETER RunHoldoutCollection
Runs file activity holdout data collection.

.PARAMETER RunHoldoutEvaluation
Runs holdout evaluation after collection.

.PARAMETER RunControlledTerminationDemo
Runs the ControlledTerminationDemo SafeWorker-only demonstration.

.PARAMETER RunControlledEncryptionPrevention
Runs the ControlledEncryptionDemo SafeWorker-only prevention measurement for controlled-real-encryption.

.PARAMETER StartAgent
Starts the Agent automatically if it is not already running.

.PARAMETER AgentReadyTimeoutSeconds
Maximum seconds to wait for a runner-started Agent to become ready.

.PARAMETER OpenDashboard
Opens logs\dashboard.html after export.

.PARAMETER CleanLogs
Removes current measurement log files before the run.

.EXAMPLE
.\scripts\run_measurement.ps1 -MeasurementName "DemoSafe measurement runner validation" -MeasurementType "Measurement runner validation" -RunSafeTests $true

.EXAMPLE
.\scripts\run_measurement.ps1 -MeasurementName "DemoSafe ML holdout validation" -MeasurementType "ML holdout validation" -RunHoldoutCollection $true -RunHoldoutEvaluation $true -Repetitions 5

.EXAMPLE
.\scripts\run_measurement.ps1 -MeasurementName "Controlled SafeWorker termination demo" -MeasurementType "Controlled termination demo" -Profile ControlledTerminationDemo -RunControlledTerminationDemo $true

.EXAMPLE
.\scripts\run_measurement.ps1 -MeasurementName "Controlled real encryption prevention" -MeasurementType "Controlled encryption prevention" -Profile ControlledEncryptionDemo -RunControlledEncryptionPrevention $true
#>
param(
    [string]$MeasurementName,
    [string]$MeasurementType,
    [string]$Profile = "DemoSafe",
    [int]$Repetitions = 1,
    [bool]$RunSafeTests = $true,
    [bool]$RunHoldoutCollection = $false,
    [bool]$RunHoldoutEvaluation = $false,
    [bool]$RunControlledTerminationDemo = $false,
    [bool]$RunControlledEncryptionPrevention = $false,
    [bool]$StartAgent = $false,
    [int]$AgentReadyTimeoutSeconds = 60,
    [bool]$OpenDashboard = $true,
    [bool]$CleanLogs = $false
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
$targetDirectory = "C:\RansomwareDefenseTest"
$agentProject = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj"
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$appsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"
$metadataPath = Join-Path $logsDirectory "run_metadata.json"
$dashboardPath = Join-Path $logsDirectory "dashboard.html"
$startedAgent = $null
$measurementStartedAt = (Get-Date).ToUniversalTime().ToString("o")
$measurementFinishedAt = $null
$measurementFinalStatus = "running"
$agentStartedByScript = $false
$agentReusedExisting = $false
$agentProcessId = $null
$agentStoppedByScript = $false
$agentStopResult = "not_started"
$agentStdoutLog = $null
$agentStderrLog = $null

. (Join-Path $PSScriptRoot "report_formatting.ps1")
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")

function Read-JsonFile {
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

function Get-AgentDetectionMethod {
    param([string]$ProcessName, [string]$CommandLine)

    if ([string]::Equals($ProcessName, "RansomwareDefense.Agent", [StringComparison]::OrdinalIgnoreCase)) {
        return "process_name"
    }

    if ([string]::Equals($ProcessName, "dotnet", [StringComparison]::OrdinalIgnoreCase) -and
        $CommandLine -like "*RansomwareDefense.Agent*") {
        return "dotnet_command_line"
    }

    if ($CommandLine -like "*agent-csharp\RansomwareDefense.Agent*") {
        return "agent_path_command_line"
    }

    if ($CommandLine -like "*RansomwareDefense.Agent.csproj*") {
        return "agent_csproj_command_line"
    }

    return $null
}

function Get-AgentProcessDetections {
    try {
        $detections = @()
        foreach ($process in @(Get-CimInstance Win32_Process -ErrorAction Stop)) {
            $rawProcessName = [string]$process.Name
            $processName = if ($rawProcessName.EndsWith(".exe", [StringComparison]::OrdinalIgnoreCase)) {
                [System.IO.Path]::GetFileNameWithoutExtension($rawProcessName)
            } else {
                $rawProcessName
            }
            $commandLine = if ($null -ne $process.CommandLine) { [string]$process.CommandLine } else { "" }
            $method = Get-AgentDetectionMethod -ProcessName $processName -CommandLine $commandLine
            if ($method) {
                $detections += [pscustomobject]@{
                    ProcessId = [int]$process.ProcessId
                    ProcessName = $processName
                    CommandLine = $commandLine
                    DetectionMethod = $method
                }
            }
        }

        return @($detections | Sort-Object ProcessId)
    } catch {
        Write-Warning "Agent process detection failed: $_"
        return @()
    }
}

function Test-AgentHealth {
    try {
        $response = Invoke-RestMethod -Uri "http://127.0.0.1:5000/health" -Method Get -TimeoutSec 2 -ErrorAction Stop
        return $null -ne $response
    } catch {
        return $false
    }
}

function Test-AgentReadyFromStdout {
    param([string]$Path)

    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) {
        return $false
    }

    try {
        $content = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop
        return $content.Contains("Application started", [StringComparison]::OrdinalIgnoreCase) -or
            $content.Contains("health_status=healthy", [StringComparison]::OrdinalIgnoreCase) -or
            $content.Contains("Health status healthy", [StringComparison]::OrdinalIgnoreCase)
    } catch {
        return $false
    }
}

function Write-AgentReadinessDiagnostics {
    param(
        [System.Diagnostics.Process]$Process,
        [string]$StdoutPath,
        [string]$StderrPath
    )

    $stillRunning = $false
    if ($null -ne $Process) {
        $stillRunning = $null -ne (Get-Process -Id $Process.Id -ErrorAction SilentlyContinue)
    }

    $healthPath = Join-Path $logsDirectory "health_status.json"
    Write-Warning "Agent readiness timeout diagnostics:"
    Write-Warning "  agent PID: $(if ($Process) { $Process.Id } else { 'unknown' })"
    Write-Warning "  process still running: $stillRunning"
    Write-Warning "  stdout log path: $StdoutPath"
    Write-Warning "  stderr log path: $StderrPath"
    Write-Warning "  health_status.json exists: $(Test-Path -LiteralPath $healthPath)"

    Write-Warning "  last 30 stdout lines:"
    if (-not [string]::IsNullOrWhiteSpace($StdoutPath) -and (Test-Path -LiteralPath $StdoutPath)) {
        foreach ($line in @(Get-Content -LiteralPath $StdoutPath -Tail 30 -ErrorAction SilentlyContinue)) {
            Write-Warning "    $line"
        }
    } else {
        Write-Warning "    <stdout log not found>"
    }

    Write-Warning "  last 30 stderr lines:"
    if (-not [string]::IsNullOrWhiteSpace($StderrPath) -and (Test-Path -LiteralPath $StderrPath)) {
        foreach ($line in @(Get-Content -LiteralPath $StderrPath -Tail 30 -ErrorAction SilentlyContinue)) {
            Write-Warning "    $line"
        }
    } else {
        Write-Warning "    <stderr log not found>"
    }
}

function Start-MeasurementAgent {
    $script:agentStdoutLog = Join-Path $logsDirectory "measurement_agent_stdout.log"
    $script:agentStderrLog = Join-Path $logsDirectory "measurement_agent_stderr.log"

    Write-Host "Starting RansomwareDefense.Agent..."
    $process = Start-Process -FilePath "dotnet" `
        -ArgumentList "run --project `"$agentProject`"" `
        -WindowStyle Hidden `
        -RedirectStandardOutput $script:agentStdoutLog `
        -RedirectStandardError $script:agentStderrLog `
        -PassThru

    Write-Host "Agent started with PID: $($process.Id)"
    Write-Host "Agent stdout: $script:agentStdoutLog"
    Write-Host "Agent stderr: $script:agentStderrLog"
    $script:agentStartedByScript = $true
    $script:agentReusedExisting = $false
    $script:agentProcessId = $process.Id
    $script:startedAgent = $process
    $script:agentStopResult = "running"

    for ($second = 0; $second -lt $AgentReadyTimeoutSeconds; $second++) {
        $stillRunning = $null -ne (Get-Process -Id $process.Id -ErrorAction SilentlyContinue)
        if ($stillRunning -and ((Test-AgentHealth) -or (Test-AgentReadyFromStdout -Path $script:agentStdoutLog))) {
            return $process
        }

        Start-Sleep -Seconds 1
    }

    Write-AgentReadinessDiagnostics -Process $process -StdoutPath $script:agentStdoutLog -StderrPath $script:agentStderrLog
    throw "Agent did not become ready within $AgentReadyTimeoutSeconds seconds."
}

function Stop-StartedMeasurementAgent {
    if (-not $script:agentStartedByScript) {
        if ($script:agentReusedExisting) {
            Write-Host "Existing agent was reused; leaving it running."
            $script:agentStoppedByScript = $false
            $script:agentStopResult = "reused_existing_left_running"
        }
        return
    }

    try {
        $processId = if ($null -ne $script:startedAgent) {
            $script:startedAgent.Id
        } elseif ($null -ne $script:agentProcessId) {
            [int]$script:agentProcessId
        } else {
            $null
        }

        if ($null -eq $processId -or $processId -le 0) {
            $script:agentStoppedByScript = $false
            $script:agentStopResult = "failed_to_stop"
            return
        }

        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if (-not $process) {
            $script:agentStoppedByScript = $true
            $script:agentStopResult = "not_running"
            return
        }

        Write-Host "Stopping Agent process started by measurement runner (PID $($process.Id))..."
        if ($process.MainWindowHandle -ne 0) {
            [void]$process.CloseMainWindow()
            if ($process.WaitForExit(5000)) {
                $script:agentStoppedByScript = $true
                $script:agentStopResult = "stopped_gracefully"
                return
            }
        }

        Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if (-not $process) {
            $script:agentStoppedByScript = $true
            $script:agentStopResult = "stopped_gracefully"
            return
        }

        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        $script:agentStoppedByScript = $null -eq $process
        $script:agentStopResult = if ($script:agentStoppedByScript) { "killed" } else { "failed_to_stop" }
    } catch {
        $script:agentStoppedByScript = $false
        $script:agentStopResult = "failed_to_stop"
        Write-Warning "Failed to stop measurement-started Agent: $($_.Exception.Message)"
    }
}

function Clear-MeasurementLogs {
    $relativeFiles = @(
        "events.jsonl",
        "alerts.jsonl",
        "response_actions.jsonl",
        "detection_report.json",
        "alert_report.json",
        "response_report.json",
        "test_evaluation_report.json",
        "benign_baseline_report.json",
        "file_activity_model_comparison_report.json",
        "file_activity_model_holdout_report.json",
        "controlled_encryption_restore_report.json",
        "controlled_encryption_prevention_report.json",
        "controlled_encryption_worker_state.json",
        "controlled_termination_report.json",
        "dashboard.html",
        "current_measurement_context.json",
        "controlled_worker_state.json",
        "run_metadata.json",
        "measurement_agent_stdout.log",
        "measurement_agent_stderr.log"
    )

    Write-Host "CleanLogs requested. The following measurement files under logs will be removed if present:"
    foreach ($relative in $relativeFiles) {
        Write-Host "  logs\$relative"
    }
    Write-Host "  logs\simulator_runs\*.json"
    Write-Host "  logs\encryption_test\*.json"

    foreach ($relative in $relativeFiles) {
        $path = Join-Path $logsDirectory $relative
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Force
        }
    }

    $simulatorRunsDirectory = Join-Path $logsDirectory "simulator_runs"
    if (Test-Path -LiteralPath $simulatorRunsDirectory) {
        Get-ChildItem -LiteralPath $simulatorRunsDirectory -Filter "*.json" -File |
            Remove-Item -Force
    }

    $encryptionTestDirectory = Join-Path $logsDirectory "encryption_test"
    if (Test-Path -LiteralPath $encryptionTestDirectory) {
        Get-ChildItem -LiteralPath $encryptionTestDirectory -Filter "*.json" -File |
            Remove-Item -Force
    }
}

function Save-MeasurementMetadata {
    param(
        [string]$Status,
        [string]$FailedStep = $null,
        [string]$ErrorMessage = $null,
        [string]$FinishedAt = $null
    )

    return Get-MeasurementMetadata `
        -SourceDirectory $logsDirectory `
        -LogsDirectory $logsDirectory `
        -MeasurementName $MeasurementName `
        -MeasurementType $MeasurementType `
        -MeasurementId $measurementId `
        -ActiveProfile $activeProfile `
        -DryRun $dryRun `
        -Status $Status `
        -FailedStep $FailedStep `
        -ErrorMessage $ErrorMessage `
        -StartedAt $measurementStartedAt `
        -FinishedAt $FinishedAt `
        -Repetitions $Repetitions `
        -RunSafeTests $RunSafeTests `
        -RunHoldoutCollection $RunHoldoutCollection `
        -RunHoldoutEvaluation $RunHoldoutEvaluation `
        -RunControlledTerminationDemo $RunControlledTerminationDemo `
        -RunControlledEncryptionPrevention $RunControlledEncryptionPrevention `
        -AgentStartedByScript $agentStartedByScript `
        -AgentReusedExisting $agentReusedExisting `
        -AgentProcessId $agentProcessId `
        -AgentStoppedByScript $agentStoppedByScript `
        -AgentStopResult $agentStopResult `
        -AgentStdoutLog $agentStdoutLog `
        -AgentStderrLog $agentStderrLog `
        -Notes "Created by run_measurement.ps1." `
        -CreateIfMissing
}

function Invoke-Step {
    param(
        [string]$Name,
        [scriptblock]$Action
    )

    Write-Host ""
    Write-Host "== $Name =="
    try {
        & $Action
    } catch {
        $message = $_.Exception.Message
        Save-MeasurementMetadata -Status "failed" -FailedStep $Name -ErrorMessage $message -FinishedAt ((Get-Date).ToUniversalTime().ToString("o")) | Out-Null
        throw "Measurement step failed: $Name. $message"
    }
}

function Test-ReportExists {
    param([string]$RelativePath)

    $path = Join-Path $repoRoot $RelativePath
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Expected output was not created: $RelativePath"
    }
}

function Get-SummaryValue {
    param($Object, [string]$Name, $DefaultValue = 0)

    if ($Object -and $Object.PSObject.Properties.Name -contains $Name -and $null -ne $Object.$Name) {
        return $Object.$Name
    }

    return $DefaultValue
}

function Convert-ToDateTimeOffsetOrNull {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    try {
        return [DateTimeOffset]::Parse([string]$Value, [System.Globalization.CultureInfo]::InvariantCulture)
    } catch {
        return $null
    }
}

function Get-JsonLines {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return @()
    }

    $items = @()
    foreach ($line in Get-Content -LiteralPath $Path) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }

        try {
            $items += ($line | ConvertFrom-Json)
        } catch {
        }
    }

    return @($items)
}

function New-ControlledEncryptionPreventionReport {
    $statePath = Join-Path $logsDirectory "controlled_encryption_worker_state.json"
    $restorePath = Join-Path $logsDirectory "controlled_encryption_restore_report.json"
    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    $actionsPath = Join-Path $logsDirectory "response_actions.jsonl"
    $reportPath = Join-Path $logsDirectory "controlled_encryption_prevention_report.json"

    $state = Read-JsonFile $statePath
    $restore = Read-JsonFile $restorePath
    $events = Get-JsonLines $eventsPath
    $actions = Get-JsonLines $actionsPath
    $runId = if ($state -and $state.PSObject.Properties.Name -contains "run_id") { [string]$state.run_id } else { $null }

    $keyMetadata = $null
    $keyMetadataPath = $null
    $keyCandidates = @(Get-ChildItem -LiteralPath (Join-Path $logsDirectory "encryption_test") -Filter "*_key_metadata.json" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending)
    if ($keyCandidates.Count -gt 0) {
        if (-not [string]::IsNullOrWhiteSpace($runId)) {
            $matching = $keyCandidates | Where-Object { $_.Name -like "$runId*" } | Select-Object -First 1
            if ($matching) {
                $keyMetadataPath = $matching.FullName
            }
        }
        if ([string]::IsNullOrWhiteSpace($keyMetadataPath)) {
            $keyMetadataPath = $keyCandidates[0].FullName
        }
        $keyMetadata = Read-JsonFile $keyMetadataPath
        if ($keyMetadata -and $keyMetadata.run_id) {
            $runId = [string]$keyMetadata.run_id
        }
    }

    $encryptedFiles = if ($keyMetadata -and $keyMetadata.encrypted_files) { @($keyMetadata.encrypted_files) } else { @() }
    $encryptionStartedAt = if ($state -and $state.started_at) { Convert-ToDateTimeOffsetOrNull $state.started_at } else { $null }
    $firstFileEncryptedAt = $encryptedFiles |
        ForEach-Object { Convert-ToDateTimeOffsetOrNull $_.encrypted_at } |
        Where-Object { $null -ne $_ } |
        Sort-Object |
        Select-Object -First 1

    $decisionEvents = @($events | Where-Object {
        $_.eventType -eq "response_decision" -and
        $_.payload -and
        $_.payload.source -like "*FILE_ACTIVITY*" -and
        ($_.payload.decision -eq "warn" -or $_.payload.decision -eq "block")
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $firstWarn = $decisionEvents | Where-Object { $_.payload.decision -eq "warn" } | Select-Object -First 1
    $firstBlock = $decisionEvents | Where-Object { $_.payload.decision -eq "block" } | Select-Object -First 1
    $firstDetection = @($firstWarn, $firstBlock) |
        Where-Object { $null -ne $_ } |
        Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp } |
        Select-Object -First 1
    $firstDetectionAt = if ($firstDetection) { Convert-ToDateTimeOffsetOrNull $firstDetection.timestamp } else { $null }
    $firstWarnAt = if ($firstWarn) { Convert-ToDateTimeOffsetOrNull $firstWarn.timestamp } else { $null }
    $firstBlockAt = if ($firstBlock) { Convert-ToDateTimeOffsetOrNull $firstBlock.timestamp } else { $null }

    $workerProcessId = if ($state -and $state.worker_process_id) { [int]$state.worker_process_id } else { $null }
    $workerActions = @($actions | Where-Object {
        ($null -ne $workerProcessId -and $_.target_process_id -eq $workerProcessId) -or
        $_.target_process_name -eq "RansomwareDefense.SafeWorker"
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $responseAction = $workerActions | Select-Object -First 1
    $responseActionAt = if ($responseAction) { Convert-ToDateTimeOffsetOrNull $responseAction.timestamp } else { $null }
    $successfulAction = $workerActions | Where-Object { $_.real_action_result -eq "controlled_test_process_terminated" } | Select-Object -First 1
    $workerTerminatedAt = if ($successfulAction) { Convert-ToDateTimeOffsetOrNull $successfulAction.timestamp } else { $null }

    $filesBeforeDetection = if ($firstDetectionAt) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $firstDetectionAt
        }).Count
    } else {
        $encryptedFiles.Count
    }
    $filesBeforeTermination = if ($workerTerminatedAt) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $workerTerminatedAt
        }).Count
    } else {
        $encryptedFiles.Count
    }

    $filesPlanned = 100
    $restoreSuccessful = if ($restore -and $null -ne $restore.restore_successful) { [bool]$restore.restore_successful } else { $false }
    $controlledTerminationAttempted = @($workerActions | Where-Object { $_.attempted_real_action -eq $true }).Count -gt 0
    $controlledTerminationSuccessful = $null -ne $successfulAction
    $preventionSuccessful = $encryptedFiles.Count -gt 0 -and
        $decisionEvents.Count -gt 0 -and
        $controlledTerminationSuccessful -and
        $filesBeforeTermination -lt $filesPlanned -and
        $restoreSuccessful

    $detectionLatencyMs = if ($encryptionStartedAt -and $firstDetectionAt) {
        [int64]($firstDetectionAt - $encryptionStartedAt).TotalMilliseconds
    } else {
        $null
    }
    $responseLatencyMs = if ($firstBlockAt -and $responseActionAt) {
        [int64]($responseActionAt - $firstBlockAt).TotalMilliseconds
    } elseif ($firstDetectionAt -and $responseActionAt) {
        [int64]($responseActionAt - $firstDetectionAt).TotalMilliseconds
    } else {
        $null
    }

    $report = [ordered]@{
        measurement_id = $measurementId
        scenario = "controlled-real-encryption"
        run_id = $runId
        worker_process_id = $workerProcessId
        controlled_termination_attempted = $controlledTerminationAttempted
        controlled_termination_successful = $controlledTerminationSuccessful
        encryption_started_at = if ($encryptionStartedAt) { $encryptionStartedAt.ToUniversalTime().ToString("o") } else { $null }
        first_file_encrypted_at = if ($firstFileEncryptedAt) { $firstFileEncryptedAt.ToUniversalTime().ToString("o") } else { $null }
        first_warn_at = if ($firstWarnAt) { $firstWarnAt.ToUniversalTime().ToString("o") } else { $null }
        first_block_at = if ($firstBlockAt) { $firstBlockAt.ToUniversalTime().ToString("o") } else { $null }
        response_action_at = if ($responseActionAt) { $responseActionAt.ToUniversalTime().ToString("o") } else { $null }
        worker_terminated_at = if ($workerTerminatedAt) { $workerTerminatedAt.ToUniversalTime().ToString("o") } else { $null }
        files_planned = $filesPlanned
        files_encrypted_before_detection = $filesBeforeDetection
        files_encrypted_before_termination = $filesBeforeTermination
        files_restored = if ($restore -and $null -ne $restore.restored_files) { [int]$restore.restored_files } else { 0 }
        prevention_successful = $preventionSuccessful
        detection_latency_ms = $detectionLatencyMs
        response_latency_ms = $responseLatencyMs
        restore_successful = $restoreSuccessful
        key_metadata_path = $keyMetadataPath
        safety_checks = [ordered]@{
            worker_state_exists = Test-Path -LiteralPath $statePath
            allowed_for_controlled_termination = if ($state -and $null -ne $state.allowed_for_controlled_termination) { [bool]$state.allowed_for_controlled_termination } else { $false }
            target_directory = if ($state -and $state.target_directory) { [string]$state.target_directory } else { $null }
            target_directory_allowed = if ($state -and $state.target_directory) { [string]::Equals([string]$state.target_directory, $targetDirectory, [StringComparison]::OrdinalIgnoreCase) } else { $false }
            safety_marker_verified = if ($state -and $null -ne $state.safety_marker_verified) { [bool]$state.safety_marker_verified } else { $false }
            worker_process_name = if ($state -and $state.worker_process_name) { [string]$state.worker_process_name } else { $null }
            worker_executable_path = if ($state -and $state.worker_executable_path) { [string]$state.worker_executable_path } else { $null }
        }
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $report
}

if ([string]::IsNullOrWhiteSpace($MeasurementName)) {
    $MeasurementName = "$Profile measurement"
}

if ([string]::IsNullOrWhiteSpace($MeasurementType)) {
    $MeasurementType = "Measurement runner validation"
}

if ($RunControlledEncryptionPrevention -and -not $StartAgent) {
    Write-Host "Controlled encryption prevention requires a running Agent; enabling runner-managed Agent startup."
    $StartAgent = $true
}

New-Item -ItemType Directory -Force -Path $logsDirectory | Out-Null
if ($CleanLogs) {
    Clear-MeasurementLogs
}

$activeProfile = "unknown"
$dryRun = $true
if (Test-Path -LiteralPath $appsettingsPath) {
    $settings = Get-Content -LiteralPath $appsettingsPath -Raw | ConvertFrom-Json
    if ($settings.Profile) {
        $activeProfile = [string]$settings.Profile
    }
    if ($null -ne $settings.DryRun) {
        $dryRun = [bool]$settings.DryRun
    }
} else {
    Write-Warning "appsettings.json not found: $appsettingsPath"
}

if (-not [string]::Equals($Profile, $activeProfile, [StringComparison]::OrdinalIgnoreCase)) {
    Write-Warning "Requested profile '$Profile' differs from active appsettings profile '$activeProfile'. The script will not change profiles automatically."
}

if (-not $dryRun -and
    -not [string]::Equals($activeProfile, "ControlledTerminationDemo", [StringComparison]::OrdinalIgnoreCase) -and
    -not [string]::Equals($activeProfile, "ControlledEncryptionDemo", [StringComparison]::OrdinalIgnoreCase)) {
    throw "DryRun=false is only allowed for ControlledTerminationDemo or ControlledEncryptionDemo measurements."
}

$measurementId = New-SafeMeasurementId -MeasurementName $MeasurementName -MeasurementType $MeasurementType -ActiveProfile $Profile
if (Test-Path -LiteralPath $metadataPath) {
    Remove-Item -LiteralPath $metadataPath -Force
}
Save-MeasurementMetadata -Status "running" | Out-Null

try {
    Invoke-Step "python_api_health_check" {
        $pythonAvailable = $false
        try {
            $health = Invoke-RestMethod -Uri "http://127.0.0.1:8000/health" -Method Get -TimeoutSec 5 -ErrorAction Stop
            $pythonAvailable = $null -ne $health
        } catch {
            Write-Warning "Python API health check failed: $($_.Exception.Message)"
        }

        $requiresPython = $RunHoldoutCollection -or
            $RunHoldoutEvaluation -or
            $RunControlledEncryptionPrevention -or
            ([string]$MeasurementType).IndexOf("ML", [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            ([string]$MeasurementType).IndexOf("holdout", [StringComparison]::OrdinalIgnoreCase) -ge 0

        if ($requiresPython -and -not $pythonAvailable) {
            throw "Python API is required for ML/holdout measurements."
        }
    }

    Invoke-Step "agent_check" {
        $detections = @(Get-AgentProcessDetections)
        if ($detections.Count -gt 1) {
            Write-Warning "Multiple agent processes detected. Stop duplicates before running measurement."
        }

        if ($detections.Count -gt 0) {
            Write-Host "Agent already running; reusing PID $($detections[0].ProcessId)"
            $script:agentStartedByScript = $false
            $script:agentReusedExisting = $true
            $script:agentProcessId = [int]$detections[0].ProcessId
            $script:agentStopResult = "reused_existing_left_running"
            return
        }

        if (-not $StartAgent) {
            throw "Agent is not running. Start the agent or rerun with -StartAgent `$true."
        }

        $script:startedAgent = Start-MeasurementAgent
    }
    Save-MeasurementMetadata -Status "running" | Out-Null

    if ($RunSafeTests -and -not $RunControlledEncryptionPrevention) {
        Invoke-Step "safe_tests" {
            & (Join-Path $PSScriptRoot "run_safe_tests.ps1") `
                -CleanLogs $false `
                -Repetitions $Repetitions `
                -MeasurementName $MeasurementName `
                -MeasurementType $MeasurementType `
                -MeasurementId $measurementId
            if ($LASTEXITCODE -ne 0) {
                throw "run_safe_tests.ps1 failed."
            }
            Test-ReportExists "logs\test_evaluation_report.json"
        }
    } elseif ($RunSafeTests -and $RunControlledEncryptionPrevention) {
        Write-Host "Skipping RunSafeTests during ControlledEncryptionPrevention to keep the prevention measurement isolated."
    }

    if ($RunHoldoutCollection) {
        Invoke-Step "holdout_collection" {
            & (Join-Path $PSScriptRoot "run_file_activity_holdout_collection.ps1") `
                -Repetitions $Repetitions `
                -StartAgent $false `
                -MeasurementName $MeasurementName `
                -MeasurementType $MeasurementType `
                -MeasurementId $measurementId
            if ($LASTEXITCODE -ne 0) {
                throw "run_file_activity_holdout_collection.ps1 failed."
            }
            Test-ReportExists "logs\holdout\file_activity_holdout.csv"
            Test-ReportExists "logs\holdout\holdout_collection_summary.json"
        }
    }

    if ($RunHoldoutEvaluation) {
        Invoke-Step "holdout_evaluation" {
            & (Join-Path $PSScriptRoot "evaluate_file_activity_holdout.ps1")
            if ($LASTEXITCODE -ne 0) {
                throw "evaluate_file_activity_holdout.ps1 failed."
            }
            $holdoutReportCandidates = @(
                "logs\holdout\file_activity_holdout_evaluation_report.json",
                "logs\file_activity_model_holdout_report.json"
            )
            if (-not ($holdoutReportCandidates | Where-Object { Test-Path -LiteralPath (Join-Path $repoRoot $_) } | Select-Object -First 1)) {
                throw "Holdout evaluation report was not created."
            }
        }
    }

    if ($RunControlledTerminationDemo) {
        Invoke-Step "controlled_termination_demo" {
            if (-not [string]::Equals($Profile, "ControlledTerminationDemo", [StringComparison]::OrdinalIgnoreCase)) {
                throw "RunControlledTerminationDemo requires -Profile ControlledTerminationDemo."
            }
            if (-not [string]::Equals($activeProfile, "ControlledTerminationDemo", [StringComparison]::OrdinalIgnoreCase)) {
                throw "Active appsettings profile must be ControlledTerminationDemo before running the controlled demo."
            }

            dotnet run --project $simulatorProject -- controlled-termination-demo
            if ($LASTEXITCODE -ne 0) {
                throw "controlled-termination-demo scenario failed."
            }

            & (Join-Path $PSScriptRoot "export_controlled_termination_report.ps1")
            if ($LASTEXITCODE -ne 0) {
                throw "export_controlled_termination_report.ps1 failed."
            }
            Test-ReportExists "logs\controlled_termination_report.json"
        }
    }

    if ($RunControlledEncryptionPrevention) {
        Invoke-Step "controlled_encryption_prevention" {
            if (-not [string]::Equals($Profile, "ControlledEncryptionDemo", [StringComparison]::OrdinalIgnoreCase)) {
                throw "RunControlledEncryptionPrevention requires -Profile ControlledEncryptionDemo."
            }
            if (-not [string]::Equals($activeProfile, "ControlledEncryptionDemo", [StringComparison]::OrdinalIgnoreCase)) {
                throw "Active appsettings profile must be ControlledEncryptionDemo before running controlled encryption prevention."
            }

            dotnet run --project $simulatorProject -- init-test-directory
            if ($LASTEXITCODE -ne 0) {
                throw "init-test-directory scenario failed."
            }

            dotnet run --project $simulatorProject -- controlled-real-encryption
            if ($LASTEXITCODE -ne 0) {
                throw "controlled-real-encryption scenario failed."
            }

            dotnet run --project $simulatorProject -- controlled-real-encryption-restore
            if ($LASTEXITCODE -ne 0) {
                throw "controlled-real-encryption-restore failed."
            }

            $preventionReport = New-ControlledEncryptionPreventionReport
            if (-not $preventionReport.prevention_successful) {
                Write-Warning "Controlled encryption prevention did not meet the success condition. Check logs\\controlled_encryption_prevention_report.json."
            }
            Test-ReportExists "logs\controlled_encryption_prevention_report.json"
        }
    }

    Invoke-Step "export_test_report" {
        if (Test-Path -LiteralPath (Join-Path $logsDirectory "test_evaluation_report.json")) {
            & (Join-Path $PSScriptRoot "export_test_report.ps1")
            if ($LASTEXITCODE -ne 0) {
                throw "export_test_report.ps1 failed."
            }
        } else {
            Write-Warning "test_evaluation_report.json not found; skipping test summary export."
        }
    }

    $preExportFinishedAt = (Get-Date).ToUniversalTime().ToString("o")
    $measurementFinishedAt = $preExportFinishedAt
    $measurementFinalStatus = "completed"
    Save-MeasurementMetadata -Status "completed" -FinishedAt $preExportFinishedAt | Out-Null

    Invoke-Step "export_dashboard" {
        & (Join-Path $PSScriptRoot "export_dashboard.ps1") `
            -InputDirectory $logsDirectory `
            -MeasurementName $MeasurementName `
            -MeasurementType $MeasurementType `
            -MeasurementId $measurementId
        if ($LASTEXITCODE -ne 0) {
            throw "export_dashboard.ps1 failed."
        }
        Test-ReportExists "logs\dashboard.html"
    }

    Invoke-Step "export_thesis_package" {
        & (Join-Path $PSScriptRoot "export_thesis_package.ps1") `
            -InputDirectory $logsDirectory `
            -MeasurementName $MeasurementName `
            -MeasurementType $MeasurementType `
            -MeasurementId $measurementId
        if ($LASTEXITCODE -ne 0) {
            throw "export_thesis_package.ps1 failed."
        }
    }

    $finishedAt = (Get-Date).ToUniversalTime().ToString("o")
    $measurementFinishedAt = $finishedAt
    $measurementFinalStatus = "completed"
    $metadata = Save-MeasurementMetadata -Status "completed" -FinishedAt $finishedAt
    $thesisExportDirectory = Join-Path (Join-Path $logsDirectory "thesis_exports") $measurementId

    if ($OpenDashboard) {
        Start-Process $dashboardPath
    }

    $testReport = Read-JsonFile (Join-Path $logsDirectory "test_evaluation_report.json")
    $detectionReport = Read-JsonFile (Join-Path $logsDirectory "detection_report.json")
    $alertReport = Read-JsonFile (Join-Path $logsDirectory "alert_report.json")
    $responseReport = Read-JsonFile (Join-Path $logsDirectory "response_report.json")

    Write-Host ""
    Write-Host "Measurement completed:"
    Write-Host "- Measurement ID: $measurementId"
    Write-Host "- Measurement name: $MeasurementName"
    Write-Host "- Measurement type: $MeasurementType"
    Write-Host "- Active profile: $activeProfile"
    Write-Host "- Test scenarios: $(Get-SummaryValue $testReport 'total_scenarios')"
    Write-Host "- Passed: $(Get-SummaryValue $testReport 'passed_scenarios')"
    Write-Host "- Failed: $(Get-SummaryValue $testReport 'failed_scenarios')"
    Write-Host "- Detection decisions: $(Get-SummaryValue $detectionReport 'total_decisions')"
    Write-Host "- Alerts: $(Get-SummaryValue $alertReport 'alert_count')"
    Write-Host "- Response actions: $(Get-SummaryValue $responseReport 'total_response_actions')"
    Write-Host "- Dashboard: $dashboardPath"
    Write-Host "- Thesis export: $thesisExportDirectory"
    Write-Host "- Status: $($metadata.status)"
} catch [System.Management.Automation.PipelineStoppedException] {
    $measurementFinalStatus = "cancelled"
    $measurementFinishedAt = (Get-Date).ToUniversalTime().ToString("o")
    Save-MeasurementMetadata -Status "cancelled" -FailedStep "cancelled" -ErrorMessage "Measurement cancelled by user." -FinishedAt $measurementFinishedAt | Out-Null
    Write-Error "Measurement cancelled by user."
    exit 130
} catch {
    $measurementFinalStatus = "failed"
    $measurementFinishedAt = (Get-Date).ToUniversalTime().ToString("o")
    $currentMetadata = Read-JsonFile $metadataPath
    $failedStep = if ($currentMetadata -and $currentMetadata.failed_step) { [string]$currentMetadata.failed_step } else { "measurement" }
    $errorMessage = if ($currentMetadata -and $currentMetadata.error_message) { [string]$currentMetadata.error_message } else { $_.Exception.Message }
    Save-MeasurementMetadata -Status "failed" -FailedStep $failedStep -ErrorMessage $errorMessage -FinishedAt $measurementFinishedAt | Out-Null
    Write-Error $_
    exit 1
} finally {
    Stop-StartedMeasurementAgent
    if ([string]::IsNullOrWhiteSpace($measurementFinishedAt)) {
        $measurementFinishedAt = (Get-Date).ToUniversalTime().ToString("o")
    }
    Save-MeasurementMetadata -Status $measurementFinalStatus -FinishedAt $measurementFinishedAt | Out-Null
}
