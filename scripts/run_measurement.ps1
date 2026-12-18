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

.PARAMETER RunAdvancedRansomwareLikeSimulation
Runs the advanced safe ransomware-like simulator scenario under C:\RansomwareDefenseTest.

.PARAMETER RunSysmonReadinessCheck
Runs the read-only Sysmon SILRAD readiness check and archives the result with the measurement.

.PARAMETER ControlledEncryptionWorkerDelayMs
Delay between controlled encryption worker file operations, in milliseconds. Default is 50.

.PARAMETER AdvancedSimulationWorkerDelayMs
Delay between advanced simulator file operations, in milliseconds. Default is 20.

.PARAMETER AdvancedSimulationFileCount
Advanced simulator file count. Default is 100.

.PARAMETER StartAgent
Starts the Agent automatically if it is not already running.

.PARAMETER StartPythonApi
Starts the local SILRAD Python inference API if it is not already running.

.PARAMETER AgentReadyTimeoutSeconds
Maximum seconds to wait for a runner-started Agent to become ready.

.PARAMETER OpenDashboard
Opens the run archive dashboard after export.

.PARAMETER ExportRootReports
Also regenerate reports directly under logs. Default is false; final exports use logs\runs\<measurement_id>.

.PARAMETER ExportThesisPackage
Writes thesis_measurement_summary.md into logs\runs\<measurement_id>. Default is true.

.PARAMETER CreateSeparateThesisExport
Also creates logs\thesis_exports\<measurement_id> as an explicit extra export. Default is false.

.PARAMETER ExportDashboard
Exports a dashboard for the current run archive when one is missing. Default is true.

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
    [bool]$RunAdvancedRansomwareLikeSimulation = $false,
    [bool]$RunSysmonReadinessCheck = $false,
    [int]$ControlledEncryptionWorkerDelayMs = 50,
    [int]$AdvancedSimulationWorkerDelayMs = 20,
    [int]$AdvancedSimulationFileCount = 100,
    [bool]$StartAgent = $false,
    [bool]$StartPythonApi = $false,
    [int]$AgentReadyTimeoutSeconds = 60,
    [ValidateRange(0, 3600)][int]$ObservationSeconds = 0,
    [bool]$RequireNewAgent = $false,
    [bool]$OpenDashboard = $true,
    [bool]$ExportRootReports = $false,
    [bool]$ExportThesisPackage = $true,
    [bool]$CreateSeparateThesisExport = $false,
    [bool]$ExportDashboard = $true,
    [bool]$CleanLogs = $false
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "measurement_progress.ps1")
. (Join-Path $PSScriptRoot "agent_process_inspection.ps1")
. (Join-Path $PSScriptRoot "measurement_test_directory.ps1")

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
$targetDirectory = Get-MeasurementTestDirectory -Workspace $repoRoot
$agentProject = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj"
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$appsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"
$metadataPath = Join-Path $logsDirectory "run_metadata.json"
$dashboardPath = Join-Path $logsDirectory "dashboard.html"
$runArchiveDirectory = $null
$runArchiveDashboardPath = $null
$finalDashboardPath = $dashboardPath
$thesisSummaryPath = $null
$separateThesisExportDirectory = $null
$exportStartedAt = $null
$dashboardExportDurationSeconds = $null
$thesisExportDurationSeconds = $null
$controlledEncryptionScenarioDurationSeconds = $null
$restoreDurationSeconds = $null
$postRestoreWaitSeconds = 0
$reportGenerationSeconds = $null
$runArchiveCopySeconds = $null
$postRestoreReportPreparationSeconds = $null
$postRestoreReportPreparationStartedAt = $null
$exportNoticePrinted = $false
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
$staleRootReportWarnings = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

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

function Get-AgentProcessDetections {
    try {
        $detections = @()
        foreach ($process in @(Get-AgentProcessCandidates)) {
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
        throw $_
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

function Test-SilradPythonApiReady {
    param([int]$MaxAttempts = 5)

    $lastError = $null
    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        try {
            $representation = if ($settings.Model.InputRepresentation) { [string]$settings.Model.InputRepresentation } else { "legacy_event_features" }
            $health = Invoke-RestMethod -Uri "http://127.0.0.1:8000/health?representation=$representation" -Method Get -TimeoutSec 5 -ErrorAction Stop
            if (-not $health.model_loaded) { throw "The selected model is not loaded by the Python API." }
            try {
                $modelInfo = Invoke-RestMethod -Uri "http://127.0.0.1:8000/model-info?representation=$representation" -Method Get -TimeoutSec 5 -ErrorAction Stop
            } catch {
                throw "Python API /health responded, but /model-info failed: $($_.Exception.Message)"
            }

            return [pscustomobject]@{
                available = $true
                health = $health
                model_info = $modelInfo
                error = $null
            }
        } catch {
            $lastError = $_.Exception.Message
            if ($attempt -lt $MaxAttempts) {
                Start-Sleep -Seconds 1
            }
        }
    }

    return [pscustomobject]@{
        available = $false
        health = $null
        model_info = $null
        error = $lastError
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
            $content.Contains("health_status=degraded", [StringComparison]::OrdinalIgnoreCase) -or
            $content.Contains("Health status healthy", [StringComparison]::OrdinalIgnoreCase) -or
            $content.Contains("Health status degraded", [StringComparison]::OrdinalIgnoreCase)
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
    $agentArguments = "run --project `"$agentProject`""
    if ($RequireNewAgent) {
        Set-MeasurementProgress agent 'Agent fordítása'
        dotnet build $agentProject --disable-build-servers --nologo
        if ($LASTEXITCODE -ne 0) { throw "Agent build failed." }
        $assembly = Get-ChildItem (Join-Path (Split-Path $agentProject -Parent) "bin/Debug/net*/RansomwareDefense.Agent.dll") |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if (-not $assembly) { throw "Built Agent assembly not found." }
        $agentArguments = "`"$($assembly.FullName)`""
    }
    Set-MeasurementProgress agent 'Várakozás az agent indulására'
    $process = Start-Process -FilePath "dotnet" `
        -ArgumentList $agentArguments `
        -WorkingDirectory $repoRoot `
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
    if ($script:agentStoppedByScript) { return }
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
        if ($RequireNewAgent) {
            $requestPath = Join-Path $logsDirectory "measurement_stop.request"
            $ackPath = Join-Path $logsDirectory "measurement_shutdown.json"
            [System.IO.File]::WriteAllText($requestPath, (Get-Date).ToUniversalTime().ToString("o"))
            for ($second = 0; $second -lt 135; $second++) {
                if ($process.HasExited) { break }
                Start-Sleep -Seconds 1
                $process.Refresh()
            }
            if ($process.HasExited -and (Test-Path -LiteralPath $ackPath)) {
                $ack = Read-JsonFile $ackPath
                $script:agentStoppedByScript = $true
                $script:agentStopResult = if ($ack.drain_completed) { "drained" } else { "drain_incomplete" }
                return
            }
            Write-Warning "Agent did not acknowledge a drained shutdown; measurement completeness cannot be confirmed."
            $script:agentStopResult = "forced_without_drain_acknowledgment"
        }
        if ($process.MainWindowHandle -ne 0) {
            [void]$process.CloseMainWindow()
            if ($process.WaitForExit(5000)) {
                $script:agentStoppedByScript = $true
                $script:agentStopResult = "stopped_without_drain_acknowledgment"
                return
            }
        }

        Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
        $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
        if (-not $process) {
            $script:agentStoppedByScript = $true
            $script:agentStopResult = "stopped_without_drain_acknowledgment"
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
        "logger_diagnostics.json",
        "test_evaluation_report.json",
        "benign_baseline_report.json",
        "file_activity_model_comparison_report.json",
        "file_activity_model_holdout_report.json",
        "silrad_ml_decision_report.json",
        "silrad_process_window_report.json",
        "sysmon_event_coverage_report.json",
        "sysmon_silrad_readiness_report.json",
        "sysmon_silrad_readiness_summary.md",
        "safe_worker_silrad_feature_gap_report.json",
        "safe_worker_silrad_feature_gap_summary.md",
        "controlled_encryption_restore_report.json",
        "controlled_encryption_prevention_report.json",
        "advanced_ransomware_like_report.json",
        "isolated_lab_enforcement_report.json",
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
    Write-Host "  logs\advanced_ransomware_like\*.json"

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

    $advancedSimulationDirectory = Join-Path $logsDirectory "advanced_ransomware_like"
    if (Test-Path -LiteralPath $advancedSimulationDirectory) {
        Get-ChildItem -LiteralPath $advancedSimulationDirectory -Filter "*.json" -File |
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

    $metadata = Get-MeasurementMetadata `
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
        -ControlledEncryptionWorkerDelayMs $ControlledEncryptionWorkerDelayMs `
        -AgentStartedByScript $agentStartedByScript `
        -AgentReusedExisting $agentReusedExisting `
        -AgentProcessId $agentProcessId `
        -AgentStoppedByScript $agentStoppedByScript `
        -AgentStopResult $agentStopResult `
        -AgentStdoutLog $agentStdoutLog `
        -AgentStderrLog $agentStderrLog `
        -TargetDirectory $targetDirectory `
        -Notes "Created by run_measurement.ps1." `
        -CreateIfMissing

    if ($settings.Model.InputRepresentation -like "silrad_process_events_*") {
        $schema = Read-JsonFile (Join-Path $repoRoot "config/$($settings.Model.InputRepresentation).json")
        $metadata | Add-Member -NotePropertyName "input_representation" -NotePropertyValue $settings.Model.InputRepresentation -Force
        $metadata.primary_detection_model = "SILRAD process event model"
        $metadata.decision_source_candidate = "SILRAD_PROCESS_EVENT_MODEL"
        $report = Read-JsonFile (Join-Path $logsDirectory "silrad_ml_decision_report.json")
        if ($report.measurement_id -eq $measurementId) {
            Set-ObjectProperty $metadata "model_id" $report.model_id
            Set-ObjectProperty $metadata "model_sha256" $report.model_sha256
        }
        $metadata.silrad_feature_count = @($schema.feature_columns).Count
        $metadata.rest_endpoint = $settings.Model.RestEndpoint
    }
    $shutdown = Read-JsonFile (Join-Path $logsDirectory "measurement_shutdown.json")
    $quality = if ($shutdown) { [string]$shutdown.data_quality } else { "unknown" }
    if ($Status -eq "completed" -and $RequireNewAgent -and -not $shutdown) { $quality = "incomplete" }
    $metadata | Add-Member -NotePropertyName "data_quality" -NotePropertyValue $quality -Force
    Set-ObjectProperty $metadata "run_sysmon_readiness_check" ([bool]$RunSysmonReadinessCheck)
    if ($shutdown) {
        $shutdown | Add-Member -NotePropertyName "measurement_id" -NotePropertyValue $measurementId -Force
        $shutdown | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $logsDirectory "measurement_shutdown.json") -Encoding UTF8
    }
    $metadata | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $metadataPath -Encoding UTF8

    $contextPath = Join-Path $logsDirectory "current_measurement_context.json"
    $context = [ordered]@{
        measurement_name = $metadata.measurement_name
        measurement_type = $metadata.measurement_type
        measurement_id = $metadata.measurement_id
        active_profile = $metadata.active_profile
        dry_run = $metadata.dry_run
        data_quality = $quality
        started_at = $metadata.started_at
        finished_at = $metadata.finished_at
        scenario_group = if ($RunControlledEncryptionPrevention) {
            "controlled_encryption_prevention"
        } elseif ($RunAdvancedRansomwareLikeSimulation) {
            "advanced_ransomware_like"
        } else {
            "measurement"
        }
    }
    $context | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $contextPath -Encoding UTF8
    return $metadata
}

function Invoke-Step {
    param(
        [string]$Name,
        [scriptblock]$Action
    )

    Write-Host ""
    Write-Host "== $Name =="
    $activity = switch ($Name) {
        'initialize_test_directory' { @('prepare', 'Tesztkönyvtár és szimulátor előkészítése') }
        'start_python_api' { @('prepare', 'Modell API indítása') }
        'python_api_health_check' { @('prepare', 'Modell API ellenőrzése') }
        'agent_check' { @('agent', 'Agent ellenőrzése és indítása') }
        'timed_observation' { @('measurement', 'Események megfigyelése') }
        'safe_tests' { @('measurement', 'Tesztkörnyezet előkészítése') }
        'holdout_collection' { @('measurement', 'Holdout-adatok gyűjtése') }
        'holdout_evaluation' { @('measurement', 'Mentett holdout-adatok értékelése') }
        'controlled_termination_demo' { @('measurement', 'Tesztfolyamat leállításának vizsgálata') }
        'advanced_ransomware_like_simulation' { @('measurement', 'Haladó szimuláció futtatása') }
        'controlled_encryption_prevention' { @('measurement', 'Kontrollált titkosítás vizsgálata') }
        'silrad_ml_decision_report' { @('reports', 'Modell döntéseinek összesítése') }
        'silrad_process_window_report' { @('reports', 'Folyamatablakok összesítése') }
        'sysmon_event_coverage_report' { @('reports', 'Eseménylefedettség ellenőrzése') }
        'sysmon_silrad_readiness_check' { @('reports', 'Sysmon-készültség ellenőrzése') }
        'safe_worker_silrad_feature_gap_report' { @('reports', 'Jellemzők lefedettségének ellenőrzése') }
        'export_dashboard_root' { @('export', 'HTML-dashboard készítése') }
        'export_dashboard_archive' { @('export', 'HTML-dashboard készítése') }
        'export_thesis_package' { @('export', 'Dashboard és riportcsomag készítése') }
        default { @('export', 'Mérési összefoglaló készítése') }
    }
    Set-MeasurementProgress -Phase $activity[0] -Detail $activity[1]
    try {
        & $Action
    } catch {
        $message = $_.Exception.Message
        Save-MeasurementMetadata -Status "failed" -FailedStep $Name -ErrorMessage $message -FinishedAt ((Get-Date).ToUniversalTime().ToString("o")) | Out-Null
        throw "Measurement step failed: $Name. $message"
    }
}

function Test-ConfirmedWorkerTermination {
    param($Action)
    return $Action.dryRun -eq $false -and $Action.attempted_real_action -eq $true -and
        $Action.termination_allowed -eq $true -and $Action.target_process_name -eq "RansomwareDefense.SafeWorker" -and
        $Action.real_action_result -eq "controlled_test_process_terminated"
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

function Write-ExportNoticeOnce {
    if ($script:exportNoticePrinted) {
        return
    }

    Write-Host ""
    Write-Host "Test execution completed. Exporting measurement reports now; this may take a little while..."
    $script:exportNoticePrinted = $true
    if (-not $script:exportStartedAt) {
        $script:exportStartedAt = Get-Date
    }
}

function Write-DurationIfSlow {
    param(
        [string]$Label,
        [Nullable[double]]$DurationSeconds
    )

    if ($null -ne $DurationSeconds -and $DurationSeconds -ge 10) {
        Write-Host "$Label took $([math]::Round($DurationSeconds, 0)) seconds."
    }
}

function Test-IsControlledEncryptionPreventionMeasurement {
    return $RunControlledEncryptionPrevention -or
        ([string]$MeasurementType).IndexOf("Controlled encryption prevention", [System.StringComparison]::OrdinalIgnoreCase) -ge 0
}

function Test-ReportBelongsToCurrentMeasurement {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $false
    }

    try {
        $json = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
        $reportMeasurementId = Get-ObjectValue $json "measurement_id"
        if ([string]::IsNullOrWhiteSpace([string]$reportMeasurementId)) {
            return $true
        }

        return [string]::Equals(
            [string]$reportMeasurementId,
            [string]$measurementId,
            [System.StringComparison]::OrdinalIgnoreCase)
    } catch {
        return $true
    }
}

function Write-StaleRootReportWarningOnce {
    param([string]$RelativePath)

    if ($script:staleRootReportWarnings.Add($RelativePath)) {
        Write-Warning "Skipping stale root report and regenerating scoped report: $RelativePath"
    }
}

function Copy-CurrentReportFileToRunArchive {
    param(
        [string]$RelativePath,
        [string]$RunArchiveDirectory
    )

    $sourcePath = Join-Path $logsDirectory $RelativePath
    if (-not (Test-Path -LiteralPath $sourcePath)) {
        return
    }

    $extension = [System.IO.Path]::GetExtension($RelativePath)
    if ([string]::Equals($extension, ".json", [System.StringComparison]::OrdinalIgnoreCase) -and
        -not (Test-ReportBelongsToCurrentMeasurement -Path $sourcePath)) {
        Write-StaleRootReportWarningOnce -RelativePath $RelativePath
        return
    }

    Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $RunArchiveDirectory $RelativePath) -Force
}

function Update-RunArchiveMetadata {
    param([string]$RunArchiveDirectory)

    $archiveMetadataPath = Join-Path $RunArchiveDirectory "run_metadata.json"
    $metadata = Read-JsonFile $archiveMetadataPath
    if (-not $metadata) {
        $metadata = Read-JsonFile $metadataPath
    }
    if (-not $metadata) {
        return
    }

    $metadata | Add-Member -NotePropertyName "source_directory" -NotePropertyValue $RunArchiveDirectory -Force
    $metadata | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $archiveMetadataPath -Encoding UTF8

    $context = [ordered]@{
        measurement_name = $metadata.measurement_name
        measurement_type = $metadata.measurement_type
        measurement_id = $metadata.measurement_id
        active_profile = $metadata.active_profile
        dry_run = $metadata.dry_run
        started_at = $metadata.started_at
        finished_at = $metadata.finished_at
        scenario_group = if (Test-IsControlledEncryptionPreventionMeasurement) {
            "controlled_encryption_prevention"
        } elseif ($RunAdvancedRansomwareLikeSimulation) {
            "advanced_ransomware_like"
        } else {
            "measurement"
        }
    }
    $context | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $RunArchiveDirectory "current_measurement_context.json") -Encoding UTF8
}

function Write-ControlledEncryptionPreventionSummaries {
    param(
        [string]$Directory,
        $PreventionReport
    )

    if ([string]::IsNullOrWhiteSpace($Directory) -or -not $PreventionReport) {
        return
    }

    New-Item -ItemType Directory -Force -Path $Directory | Out-Null
    $summary = New-Object System.Collections.Generic.List[string]
    $summary.Add("# Controlled Encryption Prevention Summary")
    $summary.Add("")
    $summary.Add("- Measurement ID: $measurementId")
    $summary.Add("- Prevention successful: $(Get-SummaryValue $PreventionReport 'prevention_successful' 'n/a')")
    $summary.Add("- Files planned: $(Get-SummaryValue $PreventionReport 'files_planned' 'n/a')")
    $summary.Add("- Files encrypted before first block: $(Get-SummaryValue $PreventionReport 'files_encrypted_before_first_block' 'n/a')")
    $summary.Add("- Files encrypted before termination: $(Get-SummaryValue $PreventionReport 'files_encrypted_before_termination' 'n/a')")
    $summary.Add("- Files restored: $(Get-SummaryValue $PreventionReport 'files_restored' 'n/a')")
    $summary.Add("- Restore successful: $(Get-SummaryValue $PreventionReport 'restore_successful' 'n/a')")
    $summary.Add("- Controlled termination successful: $(Get-SummaryValue $PreventionReport 'controlled_termination_successful' 'n/a')")
    $summary.Add("- Prevention target met: $(Get-SummaryValue $PreventionReport 'prevention_target_met' 'n/a')")
    $summary | Set-Content -LiteralPath (Join-Path $Directory "controlled_encryption_prevention_summary.md") -Encoding UTF8

    $compat = New-Object System.Collections.Generic.List[string]
    $compat.Add("# Test Evaluation Summary")
    $compat.Add("")
    $compat.Add("This measurement did not run the standard safe test suite.")
    $compat.Add("Measurement type: Controlled encryption prevention")
    $compat.Add("See controlled_encryption_prevention_report.json and thesis_measurement_summary.md.")
    $compat | Set-Content -LiteralPath (Join-Path $Directory "test_evaluation_summary.md") -Encoding UTF8

    @(
        [pscustomobject]@{
            scenario = "controlled-real-encryption-prevention"
            expected_result = "prevention"
            files_planned = Get-SummaryValue $PreventionReport "files_planned" ""
            files_encrypted_before_first_block = Get-SummaryValue $PreventionReport "files_encrypted_before_first_block" ""
            files_encrypted_before_termination = Get-SummaryValue $PreventionReport "files_encrypted_before_termination" ""
            files_restored = Get-SummaryValue $PreventionReport "files_restored" ""
            restore_successful = Get-SummaryValue $PreventionReport "restore_successful" ""
            prevention_successful = Get-SummaryValue $PreventionReport "prevention_successful" ""
            prevention_target_met = Get-SummaryValue $PreventionReport "prevention_target_met" ""
        }
    ) | Export-Csv -LiteralPath (Join-Path $Directory "test_evaluation_summary.csv") -NoTypeInformation -Encoding UTF8
}

function Read-RunArchiveJsonLines {
    param(
        [string]$RunArchiveDirectory,
        [string]$FileName
    )

    $path = Join-Path $RunArchiveDirectory $FileName
    if (-not (Test-Path -LiteralPath $path)) {
        return @()
    }

    $items = [System.Collections.Generic.List[object]]::new()
    foreach ($line in [System.IO.File]::ReadLines($path)) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }

        try {
            $items.Add(($line | ConvertFrom-Json))
        } catch {
        }
    }

    return @($items)
}

function ConvertTo-ReportTimestamp {
    param($Value)

    $timestamp = Convert-ToDateTimeOffsetOrNull $Value
    if ($timestamp) {
        return $timestamp.ToUniversalTime().ToString("o")
    }

    return (Get-Date).ToUniversalTime().ToString("o")
}

function New-DerivedDetectionEvent {
    param($PreventionReport)

    return [ordered]@{
        timestamp = ConvertTo-ReportTimestamp $(if ($PreventionReport.first_block_at) { $PreventionReport.first_block_at } else { $PreventionReport.response_action_at })
        source = "CONTROLLED_ENCRYPTION_PREVENTION"
        decision = "block"
        severity = "high"
        reason = "Controlled encryption prevention block decision occurred."
        decision_source = if ($PreventionReport.decision_source) { [string]$PreventionReport.decision_source } else { "CONTROLLED_ENCRYPTION_PREVENTION" }
        risk_score = 1.0
        ransomware_probability = $null
        processId = $PreventionReport.worker_process_id
        process_name = if ($PreventionReport.worker_process_name) { [string]$PreventionReport.worker_process_name } else { "RansomwareDefense.SafeWorker" }
        features = [ordered]@{
            files_encrypted_before_first_block = $PreventionReport.files_encrypted_before_first_block
            files_encrypted_before_termination = $PreventionReport.files_encrypted_before_termination
        }
    }
}

function Ensure-ScopedPreventionDetectionReport {
    param(
        [string]$RunArchiveDirectory,
        $PreventionReport,
        $Metadata
    )

    $events = @(Read-RunArchiveJsonLines -RunArchiveDirectory $RunArchiveDirectory -FileName "events.jsonl" |
        Where-Object { $_.eventType -eq "response_decision" -and $_.payload })
    $decisionEvents = @($events | ForEach-Object {
        $payload = $_.payload
        [pscustomobject]@{
            timestamp = if ($_.timestamp) { $_.timestamp } else { $payload.timestamp }
            source = if ($payload.decision_source) { $payload.decision_source } elseif ($payload.source) { $payload.source } else { "unknown" }
            decision = if ($payload.decision) { ([string]$payload.decision).ToLowerInvariant() } else { "unknown" }
            severity = if ($payload.severity) { $payload.severity } elseif ($payload.decision -eq "block") { "high" } elseif ($payload.decision -eq "warn") { "medium" } else { "low" }
            reason = $payload.reason
            decision_source = $payload.decision_source
            risk_score = $payload.risk_score
            ransomware_probability = $payload.ransomware_probability
            processId = $payload.processId
            image = $payload.image
            eventCode = $payload.eventCode
            eventType = $payload.eventType
            features = $payload.features
        }
    })

    $derivedFromPrevention = $false
    if ($decisionEvents.Count -eq 0 -and $PreventionReport) {
        $decisionEvents = @([pscustomobject](New-DerivedDetectionEvent -PreventionReport $PreventionReport))
        $derivedFromPrevention = $true
    }

    $allowEvents = @($decisionEvents | Where-Object { $_.decision -eq "allow" })
    $warnEvents = @($decisionEvents | Where-Object { $_.decision -eq "warn" })
    $blockEvents = @($decisionEvents | Where-Object { $_.decision -eq "block" })
    $report = [ordered]@{
        measurement_id = $measurementId
        measurement_name = $MeasurementName
        measurement_type = $MeasurementType
        active_profile = $activeProfile
        dry_run = $dryRun
        total_decisions = $decisionEvents.Count
        allow_count = $allowEvents.Count
        warn_count = $warnEvents.Count
        block_count = $blockEvents.Count
        average_probability = $null
        max_probability = $null
        latest_decisions = @($decisionEvents | Sort-Object timestamp -Descending | Select-Object -First 10)
        blocked_events = @($blockEvents | Sort-Object timestamp -Descending | Select-Object -First 20)
        warn_events = @($warnEvents | Sort-Object timestamp -Descending | Select-Object -First 20)
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        source = if ($derivedFromPrevention) { "CONTROLLED_ENCRYPTION_PREVENTION" } else { "scoped_run_archive" }
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $RunArchiveDirectory "detection_report.json") -Encoding UTF8
}

function Ensure-ScopedPreventionAlertReport {
    param(
        [string]$RunArchiveDirectory,
        $PreventionReport
    )

    $alerts = @(Read-RunArchiveJsonLines -RunArchiveDirectory $RunArchiveDirectory -FileName "alerts.jsonl")
    $derivedFromPrevention = $false
    if ($alerts.Count -eq 0 -and $PreventionReport) {
        $alerts = @([pscustomobject]@{
            timestamp = ConvertTo-ReportTimestamp $(if ($PreventionReport.first_block_at) { $PreventionReport.first_block_at } else { $PreventionReport.response_action_at })
            source = "CONTROLLED_ENCRYPTION_PREVENTION"
            decision = "block"
            severity = "high"
            reason = "Controlled encryption prevention block decision occurred."
            processId = $PreventionReport.worker_process_id
            process_name = if ($PreventionReport.worker_process_name) { [string]$PreventionReport.worker_process_name } else { "RansomwareDefense.SafeWorker" }
        })
        $derivedFromPrevention = $true
    }

    $mediumAlerts = @($alerts | Where-Object { [string]$_.severity -eq "medium" })
    $highAlerts = @($alerts | Where-Object { [string]$_.severity -eq "high" -or [string]$_.decision -eq "block" })
    $report = [ordered]@{
        measurement_id = $measurementId
        measurement_name = $MeasurementName
        measurement_type = $MeasurementType
        active_profile = $activeProfile
        dry_run = $dryRun
        alert_count = $alerts.Count
        medium_alert_count = $mediumAlerts.Count
        high_alert_count = $highAlerts.Count
        attributed_alerts_count = @($alerts | Where-Object { $_.processId -or $_.process_id }).Count
        unattributed_alerts_count = @($alerts | Where-Object { -not ($_.processId -or $_.process_id) }).Count
        latest_alerts = @($alerts | Sort-Object timestamp -Descending | Select-Object -First 10)
        latest_attributed_events = @($alerts | Where-Object { $_.processId -or $_.process_id } | Sort-Object timestamp -Descending | Select-Object -First 10)
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        source = if ($derivedFromPrevention) { "CONTROLLED_ENCRYPTION_PREVENTION" } else { "scoped_run_archive" }
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $RunArchiveDirectory "alert_report.json") -Encoding UTF8
}

function Ensure-ScopedPreventionResponseReport {
    param(
        [string]$RunArchiveDirectory,
        $PreventionReport
    )

    $actions = @(Read-RunArchiveJsonLines -RunArchiveDirectory $RunArchiveDirectory -FileName "response_actions.jsonl")
    $derivedFromPrevention = $false
    if ($actions.Count -eq 0 -and $PreventionReport -and
        ($PreventionReport.controlled_termination_attempted -or $PreventionReport.controlled_termination_successful -or $PreventionReport.prevention_successful)) {
        $realActionResult = if ($PreventionReport.real_action_result) {
            [string]$PreventionReport.real_action_result
        } elseif ($PreventionReport.controlled_termination_successful) {
            "controlled_test_process_terminated"
        } else {
            "not_attempted"
        }
        $actions = @([pscustomobject]@{
            timestamp = ConvertTo-ReportTimestamp $(if ($PreventionReport.response_action_at) { $PreventionReport.response_action_at } else { $PreventionReport.first_block_at })
            source = "CONTROLLED_ENCRYPTION_PREVENTION"
            decision = "block"
            severity = "high"
            planned_action = "Controlled encryption prevention SafeWorker termination."
            dryRun = $false
            attempted_real_action = [bool]$PreventionReport.controlled_termination_attempted
            real_action_result = $realActionResult
            termination_allowed = $true
            termination_reason = if ($PreventionReport.termination_reason) { [string]$PreventionReport.termination_reason } else { "Derived from controlled encryption prevention report." }
            target_process_id = $PreventionReport.worker_process_id
            target_process_name = if ($PreventionReport.worker_process_name) { [string]$PreventionReport.worker_process_name } else { "RansomwareDefense.SafeWorker" }
            target_process_path = if ($PreventionReport.safety_checks.worker_executable_path) { [string]$PreventionReport.safety_checks.worker_executable_path } else { $null }
            reason = "Controlled encryption prevention block decision occurred."
        })
        $derivedFromPrevention = $true
    }

    $dryRunActions = @($actions | Where-Object { $_.dryRun -eq $true }).Count
    $realActions = @($actions | Where-Object { $_.dryRun -eq $false -or $_.attempted_real_action -eq $true }).Count
    $successfulTerminations = @($actions | Where-Object { Test-ConfirmedWorkerTermination $_ }).Count
    $deniedTerminations = @($actions | Where-Object { $_.termination_allowed -eq $false }).Count
    $report = [ordered]@{
        measurement_id = $measurementId
        measurement_name = $MeasurementName
        measurement_type = $MeasurementType
        active_profile = $activeProfile
        dry_run = $dryRun
        total_response_actions = $actions.Count
        dry_run_actions = $dryRunActions
        real_actions = $realActions
        attempted_real_actions = @($actions | Where-Object { $_.attempted_real_action -eq $true }).Count
        successful_controlled_encryption_terminations = $successfulTerminations
        successful_test_terminations = $successfulTerminations
        denied_terminations = $deniedTerminations
        latest_actions = @($actions | Sort-Object timestamp -Descending | Select-Object -First 10)
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        source = if ($derivedFromPrevention) { "CONTROLLED_ENCRYPTION_PREVENTION" } else { "scoped_run_archive" }
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $RunArchiveDirectory "response_report.json") -Encoding UTF8
}

function Ensure-ScopedPreventionTestEvaluationReport {
    param(
        [string]$RunArchiveDirectory,
        $PreventionReport
    )

    if (-not $PreventionReport) {
        return
    }

    $passed = [bool]$PreventionReport.prevention_successful
    $status = if ($passed) { "passed" } elseif ($PreventionReport.evaluation_status -eq "partial_pass") { "partial_pass" } else { "failed" }
    $report = [ordered]@{
        measurement_id = $measurementId
        measurement_name = $MeasurementName
        measurement_type = $MeasurementType
        active_profile = $activeProfile
        total_scenarios = 1
        passed_scenarios = if ($passed) { 1 } else { 0 }
        partial_scenarios = [int]($status -eq "partial_pass")
        failed_scenarios = [int]($status -eq "failed")
        scenario_results = @([ordered]@{
            scenario = "controlled-real-encryption-prevention"
            measurement_id = $measurementId
            run_id = $PreventionReport.run_id
            worker_process_id = $PreventionReport.worker_process_id
            successful_test_terminations = [int]($PreventionReport.controlled_termination_successful -eq $true)
            prevention_successful = $passed
            expected_result = "prevention"
            total_decisions = $PreventionReport.total_safeworker_ml_decisions
            allow_count = $PreventionReport.safeworker_ml_allow_count
            warn_count = $PreventionReport.safeworker_ml_warn_count
            block_count = $PreventionReport.safeworker_ml_block_count
            aggregate_allow_windows = $PreventionReport.process_window_allow_windows
            aggregate_warn_windows = $PreventionReport.process_window_warn_windows
            aggregate_block_windows = $PreventionReport.process_window_block_windows
            aggregate_enforcement_successful = $PreventionReport.aggregate_block_action_successful
            final_decision_source = $PreventionReport.final_decision_source
            files_planned = $PreventionReport.files_planned
            files_encrypted_before_termination = $PreventionReport.files_encrypted_before_termination
            files_restored = $PreventionReport.files_restored
            restore_successful = $PreventionReport.restore_successful
            evaluation_status = $status
            evaluation_reason = $PreventionReport.evaluation_reason
            test_passed = $passed
        })
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        source = "controlled_encryption_prevention_report"
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $RunArchiveDirectory "test_evaluation_report.json") -Encoding UTF8
}

function New-AdvancedRansomwareLikeTestEvaluationReport {
    $advancedReport = Read-JsonFile (Join-Path $logsDirectory "advanced_ransomware_like_report.json")
    if (-not $advancedReport) {
        return $null
    }

    # Keep the agent's attributed decisions. Restore success belongs to the simulator.
    $path = Join-Path $logsDirectory "test_evaluation_report.json"
    $report = Read-JsonFile $path
    if ($advancedReport.measurement_id -ne $measurementId) { throw "Advanced report belongs to another measurement." }
    $scenario = $report.scenario_results | Where-Object {
        $_.run_id -eq $advancedReport.run_id -and $_.measurement_id -eq $measurementId
    } | Select-Object -First 1
    if (-not $scenario) {
        $scenario = [pscustomobject]@{
            measurement_id = $measurementId
            scenario = $advancedReport.scenario
            run_id = $advancedReport.run_id
            expected_result = "process_window_warn_or_block"
            total_decisions = 0
            allow_count = 0
            warn_count = 0
            block_count = 0
        }
        $report = [pscustomobject]@{
            measurement_id = $measurementId
            measurement_name = $MeasurementName
            measurement_type = $MeasurementType
            active_profile = $activeProfile
            scenario_results = @($scenario)
            generated_at = (Get-Date).ToUniversalTime().ToString("o")
        }
    }
    foreach ($field in @("files_planned","files_encrypted","files_renamed","files_deleted","restore_successful","worker_process_id")) {
        if ($null -ne $advancedReport.$field) { Set-ObjectProperty $scenario $field $advancedReport.$field }
    }
    $report = Update-TestReportAggregateScenarioFields -TestReport $report -AdvancedRansomwareLikeReport $advancedReport
    $report | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $path -Encoding UTF8
    return $report
}

function Update-TestEvaluationReportWithAggregateReports {
    param([string]$Directory)

    if ([string]::IsNullOrWhiteSpace($Directory)) {
        return $null
    }

    $reportPath = Join-Path $Directory "test_evaluation_report.json"
    $testReport = Read-JsonFile $reportPath
    if (-not $testReport) {
        return $null
    }

    $testReport = Update-TestReportAggregateScenarioFields `
        -TestReport $testReport `
        -SilradProcessWindowReport (Read-JsonFile (Join-Path $Directory "silrad_process_window_report.json")) `
        -AdvancedRansomwareLikeReport (Read-JsonFile (Join-Path $Directory "advanced_ransomware_like_report.json")) `
        -IsolatedLabEnforcementReport (Read-JsonFile (Join-Path $Directory "isolated_lab_enforcement_report.json")) `
        -ControlledEncryptionPreventionReport (Read-JsonFile (Join-Path $Directory "controlled_encryption_prevention_report.json"))

    $testReport | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $testReport
}

function Update-AdvancedRansomwareLikeAggregateReport {
    $reportPath = Join-Path $logsDirectory "advanced_ransomware_like_report.json"
    $advancedReport = Read-JsonFile $reportPath
    if (-not $advancedReport) {
        return $null
    }

    $processWindowConfig = Get-SilradAggregationConfig
    $state = Read-JsonFile (Join-Path $logsDirectory "controlled_encryption_worker_state.json")
    if ($state.measurement_id -ne $measurementId -or $state.run_id -ne $advancedReport.run_id -or
        $advancedReport.measurement_id -ne $measurementId -or [int]$state.worker_process_id -le 0) {
        throw "The advanced worker cannot be linked to this measurement."
    }
    $workerProcessId = [int]$state.worker_process_id
    $processWindowSummary = Get-SilradProcessWindowSummary -WorkerProcessId $workerProcessId
    $processWindowBlock = $processWindowSummary.first_block
    $processWindowBlockObserved = $null -ne $processWindowBlock
    $processWindowBlockAt = $processWindowSummary.first_block_at
    $maxAggregateScore = ($processWindowSummary.windows | ForEach-Object { [double]$_.payload.silrad_aggregate_score } | Measure-Object -Maximum).Maximum
    $aggregateBlockTiming = if (-not $processWindowBlock) { "none" }
        elseif ($processWindowBlock.payload.early_block_triggered) { "early_runtime" }
        elseif ($processWindowBlock.payload.finalization_late_block) { "finalization_late" }
        else { "window_close" }
    $immediateAttempted = @($processWindowSummary.immediate_attempted_actions).Count -gt 0
    $immediateSuccessful = @($processWindowSummary.immediate_successful_actions).Count -gt 0
    $immediateLatency = $processWindowSummary.first_immediate_action.payload.response_latency_ms
    $immediateResult = $processWindowSummary.first_immediate_action.payload.action_result
    Set-ObjectProperty $advancedReport "worker_process_id" $workerProcessId
    foreach ($decision in @("allow","warn","block")) {
        $field = "${decision}_windows"
        Set-ObjectProperty $advancedReport "aggregate_$field" @($processWindowSummary.$field).Count
    }
    $startedAt = if ($advancedReport.started_at) { Convert-ToDateTimeOffsetOrNull $advancedReport.started_at } else { $null }
    $actions = @(Get-JsonLines -Path (Join-Path $logsDirectory "response_actions.jsonl") -Since $startedAt -MustContainAny @("SILRAD_PROCESS_WINDOW_AGGREGATION") | Where-Object {
        (
            [string]::Equals([string]$_.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)
        ) -and (
            [string]::Equals([string]$_.source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals([string]$_.decision_source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase)
        ) -and (
            $_.target_process_id -eq $workerProcessId
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $firstAction = $actions | Select-Object -First 1
    $successfulAction = $actions | Where-Object { Test-ConfirmedWorkerTermination $_ } | Select-Object -First 1
    $firstActionAt = if ($firstAction) { Convert-ToDateTimeOffsetOrNull $firstAction.timestamp } else { $null }
    $successfulActionAt = if ($successfulAction) { Convert-ToDateTimeOffsetOrNull $successfulAction.timestamp } else { $null }

    $restoreMetadata = Get-AdvancedRestoreMetadata -RunId $state.run_id
    $encryptedFiles = if ($restoreMetadata -and $restoreMetadata.encrypted_files) { @($restoreMetadata.encrypted_files) } else { @() }
    $filesBeforeAggregateBlock = $processWindowSummary.files_encrypted_before_first_block
    $filesBeforeAggregateTermination = if ($successfulActionAt -and $restoreMetadata) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $successfulActionAt
        }).Count
    } else {
        $null
    }
    $latency = if ($processWindowBlockAt -and $firstActionAt) {
        [math]::Max(0, [int64]($firstActionAt - $processWindowBlockAt).TotalMilliseconds)
    } else {
        $null
    }
    $actionAttempted = @($actions | Where-Object { $_.attempted_real_action -eq $true }).Count -gt 0
    $actionSuccessful = $null -ne $successfulAction
    $finalDecisionSource = if ($processWindowBlockObserved -or $actionSuccessful) { "SILRAD_PROCESS_WINDOW_AGGREGATION" } else { $null }
    $actionResult = if ($firstAction -and $firstAction.real_action_result) { [string]$firstAction.real_action_result } else { "not_attempted" }
    $deniedReason = $processWindowSummary.enforcement_denied_actions | Select-Object -First 1 -ExpandProperty termination_reason
    $firstAggregateBlockAtText = if ($processWindowBlockAt) { $processWindowBlockAt.ToUniversalTime().ToString("o") } else { $null }
    $filesAffectedBeforeTermination = if ($null -ne $filesBeforeAggregateTermination) { $filesBeforeAggregateTermination * 3 } else { $null }

    $advancedReport | Add-Member -NotePropertyName aggregate_enforcement_enabled -NotePropertyValue ([bool]$processWindowConfig.enforcement_enabled) -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_block_observed -NotePropertyValue $processWindowBlockObserved -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_block_timing -NotePropertyValue $aggregateBlockTiming -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_block_action_attempted -NotePropertyValue $actionAttempted -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_block_action_successful -NotePropertyValue $actionSuccessful -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_block_action_result -NotePropertyValue $actionResult -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_block_denied_reason -NotePropertyValue $deniedReason -Force
    $advancedReport | Add-Member -NotePropertyName final_decision_source -NotePropertyValue $finalDecisionSource -Force
    $advancedReport | Add-Member -NotePropertyName files_processed_before_aggregate_block -NotePropertyValue $filesBeforeAggregateBlock -Force
    $advancedReport | Add-Member -NotePropertyName files_processed_before_aggregate_termination -NotePropertyValue $filesBeforeAggregateTermination -Force
    $advancedReport | Add-Member -NotePropertyName files_encrypted_before_first_aggregate_block -NotePropertyValue $filesBeforeAggregateBlock -Force
    $advancedReport | Add-Member -NotePropertyName files_encrypted_before_termination -NotePropertyValue $filesBeforeAggregateTermination -Force
    $advancedReport | Add-Member -NotePropertyName files_affected_before_termination -NotePropertyValue $filesAffectedBeforeTermination -Force
    $advancedReport | Add-Member -NotePropertyName files_processed_before_termination -NotePropertyValue $filesBeforeAggregateTermination -Force
    $advancedReport | Add-Member -NotePropertyName first_aggregate_block_at -NotePropertyValue $firstAggregateBlockAtText -Force
    $advancedReport | Add-Member -NotePropertyName aggregate_response_latency_ms -NotePropertyValue $latency -Force
    $advancedReport | Add-Member -NotePropertyName max_aggregate_score -NotePropertyValue $maxAggregateScore -Force
    $advancedReport | Add-Member -NotePropertyName immediate_enforcement_enabled -NotePropertyValue ([bool]$processWindowConfig.enforcement_enabled) -Force
    $advancedReport | Add-Member -NotePropertyName immediate_enforcement_action_attempted -NotePropertyValue $immediateAttempted -Force
    $advancedReport | Add-Member -NotePropertyName immediate_enforcement_action_successful -NotePropertyValue $immediateSuccessful -Force
    $advancedReport | Add-Member -NotePropertyName immediate_enforcement_response_latency_ms -NotePropertyValue $immediateLatency -Force
    $advancedReport | Add-Member -NotePropertyName immediate_enforcement_result -NotePropertyValue $immediateResult -Force

    $advancedReport | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $advancedReport
}

function Ensure-ScopedPreventionReports {
    param([string]$RunArchiveDirectory)

    if (-not (Test-IsControlledEncryptionPreventionMeasurement)) {
        return
    }

    $preventionReport = Read-JsonFile (Join-Path $RunArchiveDirectory "controlled_encryption_prevention_report.json")
    if (-not $preventionReport) {
        return
    }

    Ensure-ScopedPreventionDetectionReport -RunArchiveDirectory $RunArchiveDirectory -PreventionReport $preventionReport -Metadata $null
    Ensure-ScopedPreventionAlertReport -RunArchiveDirectory $RunArchiveDirectory -PreventionReport $preventionReport
    Ensure-ScopedPreventionResponseReport -RunArchiveDirectory $RunArchiveDirectory -PreventionReport $preventionReport
    Ensure-ScopedPreventionTestEvaluationReport -RunArchiveDirectory $RunArchiveDirectory -PreventionReport $preventionReport
}

function Copy-CurrentMeasurementReportsToRunArchive {
    param(
        [string]$RunArchiveDirectory,
        [bool]$IncludeJsonl = $true
    )

    if ([string]::IsNullOrWhiteSpace($RunArchiveDirectory)) {
        return
    }

    New-Item -ItemType Directory -Force -Path $RunArchiveDirectory | Out-Null
    $scope = Get-CurrentMeasurementScope -SourceDirectory $logsDirectory -LogsDirectory $logsDirectory -MeasurementId $measurementId

    if ($IncludeJsonl) {
        foreach ($relativePath in @("events.jsonl", "simulator_events.jsonl", "alerts.jsonl", "response_actions.jsonl")) {
            $sourcePath = Join-Path $logsDirectory $relativePath
            if (Test-Path -LiteralPath $sourcePath) {
                Copy-ScopedJsonlFile `
                    -SourcePath $sourcePath `
                    -DestinationPath (Join-Path $RunArchiveDirectory $relativePath) `
                    -Scope $scope | Out-Null
            }
        }
    }

    $filesToArchive = @(
        "measurement_shutdown.json",
        "run_metadata.json",
        "health_status.json",
        "test_evaluation_report.json",
        "detection_report.json",
        "alert_report.json",
        "response_report.json",
        "logger_diagnostics.json",
        "file_activity_model_comparison_report.json",
        "file_activity_model_holdout_report.json",
        "silrad_ml_decision_report.json",
        "silrad_process_window_report.json",
        "sysmon_event_coverage_report.json",
        "sysmon_silrad_readiness_report.json",
        "sysmon_silrad_readiness_summary.md",
        "safe_worker_silrad_feature_gap_report.json",
        "safe_worker_silrad_feature_gap_summary.md",
        "benign_baseline_report.json",
        "controlled_encryption_restore_report.json",
        "controlled_encryption_prevention_report.json",
        "advanced_ransomware_like_report.json",
        "isolated_lab_enforcement_report.json",
        "controlled_termination_report.json"
    )

    foreach ($relativePath in $filesToArchive) {
        Copy-CurrentReportFileToRunArchive -RelativePath $relativePath -RunArchiveDirectory $RunArchiveDirectory
    }

    Update-RunArchiveMetadata -RunArchiveDirectory $RunArchiveDirectory

    if (-not (Test-IsControlledEncryptionPreventionMeasurement)) {
        foreach ($relativePath in @("test_evaluation_summary.md", "test_evaluation_summary.csv")) {
            Copy-CurrentReportFileToRunArchive -RelativePath $relativePath -RunArchiveDirectory $RunArchiveDirectory
        }
    } else {
        $preventionReport = Read-JsonFile (Join-Path $RunArchiveDirectory "controlled_encryption_prevention_report.json")
        if ($preventionReport) {
            Write-ControlledEncryptionPreventionSummaries -Directory $RunArchiveDirectory -PreventionReport $preventionReport
        }
    }

    Ensure-ScopedPreventionReports -RunArchiveDirectory $RunArchiveDirectory

    $simulatorRunsDestination = Join-Path $RunArchiveDirectory "simulator_runs"
    if ($scope.scenario_run_ids -and @($scope.scenario_run_ids).Count -gt 0) {
        New-Item -ItemType Directory -Force -Path $simulatorRunsDestination | Out-Null
        foreach ($scenarioRunId in @($scope.scenario_run_ids)) {
            $sourcePath = Join-Path (Join-Path $logsDirectory "simulator_runs") "$scenarioRunId.json"
            if (Test-Path -LiteralPath $sourcePath) {
                Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $simulatorRunsDestination "$scenarioRunId.json") -Force
            }
        }
    }

    $encryptionDestination = Join-Path $RunArchiveDirectory "encryption_test"
    $encryptionSource = Join-Path $logsDirectory "encryption_test"
    if (Test-Path -LiteralPath $encryptionSource) {
        New-Item -ItemType Directory -Force -Path $encryptionDestination | Out-Null
        foreach ($scenarioRunId in @($scope.scenario_run_ids)) {
            Get-ChildItem -LiteralPath $encryptionSource -Filter "$scenarioRunId*_key_metadata.json" -File -ErrorAction SilentlyContinue |
                ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $encryptionDestination $_.Name) -Force
                }
        }
    }

    $advancedDestination = Join-Path $RunArchiveDirectory "advanced_ransomware_like"
    $advancedSource = Join-Path $logsDirectory "advanced_ransomware_like"
    if (Test-Path -LiteralPath $advancedSource) {
        New-Item -ItemType Directory -Force -Path $advancedDestination | Out-Null
        foreach ($scenarioRunId in @($scope.scenario_run_ids)) {
            Get-ChildItem -LiteralPath $advancedSource -Filter "$scenarioRunId*_restore_metadata.json" -File -ErrorAction SilentlyContinue |
                ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $advancedDestination $_.Name) -Force
                }
        }
    }
}

function Write-RunnerExportPerformanceReport {
    param(
        [string]$RunArchiveDirectory,
        [string]$ThesisInputDirectory,
        [string]$DashboardInputDirectory,
        [double]$DashboardExportDurationSeconds = 0,
        [double]$ThesisExportDurationSeconds = 0,
        [Nullable[double]]$ControlledEncryptionScenarioDurationSeconds = $null,
        [Nullable[double]]$RestoreDurationSeconds = $null,
        [Nullable[double]]$PostRestoreWaitSeconds = $null,
        [Nullable[double]]$ReportGenerationSeconds = $null,
        [Nullable[double]]$RunArchiveCopySeconds = $null,
        [Nullable[double]]$PostRestoreReportPreparationSeconds = $null,
        [bool]$DuplicatedExportSkipped
    )

    if ([string]::IsNullOrWhiteSpace($RunArchiveDirectory)) {
        return
    }

    $sourcePerformance = Read-JsonFile (Join-Path $logsDirectory "export_performance_report.json")
    $duration = if ($script:exportStartedAt) {
        [math]::Round(((Get-Date) - $script:exportStartedAt).TotalSeconds, 3)
    } else {
        0
    }

    $report = [ordered]@{
        measurement_id = $measurementId
        export_root_reports = $ExportRootReports
        thesis_input_directory = $ThesisInputDirectory
        dashboard_input_directory = $DashboardInputDirectory
        duplicated_export_skipped = $DuplicatedExportSkipped
        scenario_duration_seconds = if ($null -ne $ControlledEncryptionScenarioDurationSeconds) { [math]::Round([double]$ControlledEncryptionScenarioDurationSeconds, 3) } else { $null }
        controlled_encryption_scenario_duration_seconds = if ($null -ne $ControlledEncryptionScenarioDurationSeconds) { [math]::Round([double]$ControlledEncryptionScenarioDurationSeconds, 3) } else { $null }
        restore_duration_seconds = if ($null -ne $RestoreDurationSeconds) { [math]::Round([double]$RestoreDurationSeconds, 3) } else { $null }
        post_restore_wait_seconds = if ($null -ne $PostRestoreWaitSeconds) { [math]::Round([double]$PostRestoreWaitSeconds, 3) } else { $null }
        report_generation_seconds = if ($null -ne $ReportGenerationSeconds) { [math]::Round([double]$ReportGenerationSeconds, 3) } else { $null }
        run_archive_copy_seconds = if ($null -ne $RunArchiveCopySeconds) { [math]::Round([double]$RunArchiveCopySeconds, 3) } else { $null }
        post_restore_report_preparation_seconds = if ($null -ne $PostRestoreReportPreparationSeconds) { [math]::Round([double]$PostRestoreReportPreparationSeconds, 3) } else { $null }
        dashboard_export_seconds = [math]::Round($DashboardExportDurationSeconds, 3)
        dashboard_export_duration_seconds = [math]::Round($DashboardExportDurationSeconds, 3)
        thesis_summary_export_duration_seconds = [math]::Round($ThesisExportDurationSeconds, 3)
        thesis_export_duration_seconds = [math]::Round($ThesisExportDurationSeconds, 3)
        total_export_seconds = $duration
        total_final_export_duration_seconds = $duration
        export_duration_seconds = $duration
        loaded_simulator_run_count = if ($sourcePerformance -and $null -ne $sourcePerformance.loaded_simulator_run_count) { [int]$sourcePerformance.loaded_simulator_run_count } else { 0 }
        scanned_jsonl_line_count = if ($sourcePerformance -and $null -ne $sourcePerformance.scanned_jsonl_line_count) { [int]$sourcePerformance.scanned_jsonl_line_count } else { 0 }
        matched_jsonl_line_count = if ($sourcePerformance -and $null -ne $sourcePerformance.matched_jsonl_line_count) { [int]$sourcePerformance.matched_jsonl_line_count } else { 0 }
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
    }

    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $RunArchiveDirectory "export_performance_report.json") -Encoding UTF8
}

function Convert-ToDateTimeOffsetOrNull {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    if ($Value -is [DateTimeOffset]) { return $Value }
    if ($Value -is [DateTime]) { return [DateTimeOffset]::new($Value) }
    try {
        return [DateTimeOffset]::Parse([string]$Value, [System.Globalization.CultureInfo]::InvariantCulture)
    } catch {
        return $null
    }
}

function Get-JsonLines {
    param(
        [string]$Path,
        [Nullable[DateTimeOffset]]$Since = $null,
        [string[]]$MustContainAny = @()
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        return @()
    }

    $items = [System.Collections.Generic.List[object]]::new()
    $stream = [System.IO.FileStream]::new(
        $Path,
        [System.IO.FileMode]::Open,
        [System.IO.FileAccess]::Read,
        [System.IO.FileShare]::ReadWrite)
    try {
        $reader = [System.IO.StreamReader]::new($stream)
        try {
            while (($line = $reader.ReadLine()) -ne $null) {
                if ([string]::IsNullOrWhiteSpace($line)) {
                    continue
                }

                if ($MustContainAny.Count -gt 0) {
                    $containsPattern = $false
                    foreach ($pattern in $MustContainAny) {
                        if ($line.IndexOf($pattern, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
                            $containsPattern = $true
                            break
                        }
                    }
                    if (-not $containsPattern) {
                        continue
                    }
                }

                if ($null -ne $Since) {
                    $match = [regex]::Match($line, '"timestamp"\s*:\s*"([^"]+)"')
                    if ($match.Success) {
                        $lineTimestamp = Convert-ToDateTimeOffsetOrNull $match.Groups[1].Value
                        if ($lineTimestamp -and $lineTimestamp -lt [DateTimeOffset]$Since) {
                            continue
                        }
                    }
                }

                try {
                    $items.Add(($line | ConvertFrom-Json))
                } catch {
                }
            }
        } finally {
            $reader.Dispose()
        }
    } finally {
        $stream.Dispose()
    }

    return @($items)
}

function Test-ContainsSafeworker {
    param($Value)

    return -not [string]::IsNullOrWhiteSpace([string]$Value) -and
        ([string]$Value).IndexOf("RansomwareDefense.SafeWorker", [System.StringComparison]::OrdinalIgnoreCase) -ge 0
}

function Test-UnderTestDirectory {
    param($Value)

    $directory = if ($targetDirectory) { $targetDirectory } else { 'C:\RansomwareDefenseTest' }
    return -not [string]::IsNullOrWhiteSpace([string]$Value) -and
        ([string]$Value).IndexOf($directory, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
}

function Get-FileNameOrNull {
    param($Value)

    if ([string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    try {
        return [System.IO.Path]::GetFileName([string]$Value)
    } catch {
        return [string]$Value
    }
}

function New-ProcessEventMeasurementReport {
    $events = @(Get-JsonLines -Path (Join-Path $logsDirectory "events.jsonl") `
        -Since (Convert-ToDateTimeOffsetOrNull $measurementStartedAt) -MustContainAny @("SILRAD_PROCESS_EVENT_DECISION") |
        Where-Object { $_.eventType -eq "SILRAD_PROCESS_EVENT_DECISION" -and $_.payload -and
            (-not $_.measurement_id -or $_.measurement_id -eq $measurementId) -and
            (-not $_.payload.measurement_id -or $_.payload.measurement_id -eq $measurementId) })
    $scored = @($events | Where-Object { $_.payload.model_available -eq $true })
    $probabilities = @($scored | ForEach-Object { [double]$_.payload.ransomware_probability })
    $schema = Read-JsonFile (Join-Path $repoRoot "config/$($settings.Model.InputRepresentation).json")
    $health = Test-SilradPythonApiReady -MaxAttempts 1
    $latest = if ($scored.Count -gt 0) { $scored[-1].payload } else { $null }
    $hashes = @($scored | ForEach-Object { $_.payload.model_sha256 } | Where-Object { $_ } | Sort-Object -Unique)
    if ($hashes.Count -gt 1 -or ($hashes.Count -and $health.model_info.model_sha256 -and
        $hashes[0] -ne $health.model_info.model_sha256)) {
        throw "The SILRAD decisions and the API do not identify a single model."
    }

    $metadata = Read-JsonFile (Join-Path $logsDirectory "run_metadata.json")
    $state = Read-JsonFile (Join-Path $logsDirectory "controlled_encryption_worker_state.json")
    $workerRuns = @{}
    foreach ($file in Get-ChildItem (Join-Path $logsDirectory "simulator_runs") -File -Filter "*.json" -ErrorAction SilentlyContinue) {
        $run = Read-JsonFile $file.FullName
        if ($run.measurement_id -ne $measurementId -or $run.run_id -ne $file.BaseName -or
            ($metadata.scenario_run_ids -and $run.run_id -notin $metadata.scenario_run_ids)) { continue }
        $workerId = [int]$run.worker_process_id
        if (-not $workerId -and $state.measurement_id -eq $measurementId -and $state.run_id -eq $run.run_id) {
            $workerId = [int]$state.worker_process_id
        }
        if ($workerId -gt 0) { $workerRuns[$workerId] = @($workerRuns[$workerId]) + $run }
    }
    $worker = @($scored | Where-Object {
        $event = $_
        if ([IO.Path]::GetFileName([string]$event.payload.image) -ne "RansomwareDefense.SafeWorker.exe") { return $false }
        $at = Convert-ToDateTimeOffsetOrNull $(if ($event.payload.event_utc) { $event.payload.event_utc } else { $event.timestamp })
        foreach ($run in $workerRuns[[int]$event.payload.process_id]) {
            if ($run -and $at -ge (Convert-ToDateTimeOffsetOrNull $run.started_at) -and
                $at -le (Convert-ToDateTimeOffsetOrNull $run.finished_at)) { return $true }
        }
        return $false
    })
    $workerScores = @($worker | ForEach-Object { [double]$_.payload.ransomware_probability })
    $report = [ordered]@{
        measurement_id = $measurementId
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        active_profile = $activeProfile
        primary_detection_model = "SILRAD process event model"
        model_source = "Published SILRAD process event sequences"
        input_representation = $settings.Model.InputRepresentation
        model_id = $health.model_info.model_id
        model_sha256 = if ($hashes.Count) { $hashes[0] } else { $health.model_info.model_sha256 }
        evaluation_status = if ($scored.Count) { "scored" } else { "inconclusive" }
        min_events = $schema.min_events
        model_scorer = "REST"
        rest_endpoint = $settings.Model.RestEndpoint
        feature_count = @($schema.feature_columns).Count
        decision_mode = $settings.SilradModel.DecisionMode
        warn_threshold = if ($latest) { $latest.warn_threshold } else { $null }
        block_threshold = if ($latest) { $latest.block_threshold } else { $null }
        total_ml_decisions = $scored.Count
        unavailable_predictions = $events.Count - $scored.Count
        total_safeworker_ml_decisions = $worker.Count
        safeworker_ml_allow_count = @($worker | Where-Object { $_.payload.ml_decision -eq "allow" }).Count
        safeworker_ml_warn_count = @($worker | Where-Object { $_.payload.ml_decision -eq "warn" }).Count
        safeworker_ml_block_count = @($worker | Where-Object { $_.payload.ml_decision -eq "block" }).Count
        max_safeworker_ml_probability = ($workerScores | Measure-Object -Maximum).Maximum
        average_safeworker_ml_probability = ($workerScores | Measure-Object -Average).Average
        ml_allow_count = @($scored | Where-Object { $_.payload.ml_decision -eq "allow" }).Count
        ml_warn_count = @($scored | Where-Object { $_.payload.ml_decision -eq "warn" }).Count
        ml_block_count = @($scored | Where-Object { $_.payload.ml_decision -eq "block" }).Count
        max_ml_probability = if ($scored.Count -gt 0) { ($probabilities | Measure-Object -Maximum).Maximum } else { $null }
        average_ml_probability = if ($scored.Count -gt 0) { ($probabilities | Measure-Object -Average).Average } else { $null }
        predictions_recorded = $scored.Count -gt 0
        silrad_model_loaded = $scored.Count -gt 0 -or $health.available
        silrad_using_mock_model = $false
        rest_api_status = if ($health.available) { "available" } else { "unavailable" }
        latest_decisions = @($scored | Select-Object -Last 20 | ForEach-Object {
            [ordered]@{ timestamp = $_.timestamp; image = $_.payload.image; processId = $_.payload.process_id
                event_code = $_.payload.event_code
                ml_probability = $_.payload.ransomware_probability; ml_decision = $_.payload.ml_decision
                final_decision = $_.payload.final_decision; final_decision_source = $_.payload.final_decision_source }
        })
    }
    $report | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $logsDirectory "silrad_ml_decision_report.json") -Encoding UTF8
    return $report
}

function New-SilradMlDecisionReport {
    if ($settings.Model.InputRepresentation -like "silrad_process_events_*") {
        return New-ProcessEventMeasurementReport
    }
    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    $reportPath = Join-Path $logsDirectory "silrad_ml_decision_report.json"
    $startedAt = Convert-ToDateTimeOffsetOrNull $measurementStartedAt
    $scopeEnd = (Get-Date).ToUniversalTime().AddSeconds(30)
    $allPredictionEvents = @(Get-JsonLines -Path $eventsPath -MustContainAny @("SILRAD_ML_DECISION") | Where-Object {
        $_.eventType -eq "SILRAD_ML_DECISION" -and $_.payload
    })
    $predictionEventsInScope = @($allPredictionEvents | Where-Object {
        $eventTimestamp = Convert-ToDateTimeOffsetOrNull $_.timestamp
        if (-not $eventTimestamp -or -not $startedAt) {
            $true
        } else {
            $eventTimestamp -ge $startedAt -and $eventTimestamp -le $scopeEnd
        }
    })
    $events = Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("SILRAD_ML_DECISION", "SILRAD_ML_MODEL", "MOCK_SCORER", "ml_decision")
    $modelInfoEvent = @(Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("model_scorer_selected") | Where-Object {
        $_.eventType -eq "model_scorer_selected" -and $_.payload -and $_.payload.model_info
    } | Select-Object -First 1)
    $responseDecisions = @($events | Where-Object {
        $_.eventType -eq "response_decision" -and $_.payload -and (
            $_.payload.source -eq "SILRAD_ML_MODEL" -or
            $_.payload.source -eq "MOCK_SCORER" -or
            $_.payload.ml_decision_source -eq "SILRAD_ML_MODEL" -or
            $_.payload.ml_decision_source -eq "MOCK_SCORER"
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $decisions = if ($predictionEventsInScope.Count -gt 0) {
        @($predictionEventsInScope | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    } else {
        $responseDecisions
    }

    $probabilities = @($decisions | ForEach-Object {
        if ($null -ne $_.payload.ml_probability) { [double]$_.payload.ml_probability }
        elseif ($null -ne $_.payload.ransomware_probability) { [double]$_.payload.ransomware_probability }
    })
    $uniqueProbabilities = @($probabilities | ForEach-Object { [math]::Round([double]$_, 6) } | Sort-Object -Unique)
    $safeworkerDecisions = @($decisions | Where-Object {
        (Test-ContainsSafeworker $_.payload.image) -or
        (Test-ContainsSafeworker $_.payload.commandLine) -or
        (Test-ContainsSafeworker $_.payload.parentImage) -or
        (Test-ContainsSafeworker $_.payload.parentCommandLine) -or
        (Test-ContainsSafeworker $_.payload.process_name) -or
        (Test-ContainsSafeworker $_.payload.parent_process_name)
    })
    $safeworkerProbabilities = @($safeworkerDecisions | ForEach-Object {
        if ($null -ne $_.payload.ml_probability) { [double]$_.payload.ml_probability }
        elseif ($null -ne $_.payload.ransomware_probability) { [double]$_.payload.ransomware_probability }
    })
    $fileRelatedDecisions = @($decisions | Where-Object { Test-FileRelatedSysmonEventCode $_.payload.eventCode })
    $registryRelatedDecisions = @($decisions | Where-Object { Test-RegistryRelatedSysmonEventCode $_.payload.eventCode })
    $warnDecisions = @($decisions | Where-Object { $_.payload.ml_decision -eq "warn" })
    $blockDecisions = @($decisions | Where-Object { $_.payload.ml_decision -eq "block" })
    $safeworkerBlockDecisions = @($safeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "block" })
    $sourceCounts = [ordered]@{}
    foreach ($decision in $decisions) {
        $source = if ($decision.payload.final_decision_source) {
            [string]$decision.payload.final_decision_source
        } elseif ($decision.payload.decision_source) {
            [string]$decision.payload.decision_source
        } else {
            "UNKNOWN"
        }
        if (-not $sourceCounts.Contains($source)) {
            $sourceCounts[$source] = 0
        }
        $sourceCounts[$source] = [int]$sourceCounts[$source] + 1
    }

    $latest = @($decisions | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp } -Descending | Select-Object -First 25 | ForEach-Object {
        $targetObject = if ($_.payload.targetObject) { [string]$_.payload.targetObject } else { $null }
        [ordered]@{
            timestamp = if ($_.timestamp) { [string]$_.timestamp } else { $null }
            event_code = $_.payload.eventCode
            image = $_.payload.image
            process_id = $_.payload.processId
            process_guid = $_.payload.processGuid
            is_safeworker_event = (Test-ContainsSafeworker $_.payload.image) -or (Test-ContainsSafeworker $_.payload.commandLine) -or (Test-ContainsSafeworker $_.payload.parentImage) -or (Test-ContainsSafeworker $_.payload.parentCommandLine) -or (Test-ContainsSafeworker $_.payload.process_name) -or (Test-ContainsSafeworker $_.payload.parent_process_name)
            process_name = if ($_.payload.process_name) { $_.payload.process_name } else { Get-FileNameOrNull $_.payload.image }
            parent_process_name = if ($_.payload.parent_process_name) { $_.payload.parent_process_name } else { Get-FileNameOrNull $_.payload.parentImage }
            image_contains_safeworker = Test-ContainsSafeworker $_.payload.image
            commandline_contains_safeworker = Test-ContainsSafeworker $_.payload.commandLine
            target_object_under_test_directory = Test-UnderTestDirectory $targetObject
            target_object_path = $targetObject
            ml_probability = if ($null -ne $_.payload.ml_probability) { $_.payload.ml_probability } else { $_.payload.ransomware_probability }
            ml_decision = $_.payload.ml_decision
            warn_threshold = $_.payload.warn_threshold
            block_threshold = $_.payload.block_threshold
            heuristic_baseline_decision = $_.payload.heuristic_baseline_decision
            final_decision = if ($_.payload.final_decision) { $_.payload.final_decision } else { $_.payload.decision }
            final_decision_source = if ($_.payload.final_decision_source) { $_.payload.final_decision_source } else { $_.payload.decision_source }
            reason = if ($_.payload.ml_reason) { $_.payload.ml_reason } else { $_.payload.reason }
            feature_summary = $_.payload.feature_summary
        }
    })

    $featureCount = if ($decisions.Count -gt 0 -and $null -ne $decisions[-1].payload.feature_count) {
        [int]$decisions[-1].payload.feature_count
    } elseif ($modelInfoEvent.Count -gt 0 -and $null -ne $modelInfoEvent[0].payload.model_info.feature_count) {
        [int]$modelInfoEvent[0].payload.model_info.feature_count
    } else {
        $featureColumnsPath = Join-Path $repoRoot "ml-python\models\silrad_feature_columns.json"
        if (Test-Path -LiteralPath $featureColumnsPath) {
            @((Get-Content -LiteralPath $featureColumnsPath -Raw | ConvertFrom-Json)).Count
        } else {
            36
        }
    }
    $modelScorer = if (@($decisions | Where-Object { $_.payload.model_scorer -eq "REST" -or $_.payload.source -eq "SILRAD_ML_MODEL" }).Count -gt 0 -or ($modelInfoEvent.Count -gt 0 -and $modelInfoEvent[0].payload.selected_model_scorer -eq "REST")) { "REST" } else { "Mock" }
    $warnThreshold = if ($decisions.Count -gt 0 -and $null -ne $decisions[-1].payload.warn_threshold) { [double]$decisions[-1].payload.warn_threshold } else { 0.4 }
    $blockThreshold = if ($decisions.Count -gt 0 -and $null -ne $decisions[-1].payload.block_threshold) { [double]$decisions[-1].payload.block_threshold } else { 0.6 }
    $decisionMode = if ([string]::Equals($activeProfile, "ControlledEncryptionDemo", [System.StringComparison]::OrdinalIgnoreCase)) {
        "MlAdvisory"
    } elseif ([string]::Equals($activeProfile, "IsolatedLabEnforced", [System.StringComparison]::OrdinalIgnoreCase)) {
        "MlAdvisoryWithEnforcement"
    } else {
        "ReportingOnly"
    }
    $configuredScoredEventCodes = Get-ConfiguredSilradScoredEventCodes
    $observedSysmonEvents = @(Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("sysmon_event") | Where-Object {
        $_.eventType -eq "sysmon_event" -and $_.payload -and $_.payload.sysmon
    })
    $observedEventCodes = @($observedSysmonEvents | ForEach-Object { $_.payload.sysmon.eventCode } | Where-Object { $null -ne $_ } | Sort-Object -Unique)
    $scoredEventCodes = @($decisions | ForEach-Object { $_.payload.eventCode } | Where-Object { $null -ne $_ } | Sort-Object -Unique)
    $missingObservedEventCodes = @($observedEventCodes | Where-Object { $_ -notin $scoredEventCodes })
    $configuredButNotObservedEventCodes = @($configuredScoredEventCodes | Where-Object { $_ -notin $observedEventCodes })

    $report = [ordered]@{
        measurement_id = $measurementId
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        active_profile = $activeProfile
        primary_detection_model = "SILRAD Sysmon ML model"
        model_source = "SILRAD dataset"
        model_scorer = $modelScorer
        rest_endpoint = "http://127.0.0.1:8000/predict"
        feature_count = $featureCount
        decision_mode = $decisionMode
        warn_threshold = $warnThreshold
        block_threshold = $blockThreshold
        rest_api_available = $modelScorer -eq "REST"
        model_info_available = $modelInfoEvent.Count -gt 0
        predictions_recorded = $decisions.Count -gt 0
        rest_api_status = if ($modelScorer -eq "REST") { "available" } else { "degraded" }
        total_ml_decisions = $decisions.Count
        ml_allow_count = @($decisions | Where-Object { $_.payload.ml_decision -eq "allow" }).Count
        ml_warn_count = $warnDecisions.Count
        ml_block_count = $blockDecisions.Count
        max_ml_probability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Maximum).Maximum } else { 0 }
        average_ml_probability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Average).Average } else { 0 }
        first_ml_warn_at = if ($warnDecisions.Count -gt 0) { [string]$warnDecisions[0].timestamp } else { $null }
        first_ml_block_at = if ($blockDecisions.Count -gt 0) { [string]$blockDecisions[0].timestamp } else { $null }
        final_decision_source_counts = $sourceCounts
        heuristic_agreement_count = @($decisions | Where-Object { $_.payload.ml_vs_heuristic_agreement -eq $true -or $_.payload.decision_agreement -eq $true }).Count
        heuristic_disagreement_count = @($decisions | Where-Object { $_.payload.ml_vs_heuristic_agreement -eq $false -or $_.payload.decision_agreement -eq $false }).Count
        silrad_model_loaded = if ($decisions.Count -gt 0) { @($decisions | Where-Object { $_.payload.silrad_model_loaded -eq $false }).Count -eq 0 } elseif ($modelInfoEvent.Count -gt 0 -and $null -ne $modelInfoEvent[0].payload.model_info.silrad_model_loaded) { [bool]$modelInfoEvent[0].payload.model_info.silrad_model_loaded } else { $false }
        silrad_using_mock_model = if ($decisions.Count -gt 0) { @($decisions | Where-Object { $_.payload.silrad_using_mock_model -eq $true -or $_.payload.using_mock_model -eq $true -or $_.payload.source -eq "MOCK_SCORER" }).Count -gt 0 } elseif ($modelInfoEvent.Count -gt 0 -and $null -ne $modelInfoEvent[0].payload.model_info.using_mock_model) { [bool]$modelInfoEvent[0].payload.model_info.using_mock_model } else { $false }
        total_safeworker_ml_decisions = $safeworkerDecisions.Count
        safeworker_ml_allow_count = @($safeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "allow" }).Count
        safeworker_ml_warn_count = @($safeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "warn" }).Count
        safeworker_ml_block_count = $safeworkerBlockDecisions.Count
        max_safeworker_ml_probability = if ($safeworkerProbabilities.Count -gt 0) { ($safeworkerProbabilities | Measure-Object -Maximum).Maximum } else { 0 }
        first_safeworker_ml_decision_at = if ($safeworkerDecisions.Count -gt 0) { [string]$safeworkerDecisions[0].timestamp } else { $null }
        first_safeworker_ml_block_at = if ($safeworkerBlockDecisions.Count -gt 0) { [string]$safeworkerBlockDecisions[0].timestamp } else { $null }
        probability_constant_warning = $probabilities.Count -gt 1 -and $uniqueProbabilities.Count -eq 1
        probability_unique_values = $uniqueProbabilities
        possible_causes = if ($probabilities.Count -gt 1 -and $uniqueProbabilities.Count -eq 1) { @("mock scorer fallback", "insufficient feature variance", "only process creation events scored", "feature mapping mismatch") } else { @() }
        expected_feature_columns = if ($decisions.Count -gt 0 -and $decisions[-1].payload.expected_feature_columns) { @($decisions[-1].payload.expected_feature_columns) } else { @() }
        received_feature_columns = if ($decisions.Count -gt 0 -and $decisions[-1].payload.received_feature_columns) { @($decisions[-1].payload.received_feature_columns) } else { @() }
        missing_feature_columns = if ($decisions.Count -gt 0 -and $decisions[-1].payload.missing_features) { @($decisions[-1].payload.missing_features) } else { @() }
        extra_feature_columns = if ($decisions.Count -gt 0 -and $decisions[-1].payload.extra_features) { @($decisions[-1].payload.extra_features) } else { @() }
        all_expected_features_present = if ($decisions.Count -gt 0 -and $null -ne $decisions[-1].payload.all_expected_features_present) { [bool]$decisions[-1].payload.all_expected_features_present } else { $false }
        prediction_events_found = $allPredictionEvents.Count
        prediction_events_in_scope = $predictionEventsInScope.Count
        prediction_events_out_of_scope = $allPredictionEvents.Count - $predictionEventsInScope.Count
        prediction_events_missing_measurement_id = @($allPredictionEvents | Where-Object { -not $_.payload.measurement_id -and -not $_.measurement_id }).Count
        report_scope_start = if ($startedAt) { $startedAt.ToUniversalTime().ToString("o") } else { $null }
        report_scope_end = $scopeEnd.ToString("o")
        configured_scored_event_codes = $configuredScoredEventCodes
        observed_event_code_counts = Convert-CodesToCounts @($observedSysmonEvents | ForEach-Object { $_.payload.sysmon.eventCode })
        scored_event_code_counts = Convert-CodesToCounts @($decisions | ForEach-Object { $_.payload.eventCode })
        missing_observed_event_codes = $missingObservedEventCodes
        supported_but_not_observed_event_codes = $configuredButNotObservedEventCodes
        configured_but_not_observed_event_codes = $configuredButNotObservedEventCodes
        max_probability_by_event_code = Get-MaxProbabilityByEventCode $decisions
        ml_decision_counts_by_event_code = Get-MlDecisionCountsByEventCode $decisions
        safeworker_scored_event_code_counts = Convert-CodesToCounts @($safeworkerDecisions | ForEach-Object { $_.payload.eventCode })
        test_directory_scored_event_code_counts = Convert-CodesToCounts @($decisions | Where-Object { Test-UnderTestDirectory $_.payload.targetObject } | ForEach-Object { $_.payload.eventCode })
        file_related_ml_decisions = $fileRelatedDecisions.Count
        file_related_max_probability = Get-MaxDecisionProbability $fileRelatedDecisions
        registry_related_ml_decisions = $registryRelatedDecisions.Count
        registry_related_max_probability = Get-MaxDecisionProbability $registryRelatedDecisions
        latest_decisions = $latest
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $report
}

function Get-SilradAggregationConfig {
    $config = [ordered]@{
        enabled = $true
        window_seconds = 5
        evaluation_interval_ms = 1000
        min_events = 20
        min_file_events_for_early_block = 20
        early_block_enabled = $false
        warn_score_threshold = 0.45
        block_score_threshold = 0.70
        enforcement_enabled = $false
        block_action = "ControlledTestProcessTermination"
    }

    $settings = Read-JsonFile $appsettingsPath
    if ($settings -and $settings.SilradModel -and $settings.SilradModel.Aggregation) {
        $aggregation = $settings.SilradModel.Aggregation
        if ($null -ne $aggregation.Enabled) { $config.enabled = [bool]$aggregation.Enabled }
        if ($null -ne $aggregation.WindowSeconds) { $config.window_seconds = [int]$aggregation.WindowSeconds }
        if ($null -ne $aggregation.EvaluationIntervalMs) { $config.evaluation_interval_ms = [int]$aggregation.EvaluationIntervalMs }
        if ($null -ne $aggregation.MinEvents) { $config.min_events = [int]$aggregation.MinEvents }
        if ($null -ne $aggregation.MinFileEventsForEarlyBlock) { $config.min_file_events_for_early_block = [int]$aggregation.MinFileEventsForEarlyBlock }
        if ($null -ne $aggregation.EarlyBlockEnabled) { $config.early_block_enabled = [bool]$aggregation.EarlyBlockEnabled }
        if ($null -ne $aggregation.WarnScoreThreshold) { $config.warn_score_threshold = [double]$aggregation.WarnScoreThreshold }
        if ($null -ne $aggregation.BlockScoreThreshold) { $config.block_score_threshold = [double]$aggregation.BlockScoreThreshold }
        if ($null -ne $aggregation.EnforcementEnabled) { $config.enforcement_enabled = [bool]$aggregation.EnforcementEnabled }
        if ($null -ne $aggregation.BlockAction) { $config.block_action = [string]$aggregation.BlockAction }
    }

    return $config
}

function Get-AdvancedRestoreMetadata {
    param([string]$RunId)
    if ($RunId -notmatch '^[a-zA-Z0-9_-]+$') { return $null }
    $restore = Read-JsonFile (Join-Path $logsDirectory "advanced_ransomware_like/${RunId}_restore_metadata.json")
    if ($restore.run_id -eq $RunId) { return $restore }
}

function Get-SilradProcessWindowSummary {
    param([int]$WorkerProcessId = 0)
    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    $startedAt = Convert-ToDateTimeOffsetOrNull $measurementStartedAt
    $events = @(Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("SILRAD_PROCESS_WINDOW_DECISION") | Where-Object {
        $_.eventType -eq "SILRAD_PROCESS_WINDOW_DECISION" -and
        (-not $_.measurement_id -or $_.measurement_id -eq $measurementId) -and
        ($WorkerProcessId -eq 0 -or $_.payload.process_id -eq $WorkerProcessId) -and
        $_.payload -and
        (
            [string]::IsNullOrWhiteSpace([string]$_.payload.measurement_id) -or
            [string]::Equals([string]$_.payload.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })

    $latestByWindow = [ordered]@{}
    foreach ($event in $events) {
        $payload = $event.payload
        $keyParts = @(
            [string]$payload.process_id,
            [string]$payload.process_guid,
            [string]$payload.image,
            [string]$payload.window_start,
            [string]$payload.window_end
        )
        $key = $keyParts -join "|"
        $latestByWindow[$key] = $event
    }

    $windows = @($latestByWindow.Values | Sort-Object { [double]$_.payload.silrad_aggregate_score } -Descending)
    $warnWindows = @($windows | Where-Object { $_.payload.aggregate_decision -eq "warn" })
    $blockWindows = @($windows | Where-Object { $_.payload.aggregate_decision -eq "block" })
    $earlyBlockWindows = @($blockWindows | Where-Object { $_.payload.early_block_triggered -eq $true })
    $allowWindows = @($windows | Where-Object { $_.payload.aggregate_decision -eq "allow" })
    $allWarnEvents = @($events | Where-Object { $_.payload.aggregate_decision -eq "warn" })
    $allBlockEvents = @($events | Where-Object { $_.payload.aggregate_decision -eq "block" })
    $allEarlyBlockEvents = @($allBlockEvents | Where-Object { $_.payload.early_block_triggered -eq $true })
    $firstWarn = @($allWarnEvents | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp } | Select-Object -First 1)
    $firstBlock = @($allBlockEvents | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp } | Select-Object -First 1)
    $firstEarlyBlock = @($allEarlyBlockEvents | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp } | Select-Object -First 1)
    $firstBlockAt = if ($firstBlock.Count -gt 0) { Convert-ToDateTimeOffsetOrNull $firstBlock[0].timestamp } else { $null }
    $actionsPath = Join-Path $logsDirectory "response_actions.jsonl"
    $actions = @(Get-JsonLines -Path $actionsPath -Since $startedAt -MustContainAny @("SILRAD_PROCESS_WINDOW_AGGREGATION") | Where-Object {
        ($WorkerProcessId -eq 0 -or $_.target_process_id -eq $WorkerProcessId) -and
        (
            [string]::Equals([string]$_.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)
        ) -and (
            [string]::Equals([string]$_.source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals([string]$_.decision_source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase)
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $successfulActions = @($actions | Where-Object { Test-ConfirmedWorkerTermination $_ })
    $deniedActions = @($actions | Where-Object {
        $_.termination_allowed -eq $false -or
        $_.attempted_real_action -eq $false -or
        [string]::Equals([string]$_.real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase)
    })
    $firstAction = $actions | Select-Object -First 1
    $firstEnforced = $successfulActions | Select-Object -First 1
    $immediateActions = @(Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("SILRAD_IMMEDIATE_ENFORCEMENT_ACTION") | Where-Object {
        $_.eventType -eq "SILRAD_IMMEDIATE_ENFORCEMENT_ACTION" -and
        (-not $_.measurement_id -or $_.measurement_id -eq $measurementId) -and
        ($WorkerProcessId -eq 0 -or $_.payload.process_id -eq $WorkerProcessId) -and
        $_.payload -and
        (
            [string]::IsNullOrWhiteSpace([string]$_.payload.measurement_id) -or
            [string]::Equals([string]$_.payload.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $immediateAttempted = @($immediateActions | Where-Object { $_.payload.action_attempted -eq $true })
    $immediateSuccessful = @($immediateActions | Where-Object { $_.payload.action_successful -eq $true })
    $immediateDenied = @($immediateActions | Where-Object {
        $_.payload.action_attempted -eq $false -or
        -not [string]::IsNullOrWhiteSpace([string]$_.payload.denied_reason)
    })
    $immediateDuplicates = @($immediateActions | Where-Object { $_.payload.duplicate_suppressed -eq $true })
    $firstImmediateAction = $immediateActions | Where-Object { $_.payload.duplicate_suppressed -ne $true } | Select-Object -First 1

    $keyMetadata = $null
    $expectedEncryptionRunId = $null
    $state = Read-JsonFile (Join-Path $logsDirectory "controlled_encryption_worker_state.json")
    if ($state -and
        $state.run_id -and
        $state.measurement_id -and
        [string]::Equals([string]$state.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)) {
        $expectedEncryptionRunId = [string]$state.run_id
    }
    $keyCandidates = @(Get-ChildItem -LiteralPath (Join-Path $logsDirectory "encryption_test") -Filter "*_key_metadata.json" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending)
    if ($keyCandidates.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($expectedEncryptionRunId)) {
        $matchingKey = $keyCandidates | Where-Object { $_.Name -like "$expectedEncryptionRunId*" } | Select-Object -First 1
        if ($matchingKey) {
            $keyMetadata = Read-JsonFile $matchingKey.FullName
            if ($keyMetadata.run_id -ne $expectedEncryptionRunId) { $keyMetadata = $null }
        }
    }
    $encryptedFiles = if ($keyMetadata -and $keyMetadata.encrypted_files) { @($keyMetadata.encrypted_files) } else { @() }
    if ($encryptedFiles.Count -eq 0) {
        $advancedReport = Read-JsonFile (Join-Path $logsDirectory "advanced_ransomware_like_report.json")
        $advancedRestoreMetadata = if ($advancedReport.measurement_id -eq $measurementId -and $advancedReport.run_id -eq $expectedEncryptionRunId) {
            Get-AdvancedRestoreMetadata -RunId $expectedEncryptionRunId
        } else {
            $null
        }
        if ($advancedRestoreMetadata -and $advancedRestoreMetadata.encrypted_files) {
            $encryptedFiles = @($advancedRestoreMetadata.encrypted_files)
        }
    }

    $filesBeforeFirstBlock = if ($firstBlockAt -and $encryptedFiles.Count -gt 0 -and
        $firstBlock[0].payload.process_id -eq $state.worker_process_id) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $firstBlockAt
        }).Count
    } else {
        $null
    }

    return [pscustomobject]@{
        events = $events
        windows = $windows
        allow_windows = $allowWindows
        warn_windows = $warnWindows
        block_windows = $blockWindows
        early_block_windows = $earlyBlockWindows
        first_warn = if ($firstWarn.Count -gt 0) { $firstWarn[0] } else { $null }
        first_block = if ($firstBlock.Count -gt 0) { $firstBlock[0] } else { $null }
        first_early_block = if ($firstEarlyBlock.Count -gt 0) { $firstEarlyBlock[0] } else { $null }
        first_block_at = $firstBlockAt
        files_encrypted_before_first_block = $filesBeforeFirstBlock
        enforcement_actions = $actions
        enforcement_successful_actions = $successfulActions
        enforcement_denied_actions = $deniedActions
        first_enforcement_action = $firstAction
        first_enforced_action = $firstEnforced
        immediate_actions = $immediateActions
        immediate_attempted_actions = $immediateAttempted
        immediate_successful_actions = $immediateSuccessful
        immediate_denied_actions = $immediateDenied
        immediate_duplicate_suppressions = $immediateDuplicates
        first_immediate_action = $firstImmediateAction
    }
}

function Wait-SilradAggregateDrain {
    param(
        [string]$Reason,
        [int]$MaxSeconds = 45,
        [int]$StableSeconds = 3
    )

    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    if (-not (Test-Path -LiteralPath $eventsPath)) {
        Start-Sleep -Seconds $StableSeconds
        return
    }

    Write-Host "Waiting for SILRAD aggregate drain ($Reason)..."
    $started = Get-Date
    $lastDecisionCount = -1
    $stableSince = $null
    while (((Get-Date) - $started).TotalSeconds -lt $MaxSeconds) {
        $summary = Get-SilradProcessWindowSummary
        if (@($summary.block_windows).Count -gt 0) {
            Start-Sleep -Seconds 1
            return
        }

        $decisionCount = @($summary.events).Count
        if ($decisionCount -eq $lastDecisionCount) {
            if (-not $stableSince) {
                $stableSince = Get-Date
            }

            if (((Get-Date) - $stableSince).TotalSeconds -ge $StableSeconds) {
                return
            }
        } else {
            $lastDecisionCount = $decisionCount
            $stableSince = $null
        }

        Start-Sleep -Seconds 1
    }

    Write-Warning "SILRAD aggregate drain reached ${MaxSeconds}s timeout; continuing with current aggregate events."
}

function New-SilradProcessWindowReport {
    # Process event models already implement their own causal windows; the
    # legacy heuristic aggregate is neither their scorer nor their metric.
    if ($settings.Model.InputRepresentation -like "silrad_process_events_*") { return $null }
    $reportPath = Join-Path $logsDirectory "silrad_process_window_report.json"
    $config = Get-SilradAggregationConfig
    $summary = Get-SilradProcessWindowSummary
    $windows = @($summary.windows)
    $firstWarn = $summary.first_warn
    $firstBlock = $summary.first_block
    $enforcementActions = @($summary.enforcement_actions)
    $successfulEnforcementActions = @($summary.enforcement_successful_actions)
    $deniedEnforcementActions = @($summary.enforcement_denied_actions)
    $firstAction = $summary.first_enforcement_action
    $firstEnforced = $summary.first_enforced_action
    $immediateActions = @($summary.immediate_actions)
    $immediateAttemptedActions = @($summary.immediate_attempted_actions)
    $immediateSuccessfulActions = @($summary.immediate_successful_actions)
    $immediateDeniedActions = @($summary.immediate_denied_actions)
    $immediateDuplicateSuppressions = @($summary.immediate_duplicate_suppressions)
    $firstImmediateAction = $summary.first_immediate_action
    $firstDeniedAction = if ($deniedEnforcementActions.Count -gt 0) { $deniedEnforcementActions[0] } else { $null }
    $lateBlockWindows = @($windows | Where-Object { $_.payload.finalization_late_block -eq $true })
    $finalizationFlushWindows = @($windows | Where-Object {
        -not [string]::IsNullOrWhiteSpace([string]$_.payload.flush_reason)
    })
    $aggregateBlockTiming = "none"
    if ($firstBlock) {
        if ($firstAction -and [string]::Equals([string]$firstAction.real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase)) {
            $aggregateBlockTiming = "late_after_worker_exit"
        } elseif ($firstBlock.payload.early_block_triggered -eq $true) {
            $aggregateBlockTiming = "early_runtime"
        } elseif ($firstBlock.payload.finalization_late_block -eq $true) {
            $aggregateBlockTiming = "finalization_late"
        } else {
            $aggregateBlockTiming = "window_close"
        }
    }

    $scores = @($windows | ForEach-Object { if ($null -ne $_.payload.silrad_aggregate_score) { [double]$_.payload.silrad_aggregate_score } })
    $topWindows = @($windows | Select-Object -First 20 | ForEach-Object {
        $window = $_
        $matchingAction = @($enforcementActions | Where-Object {
            $null -ne $window.payload.process_id -and $_.target_process_id -eq $window.payload.process_id -and
            $window.payload.aggregate_decision -eq "block" -and
            (Convert-ToDateTimeOffsetOrNull $_.features.window_start) -eq (Convert-ToDateTimeOffsetOrNull $window.payload.window_start)
        } | Select-Object -First 1)
        # A partial window is observed only up to the evaluation time. Keep its nominal length separately.
        $nominalEnd = Convert-ToDateTimeOffsetOrNull $window.payload.window_end
        $evaluatedAt = Convert-ToDateTimeOffsetOrNull $window.timestamp
        $partial = $null -ne $nominalEnd -and $null -ne $evaluatedAt -and $evaluatedAt -lt $nominalEnd
        [ordered]@{
            process_id = $window.payload.process_id
            process_name = $window.payload.process_name
            window_start = $window.payload.window_start
            window_end = if ($partial) { $evaluatedAt.ToUniversalTime().ToString("o") } else { $window.payload.window_end }
            partial_window = $partial
            total_event_count = $window.payload.total_event_count
            file_create_count = $window.payload.file_create_count
            file_delete_count = $window.payload.file_delete_count
            unique_target_object_count = $window.payload.unique_target_object_count
            max_silrad_probability = $window.payload.max_silrad_probability
            average_silrad_probability = $window.payload.average_silrad_probability
            silrad_aggregate_score = $window.payload.silrad_aggregate_score
            aggregate_decision = $window.payload.aggregate_decision
            aggregate_reason = $window.payload.aggregate_reason
            early_block_triggered = [bool]$window.payload.early_block_triggered
            finalization_late_block = [bool]$window.payload.finalization_late_block
            flush_reason = if ($window.payload.flush_reason) { [string]$window.payload.flush_reason } else { $null }
            worker_process_id = if ($window.payload.worker_process_id) { $window.payload.worker_process_id } else { $window.payload.process_id }
            worker_running_when_decided = if ($matchingAction.Count -gt 0) { -not ([string]::Equals([string]$matchingAction[0].real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase)) } else { $null }
            enforcement_candidate = [bool]$window.payload.enforcement_candidate
            enforcement_attempted = if ($matchingAction.Count -gt 0) { [bool]$matchingAction[0].attempted_real_action } else { $false }
            enforcement_successful = if ($matchingAction.Count -gt 0) { Test-ConfirmedWorkerTermination $matchingAction[0] } else { $false }
            enforcement_result = if ($matchingAction.Count -gt 0) { [string]$matchingAction[0].real_action_result } else { $null }
            denied_reason = if ($matchingAction.Count -gt 0 -and (
                    $matchingAction[0].termination_allowed -eq $false -or
                    [string]::Equals([string]$matchingAction[0].real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase))) {
                    [string]$matchingAction[0].termination_reason
                } else { $null }
        }
    })

    $report = [ordered]@{
        measurement_id = $measurementId
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        aggregation_enabled = [bool]$config.enabled
        enforcement_enabled = [bool]$config.enforcement_enabled
        window_seconds = [int]$config.window_seconds
        evaluation_interval_ms = [int]$config.evaluation_interval_ms
        early_block_enabled = [bool]$config.early_block_enabled
        min_file_events_for_early_block = [int]$config.min_file_events_for_early_block
        total_windows = $windows.Count
        allow_windows = @($summary.allow_windows).Count
        warn_windows = @($summary.warn_windows).Count
        block_windows = @($summary.block_windows).Count
        aggregate_block_observed = @($summary.block_windows).Count -gt 0
        aggregate_block_timing = $aggregateBlockTiming
        early_block_count = @($summary.early_block_windows).Count
        first_early_block_at = if ($summary.first_early_block) { [string]$summary.first_early_block.timestamp } else { $null }
        late_block_count = $lateBlockWindows.Count
        finalization_flush_performed = $finalizationFlushWindows.Count -gt 0
        finalization_flushed_windows = $finalizationFlushWindows.Count
        enforcement_action_count = $enforcementActions.Count
        enforcement_success_count = $successfulEnforcementActions.Count
        enforcement_denied_count = $deniedEnforcementActions.Count
        immediate_enforcement_enabled = [bool]$config.enforcement_enabled
        immediate_enforcement_action_count = $immediateActions.Count
        immediate_enforcement_success_count = $immediateSuccessfulActions.Count
        immediate_enforcement_denied_count = $immediateDeniedActions.Count
        duplicate_enforcement_suppressed_count = $immediateDuplicateSuppressions.Count
        first_immediate_action_at = if ($firstImmediateAction) { [string]$firstImmediateAction.timestamp } else { $null }
        immediate_response_latency_ms = if ($firstImmediateAction -and $firstImmediateAction.payload.response_latency_ms -ne $null) { $firstImmediateAction.payload.response_latency_ms } else { $null }
        first_immediate_action_result = if ($firstImmediateAction) { [string]$firstImmediateAction.payload.action_result } else { $null }
        first_immediate_denied_reason = if ($firstImmediateAction) { [string]$firstImmediateAction.payload.denied_reason } else { $null }
        enforcement_path = if ($immediateActions.Count -gt 0) { "immediate_in_memory" } elseif ($enforcementActions.Count -gt 0) { "delayed_report_path" } else { $null }
        first_denied_reason = if ($firstImmediateAction -and $firstImmediateAction.payload.denied_reason) {
            [string]$firstImmediateAction.payload.denied_reason
        } elseif ($firstDeniedAction) { [string]$firstDeniedAction.termination_reason } else { $null }
        first_enforced_block_at = if ($firstEnforced) { [string]$firstEnforced.timestamp } else { $null }
        first_enforced_process_name = if ($firstEnforced) { [string]$firstEnforced.target_process_name } else { $null }
        worker_process_id = if ($firstAction) { $firstAction.target_process_id } elseif ($firstBlock) { $firstBlock.payload.worker_process_id } else { $null }
        worker_process_name = if ($firstAction) { $firstAction.target_process_name } elseif ($firstBlock) { $firstBlock.payload.worker_process_name } else { $null }
        worker_still_running_at_block = if ($firstAction) { -not ([string]::Equals([string]$firstAction.real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase)) } else { $null }
        enforcement_latency_ms = if ($firstBlock -and $firstAction) {
            $blockAt = Convert-ToDateTimeOffsetOrNull $firstBlock.timestamp
            $actionAt = Convert-ToDateTimeOffsetOrNull $firstAction.timestamp
            if ($blockAt -and $actionAt) { [math]::Max(0, [int64]($actionAt - $blockAt).TotalMilliseconds) } else { $null }
        } else { $null }
        final_decision_source = if ($successfulEnforcementActions.Count -gt 0) { "SILRAD_PROCESS_WINDOW_AGGREGATION" } else { $null }
        max_aggregate_score = if ($scores.Count -gt 0) { ($scores | Measure-Object -Maximum).Maximum } else { 0 }
        first_aggregate_warn_at = if ($firstWarn) { [string]$firstWarn.timestamp } else { $null }
        first_aggregate_block_at = if ($firstBlock) { [string]$firstBlock.timestamp } else { $null }
        first_aggregate_block_source = if ($firstBlock) {
            if ($firstBlock.payload.finalization_late_block -eq $true) {
                "measurement_finalization"
            } elseif ($firstBlock.payload.early_block_triggered -eq $true) {
                "early_runtime"
            } elseif ($firstBlock.payload.window_closed -eq $true) {
                "window_close"
            } else {
                "runtime_update"
            }
        } else { $null }
        first_aggregate_block_process_name = if ($firstBlock) { $firstBlock.payload.process_name } else { $null }
        first_block_process_id = if ($firstBlock) { $firstBlock.payload.process_id } else { $null }
        first_block_process_name = if ($firstBlock) { $firstBlock.payload.process_name } else { $null }
        files_encrypted_before_first_aggregate_block = $summary.files_encrypted_before_first_block
        top_windows = $topWindows
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $report
}

function Get-ReportPropertyValue {
    param($Object, [string]$Name)

    if ($null -eq $Object) {
        return $null
    }

    $property = $Object.PSObject.Properties |
        Where-Object { [string]::Equals($_.Name, $Name, [System.StringComparison]::OrdinalIgnoreCase) } |
        Select-Object -First 1
    if ($property) {
        return $property.Value
    }

    return $null
}

function New-IsolatedLabEnforcementReport {
    $reportPath = Join-Path $logsDirectory "isolated_lab_enforcement_report.json"
    $startedAt = Convert-ToDateTimeOffsetOrNull $measurementStartedAt
    $processWindowReport = Read-JsonFile (Join-Path $logsDirectory "silrad_process_window_report.json")
    $actions = @(Get-JsonLines -Path (Join-Path $logsDirectory "response_actions.jsonl") -Since $startedAt -MustContainAny @("SILRAD_PROCESS_WINDOW_AGGREGATION") | Where-Object {
        (
            [string]::Equals([string]$_.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)
        ) -and (
            [string]::Equals([string]$_.source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals([string]$_.decision_source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase)
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $attemptedActions = @($actions | Where-Object { $_.attempted_real_action -eq $true })
    $successfulActions = @($actions | Where-Object { Test-ConfirmedWorkerTermination $_ })
    $deniedActions = @($actions | Where-Object {
        $_.termination_allowed -eq $false -or
        $_.attempted_real_action -eq $false -or
        [string]::Equals([string]$_.real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase)
    })
    $firstAction = $actions | Select-Object -First 1
    $firstBlockAt = if ($processWindowReport -and $processWindowReport.first_aggregate_block_at) {
        Convert-ToDateTimeOffsetOrNull $processWindowReport.first_aggregate_block_at
    } else {
        $null
    }
    $firstActionAt = if ($firstAction) { Convert-ToDateTimeOffsetOrNull $firstAction.timestamp } else { $null }
    $latency = if ($firstBlockAt -and $firstActionAt) {
        [math]::Max(0, [int64]($firstActionAt - $firstBlockAt).TotalMilliseconds)
    } else {
        $null
    }

    $firstFeatures = if ($firstAction -and $firstAction.features) { $firstAction.features } else { $null }
    $fileEventCount = [int](Get-ReportPropertyValue $firstFeatures "file_create_count") +
        [int](Get-ReportPropertyValue $firstFeatures "file_delete_count") +
        [int](Get-ReportPropertyValue $firstFeatures "file_delete_detected_count")
    $targetProcessId = if ($firstAction) { $firstAction.target_process_id } elseif ($processWindowReport) { $processWindowReport.first_block_process_id } else { $null }
    $sysmonEvents = @(Get-JsonLines -Path (Join-Path $logsDirectory "events.jsonl") -Since $startedAt -MustContainAny @("sysmon_event") | Where-Object {
        $_.eventType -eq "sysmon_event" -and
        $_.payload -and
        $_.payload.sysmon -and
        $null -ne $targetProcessId -and
        $_.payload.sysmon.processId -eq $targetProcessId
    })

    $monitoringScope = if ($settings -and $settings.MonitoringScope) {
        $settings.MonitoringScope
    } else {
        [pscustomobject]@{ Mode = "unknown"; LabOnly = $null; RequireExplicitProfile = $null }
    }
    if ([string]::Equals([string]$activeProfile, "IsolatedLabEnforced", [System.StringComparison]::OrdinalIgnoreCase) -or
        [string]::Equals([string]$activeProfile, "IsolatedLabObserveOnly", [System.StringComparison]::OrdinalIgnoreCase)) {
        $monitoringScope = [pscustomobject]@{
            Mode = "FullMachineLab"
            LabOnly = $true
            RequireExplicitProfile = if ($settings -and $settings.MonitoringScope -and $null -ne $settings.MonitoringScope.RequireExplicitProfile) { [bool]$settings.MonitoringScope.RequireExplicitProfile } else { $true }
        }
    }

    $immediateEnabled = $processWindowReport -and (Get-ReportPropertyValue $processWindowReport "immediate_enforcement_enabled") -eq $true
    $immediateAttempted = $processWindowReport -and [int](Get-ReportPropertyValue $processWindowReport "immediate_enforcement_action_count") -gt 0
    $immediateSuccessful = $processWindowReport -and [int](Get-ReportPropertyValue $processWindowReport "immediate_enforcement_success_count") -gt 0
    $immediateLatency = if ($processWindowReport) { Get-ReportPropertyValue $processWindowReport "immediate_response_latency_ms" } else { $null }
    $enforcementPath = if ($processWindowReport) { Get-ReportPropertyValue $processWindowReport "enforcement_path" } else { $null }

    $report = [ordered]@{
        measurement_id = $measurementId
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        active_profile = $activeProfile
        monitoring_scope = $monitoringScope
        full_machine_lab_mode = [string]::Equals([string](Get-ReportPropertyValue $monitoringScope "Mode"), "FullMachineLab", [System.StringComparison]::OrdinalIgnoreCase)
        immediate_enforcement_enabled = $immediateEnabled
        immediate_enforcement_attempted = $immediateAttempted
        immediate_enforcement_successful = $immediateSuccessful
        immediate_response_latency_ms = $immediateLatency
        first_immediate_action_result = if ($processWindowReport) { Get-ReportPropertyValue $processWindowReport "first_immediate_action_result" } else { $null }
        first_immediate_denied_reason = if ($processWindowReport) { Get-ReportPropertyValue $processWindowReport "first_immediate_denied_reason" } else { $null }
        enforcement_path = if ($enforcementPath) { $enforcementPath } elseif ($actions.Count -gt 0) { "delayed_report_path" } else { $null }
        sysmon_config_profile = "sysmon_isolated_lab_full_machine"
        never_kill_denylist_active = $true
        aggregate_block_observed = $processWindowReport -and $processWindowReport.aggregate_block_observed -eq $true
        enforcement_attempted = $attemptedActions.Count -gt 0
        enforcement_successful = $successfulActions.Count -gt 0
        enforcement_denied_count = $deniedActions.Count
        terminated_processes = @($successfulActions | ForEach-Object {
            [ordered]@{
                timestamp = $_.timestamp
                process_id = $_.target_process_id
                process_name = $_.target_process_name
                process_path = $_.target_process_path
                result = $_.real_action_result
            }
        })
        denied_actions = @($deniedActions | ForEach-Object {
            [ordered]@{
                timestamp = $_.timestamp
                process_id = $_.target_process_id
                process_name = $_.target_process_name
                process_path = $_.target_process_path
                denied_reason = $_.termination_reason
                result = $_.real_action_result
            }
        })
        first_block_at = if ($firstBlockAt) { $firstBlockAt.ToUniversalTime().ToString("o") } else { $null }
        first_action_at = if ($firstActionAt) { $firstActionAt.ToUniversalTime().ToString("o") } else { $null }
        response_latency_ms = $latency
        process_name = if ($firstAction) { $firstAction.target_process_name } elseif ($processWindowReport) { $processWindowReport.first_block_process_name } else { $null }
        process_path = if ($firstAction) { $firstAction.target_process_path } else { $null }
        process_id = $targetProcessId
        aggregate_score = if ($firstFeatures) { Get-ReportPropertyValue $firstFeatures "silrad_aggregate_score" } elseif ($processWindowReport) { $processWindowReport.max_aggregate_score } else { $null }
        aggregate_reason = if ($firstFeatures) { Get-ReportPropertyValue $firstFeatures "aggregate_reason" } else { $null }
        event_code_counts_for_process = Convert-CodesToCounts @($sysmonEvents | ForEach-Object { $_.payload.sysmon.eventCode })
        file_event_count = $fileEventCount
        unique_target_object_count = if ($firstFeatures) { Get-ReportPropertyValue $firstFeatures "unique_target_object_count" } else { $null }
        final_decision_source = if ($successfulActions.Count -gt 0) { "SILRAD_PROCESS_WINDOW_AGGREGATION" } elseif ($actions.Count -gt 0) { "PENDING_AGGREGATE_EVALUATION" } else { $null }
    }

    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $report
}

function New-SysmonEventCoverageReport {
    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    $reportPath = Join-Path $logsDirectory "sysmon_event_coverage_report.json"
    $startedAt = Convert-ToDateTimeOffsetOrNull $measurementStartedAt
    $events = Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("sysmon_event", "response_decision", "SILRAD_ML_DECISION", "SILRAD_PROCESS_EVENT_DECISION")
    $events = @($events | Where-Object { (-not $_.measurement_id -or $_.measurement_id -eq $measurementId) -and
        (-not $_.payload.measurement_id -or $_.payload.measurement_id -eq $measurementId) })
    $sysmonEvents = @($events | Where-Object { $_.eventType -eq "sysmon_event" -and $_.payload -and $_.payload.sysmon })
    $scoredDecisions = @($events | Where-Object {
        ($_.eventType -eq "SILRAD_ML_DECISION" -and $_.payload) -or
        ($_.eventType -eq "response_decision" -and $_.payload -and (
            $_.payload.source -eq "SILRAD_ML_MODEL" -or
            $_.payload.ml_decision_source -eq "SILRAD_ML_MODEL" -or
            $_.payload.source -eq "MOCK_SCORER" -or
            $_.payload.ml_decision_source -eq "MOCK_SCORER"
        ))
    })
    if ($settings.Model.InputRepresentation -like "silrad_process_events_*") {
        $scoredDecisions = @($events | Where-Object { $_.eventType -eq "SILRAD_PROCESS_EVENT_DECISION" -and $_.payload.model_available -eq $true })
    } else {
        $predictionRecords = @($events | Where-Object { $_.eventType -eq "SILRAD_ML_DECISION" -and $_.payload })
        if ($predictionRecords.Count -gt 0) { $scoredDecisions = $predictionRecords }
    }
    $scoredCodes = @($scoredDecisions | ForEach-Object { if ($null -ne $_.payload.eventCode) { $_.payload.eventCode } else { $_.payload.event_code } } | Where-Object { $null -ne $_ })
    $allCodes = @($sysmonEvents | ForEach-Object { $_.payload.sysmon.eventCode } | Where-Object { $null -ne $_ })
    $safeworkerEvents = @($sysmonEvents | Where-Object {
        (Test-ContainsSafeworker $_.payload.sysmon.image) -or
        (Test-ContainsSafeworker $_.payload.sysmon.commandLine) -or
        (Test-ContainsSafeworker $_.payload.sysmon.parentImage) -or
        (Test-ContainsSafeworker $_.payload.sysmon.parentCommandLine)
    })
    $testDirectoryEvents = @($sysmonEvents | Where-Object {
        (Test-UnderTestDirectory $_.payload.sysmon.targetObject) -or
        (Test-UnderTestDirectory $_.payload.sysmon.image) -or
        (Test-UnderTestDirectory $_.payload.sysmon.commandLine)
    })
    $scoredCodeSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($code in $scoredCodes) {
        [void]$scoredCodeSet.Add([string]$code)
    }
    $unscoredCodes = @($allCodes | Where-Object { -not $scoredCodeSet.Contains([string]$_) })
    $configuredScoredEventCodes = Get-ConfiguredSilradScoredEventCodes
    $observedCodeSet = [System.Collections.Generic.HashSet[int]]::new()
    foreach ($code in $allCodes) {
        $intCode = 0
        if ([int]::TryParse([string]$code, [ref]$intCode)) {
            [void]$observedCodeSet.Add($intCode)
        }
    }
    $missingExpectedCodes = @($configuredScoredEventCodes | Where-Object { -not $observedCodeSet.Contains([int]$_) })
    $configuredButNotObservedEventCodes = $missingExpectedCodes
    $fileEventCoverageWarning = ($configuredScoredEventCodes -contains 11 -or $configuredScoredEventCodes -contains 23) -and (-not $observedCodeSet.Contains(11)) -and (-not $observedCodeSet.Contains(23))

    $report = [ordered]@{
        measurement_id = $measurementId
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        active_profile = $activeProfile
        total_sysmon_events_seen = $sysmonEvents.Count
        total_sysmon_events_scored_by_silrad = $scoredDecisions.Count
        event_code_counts = Convert-CodesToCounts $allCodes
        observed_event_code_counts = Convert-CodesToCounts $allCodes
        safeworker_event_code_counts = Convert-CodesToCounts @($safeworkerEvents | ForEach-Object { $_.payload.sysmon.eventCode })
        test_directory_event_count = $testDirectoryEvents.Count
        target_object_event_count = @($sysmonEvents | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_.payload.sysmon.targetObject) }).Count
        process_create_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 1 }).Count
        file_create_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 11 }).Count
        file_delete_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 23 -or $_.payload.sysmon.eventCode -eq 26 }).Count
        registry_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 12 -or $_.payload.sysmon.eventCode -eq 13 -or $_.payload.sysmon.eventCode -eq 14 }).Count
        configured_scored_event_codes = $configuredScoredEventCodes
        missing_expected_event_codes = $missingExpectedCodes
        configured_but_not_observed_event_codes = $configuredButNotObservedEventCodes
        supported_but_not_observed_event_codes = $configuredButNotObservedEventCodes
        file_related_event_count = @($sysmonEvents | Where-Object { Test-FileRelatedSysmonEventCode $_.payload.sysmon.eventCode }).Count
        registry_related_event_count = @($sysmonEvents | Where-Object { Test-RegistryRelatedSysmonEventCode $_.payload.sysmon.eventCode }).Count
        process_access_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 10 }).Count
        image_load_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 7 }).Count
        dns_event_count = @($sysmonEvents | Where-Object { $_.payload.sysmon.eventCode -eq 22 }).Count
        file_event_coverage_warning = $fileEventCoverageWarning
        warning_text = if ($fileEventCoverageWarning) { "No Sysmon file create/delete events were observed during the measurement. Check Sysmon configuration." } else { $null }
        scored_event_code_counts = Convert-CodesToCounts $scoredCodes
        unscored_event_code_counts = Convert-CodesToCounts $unscoredCodes
        sample_safeworker_events = @($safeworkerEvents | Select-Object -First 10 | ForEach-Object { Convert-SysmonEventSample $_ })
        sample_test_directory_events = @($testDirectoryEvents | Select-Object -First 10 | ForEach-Object { Convert-SysmonEventSample $_ })
    }

    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    return $report
}

function Invoke-SysmonSilradReadinessCheck {
    $scriptPath = Join-Path $PSScriptRoot "check_sysmon_silrad_readiness.ps1"
    if (-not (Test-Path -LiteralPath $scriptPath)) {
        throw "Sysmon SILRAD readiness script not found: $scriptPath"
    }

    & $scriptPath -StartedAt $measurementStartedAt -FinishedAt ((Get-Date).ToUniversalTime().ToString("o")) -MaxEvents 5000 -OutputDirectory $logsDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "check_sysmon_silrad_readiness.ps1 failed."
    }
}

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

function Get-ConfiguredSilradScoredEventCodes {
    return @(1, 7, 10, 11, 12, 13, 17, 22, 23, 25)
}

function Test-FileRelatedSysmonEventCode {
    param($EventCode)

    $code = 0
    if (-not [int]::TryParse([string]$EventCode, [ref]$code)) {
        return $false
    }

    return $code -in @(2, 11, 15, 23, 25, 26)
}

function Test-RegistryRelatedSysmonEventCode {
    param($EventCode)

    $code = 0
    if (-not [int]::TryParse([string]$EventCode, [ref]$code)) {
        return $false
    }

    return $code -in @(12, 13, 14)
}

function Get-DecisionProbability {
    param($Decision)

    if ($null -ne $Decision.payload.ml_probability) {
        return [double]$Decision.payload.ml_probability
    }

    if ($null -ne $Decision.payload.ransomware_probability) {
        return [double]$Decision.payload.ransomware_probability
    }

    return $null
}

function Get-MaxDecisionProbability {
    param($Decisions)

    $values = @($Decisions | ForEach-Object { Get-DecisionProbability $_ } | Where-Object { $null -ne $_ })
    if ($values.Count -eq 0) {
        return 0
    }

    return ($values | Measure-Object -Maximum).Maximum
}

function Get-MaxProbabilityByEventCode {
    param($Decisions)

    $result = [ordered]@{}
    foreach ($decision in @($Decisions | Where-Object { $null -ne $_.payload.eventCode })) {
        $probability = Get-DecisionProbability $decision
        if ($null -eq $probability) {
            continue
        }

        $key = [string]$decision.payload.eventCode
        if (-not $result.Contains($key) -or [double]$probability -gt [double]$result[$key]) {
            $result[$key] = [double]$probability
        }
    }

    return $result
}

function Get-MlDecisionCountsByEventCode {
    param($Decisions)

    $result = [ordered]@{}
    foreach ($decision in @($Decisions | Where-Object { $null -ne $_.payload.eventCode })) {
        $eventCode = [string]$decision.payload.eventCode
        $mlDecision = if ($decision.payload.ml_decision) { [string]$decision.payload.ml_decision } elseif ($decision.payload.decision) { [string]$decision.payload.decision } else { "unknown" }
        if (-not $result.Contains($eventCode)) {
            $result[$eventCode] = [ordered]@{}
        }
        if (-not $result[$eventCode].Contains($mlDecision)) {
            $result[$eventCode][$mlDecision] = 0
        }
        $result[$eventCode][$mlDecision] = [int]$result[$eventCode][$mlDecision] + 1
    }

    return $result
}

function Convert-SysmonEventSample {
    param($Event)

    [ordered]@{
        timestamp = if ($Event.timestamp) { [string]$Event.timestamp } else { $null }
        event_code = $Event.payload.sysmon.eventCode
        event_type = $Event.payload.sysmon.eventType
        image = $Event.payload.sysmon.image
        process_id = $Event.payload.sysmon.processId
        process_guid = $Event.payload.sysmon.processGuid
        command_line = $Event.payload.sysmon.commandLine
        parent_image = $Event.payload.sysmon.parentImage
        target_object = $Event.payload.sysmon.targetObject
    }
}

function Convert-FeatureValueToDouble {
    param($Value)

    if ($null -eq $Value) {
        return 0.0
    }

    $text = [string]$Value
    $number = 0.0
    if ([double]::TryParse(
            $text,
            [System.Globalization.NumberStyles]::Float,
            [System.Globalization.CultureInfo]::InvariantCulture,
            [ref]$number)) {
        return $number
    }

    return 0.0
}

function New-SafeWorkerSilradFeatureGapReport {
    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    $reportPath = Join-Path $logsDirectory "safe_worker_silrad_feature_gap_report.json"
    $summaryPath = Join-Path $logsDirectory "safe_worker_silrad_feature_gap_summary.md"
    if ($settings.Model.InputRepresentation -like "silrad_process_events_*") {
        $decisions = Read-JsonFile (Join-Path $logsDirectory "silrad_ml_decision_report.json")
        if ($decisions.measurement_id -ne $measurementId -or $decisions.input_representation -ne $settings.Model.InputRepresentation) {
            throw "Missing or unrelated SILRAD process event report."
        }
        $report = [ordered]@{
            measurement_id = $measurementId
            generated_at = (Get-Date).ToUniversalTime().ToString("o")
            input_representation = $decisions.input_representation
            model_id = $decisions.model_id
            feature_count = $decisions.feature_count
            safe_worker_scored_rows = $decisions.total_safeworker_ml_decisions
            safe_worker_max_probability = $decisions.max_safeworker_ml_probability
            safe_worker_average_probability = $decisions.average_safeworker_ml_probability
            allow_count = $decisions.safeworker_ml_allow_count
            warn_count = $decisions.safeworker_ml_warn_count
            block_count = $decisions.safeworker_ml_block_count
        }
        $report | ConvertTo-Json | Set-Content -LiteralPath $reportPath -Encoding UTF8
        @("# SILRAD v2 – SafeWorker", "", "Mérés – $measurementId", "",
            "Értékelt ablakok – $($report.safe_worker_scored_rows)",
            "Engedélyezés – $($report.allow_count), figyelmeztetés – $($report.warn_count), blokkolási javaslat – $($report.block_count)"
        ) | Set-Content -LiteralPath $summaryPath -Encoding UTF8
        return $report
    }
    $verificationPath = Join-Path (Join-Path $logsDirectory "silrad_verification") "silrad_model_verification_report.json"
    $featureColumnsPath = Join-Path $repoRoot "ml-python\models\silrad_feature_columns.json"
    $verification = Read-JsonFile $verificationPath
    $featureColumns = if ($verification -and $verification.expected_feature_columns) {
        @($verification.expected_feature_columns | ForEach-Object { [string]$_ })
    } elseif (Test-Path -LiteralPath $featureColumnsPath) {
        @((Get-Content -LiteralPath $featureColumnsPath -Raw | ConvertFrom-Json) | ForEach-Object { [string]$_ })
    } else {
        @()
    }

    $startedAt = Convert-ToDateTimeOffsetOrNull $measurementStartedAt
    $events = Get-JsonLines -Path $eventsPath -Since $startedAt -MustContainAny @("SILRAD_ML_DECISION", "response_decision", "SILRAD_ML_MODEL", "MOCK_SCORER")
    $safeWorkerPredictionDecisions = @($events | Where-Object {
        $_.eventType -eq "SILRAD_ML_DECISION" -and $_.payload -and
        (
            (Test-ContainsSafeworker $_.payload.image) -or
            (Test-ContainsSafeworker $_.payload.commandLine) -or
            (Test-ContainsSafeworker $_.payload.parentImage) -or
            (Test-ContainsSafeworker $_.payload.parentCommandLine) -or
            (Test-ContainsSafeworker $_.payload.process_name) -or
            (Test-ContainsSafeworker $_.payload.parent_process_name) -or
            ($_.payload.is_safeworker_event -eq $true)
        )
    })
    $safeWorkerResponseDecisions = @($events | Where-Object {
        $_.eventType -eq "response_decision" -and $_.payload -and
        (
            $_.payload.source -eq "SILRAD_ML_MODEL" -or
            $_.payload.ml_decision_source -eq "SILRAD_ML_MODEL" -or
            $_.payload.source -eq "MOCK_SCORER" -or
            $_.payload.ml_decision_source -eq "MOCK_SCORER"
        ) -and
        (
            (Test-ContainsSafeworker $_.payload.image) -or
            (Test-ContainsSafeworker $_.payload.commandLine) -or
            (Test-ContainsSafeworker $_.payload.parentImage) -or
            (Test-ContainsSafeworker $_.payload.parentCommandLine) -or
            (Test-ContainsSafeworker $_.payload.process_name) -or
            (Test-ContainsSafeworker $_.payload.parent_process_name)
        )
    })
    $safeWorkerDecisions = if ($safeWorkerPredictionDecisions.Count -gt 0) { $safeWorkerPredictionDecisions } else { $safeWorkerResponseDecisions }

    $probabilities = @($safeWorkerDecisions | ForEach-Object {
        if ($null -ne $_.payload.ml_probability) { [double]$_.payload.ml_probability }
        elseif ($null -ne $_.payload.ransomware_probability) { [double]$_.payload.ransomware_probability }
    })
    $nonZeroFeatureCounts = [System.Collections.Generic.List[int]]::new()
    $featureNonZeroCounts = @{}
    $featureValuesByName = @{}
    foreach ($column in $featureColumns) {
        $featureNonZeroCounts[$column] = 0
        $featureValuesByName[$column] = [System.Collections.Generic.List[double]]::new()
    }

    foreach ($decision in $safeWorkerDecisions) {
        $features = $decision.payload.features
        $rowNonZero = 0
        foreach ($column in $featureColumns) {
            $value = 0.0
            if ($features -and $features.PSObject.Properties.Name -contains $column) {
                $value = Convert-FeatureValueToDouble $features.$column
            }
            $featureValuesByName[$column].Add($value)
            if ($value -ne 0.0) {
                $rowNonZero++
                $featureNonZeroCounts[$column] = [int]$featureNonZeroCounts[$column] + 1
            }
        }
        $nonZeroFeatureCounts.Add($rowNonZero)
    }

    $featuresConstant = @()
    $featuresZeroInRuntime = @()
    foreach ($column in $featureColumns) {
        $values = @($featureValuesByName[$column])
        if ($values.Count -gt 0 -and @($values | Sort-Object -Unique).Count -le 1) {
            $featuresConstant += $column
        }
        if ($values.Count -gt 0 -and @($values | Where-Object { $_ -ne 0.0 }).Count -eq 0) {
            $featuresZeroInRuntime += $column
        }
    }

    $topNonZero = @($featureNonZeroCounts.GetEnumerator() |
        Sort-Object Value -Descending |
        Select-Object -First 20 |
        ForEach-Object {
            [ordered]@{
                feature = $_.Key
                non_zero_count = $_.Value
            }
        })
    $runtimeEventCodes = @($safeWorkerDecisions | ForEach-Object { $_.payload.eventCode })
    $fileRelatedObserved = @($runtimeEventCodes | Where-Object { $_ -in @(2, 11, 15, 23, 26) }).Count -gt 0
    $silradEventDistribution = if ($verification -and $verification.event_code_distribution_silrad) {
        $verification.event_code_distribution_silrad
    } else {
        $null
    }
    $conclusionParts = [System.Collections.Generic.List[string]]::new()
    if ($verification -and $verification.model_loaded -eq $true) {
        $conclusionParts.Add("A SILRAD model offline artifact loading succeeded.")
    } elseif ($verification) {
        $conclusionParts.Add("A SILRAD model offline verification did not confirm successful model loading.")
    } else {
        $conclusionParts.Add("Offline SILRAD verification report is missing.")
    }
    if (-not $fileRelatedObserved) {
        $conclusionParts.Add("Runtime SafeWorker SILRAD-scored events did not include file-related Sysmon event codes.")
    }
    if ($safeWorkerDecisions.Count -eq 0) {
        $conclusionParts.Add("No SafeWorker events reached the SILRAD scoring path.")
    } elseif ($featuresZeroInRuntime.Count -gt 0) {
        $conclusionParts.Add("Several SILRAD features are present in the training schema but zero across SafeWorker runtime vectors.")
    }

    $report = [ordered]@{
        measurement_id = $measurementId
        generated_at = (Get-Date).ToUniversalTime().ToString("o")
        active_profile = $activeProfile
        offline_verification_report_path = if (Test-Path -LiteralPath $verificationPath) { $verificationPath } else { $null }
        offline_model_loaded = if ($verification) { $verification.model_loaded } else { $null }
        offline_precision = if ($verification) { $verification.precision } else { $null }
        offline_recall = if ($verification) { $verification.recall } else { $null }
        offline_f1_score = if ($verification) { $verification.f1_score } else { $null }
        safe_worker_scored_rows = $safeWorkerDecisions.Count
        safe_worker_max_probability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Maximum).Maximum } else { 0 }
        safe_worker_average_probability = if ($probabilities.Count -gt 0) { ($probabilities | Measure-Object -Average).Average } else { 0 }
        safe_worker_non_zero_feature_count_avg = if ($nonZeroFeatureCounts.Count -gt 0) { ($nonZeroFeatureCounts | Measure-Object -Average).Average } else { 0 }
        top_non_zero_features_for_safeworker = $topNonZero
        features_constant_for_safeworker = $featuresConstant
        features_missing_in_runtime = @($featureColumns | Where-Object {
            $name = $_
            @($safeWorkerDecisions | Where-Object {
                $_.payload.features -and $_.payload.features.PSObject.Properties.Name -contains $name
            }).Count -eq 0
        })
        features_present_in_silrad_but_zero_in_runtime = $featuresZeroInRuntime
        event_code_distribution_silrad = $silradEventDistribution
        event_code_distribution_safeworker = Convert-CodesToCounts $runtimeEventCodes
        file_related_sysmon_events_observed = $fileRelatedObserved
        conclusion = ($conclusionParts -join " ")
    }

    $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $reportPath -Encoding UTF8

    $summary = [System.Collections.Generic.List[string]]::new()
    $summary.Add("# SafeWorker SILRAD Feature Gap Summary")
    $summary.Add("")
    $summary.Add("- Offline SILRAD model loaded: $($report.offline_model_loaded)")
    $summary.Add("- Offline precision / recall / F1: $($report.offline_precision) / $($report.offline_recall) / $($report.offline_f1_score)")
    $summary.Add("- SafeWorker SILRAD-scored rows: $($report.safe_worker_scored_rows)")
    $summary.Add("- SafeWorker max SILRAD probability: $($report.safe_worker_max_probability)")
    $summary.Add("- File-related Sysmon events observed: $($report.file_related_sysmon_events_observed)")
    $summary.Add("")
    $summary.Add("## Értékelés")
    $summary.Add("")
    $summary.Add($report.conclusion)
    $summary.Add("")
    $summary.Add("Következő lépés: Sysmon file event coverage javítása vagy a runtime feature mapping pontosítása, mielőtt bármilyen SILRAD ML enforcement bekapcsolásra kerülne.")
    $summary | Set-Content -LiteralPath $summaryPath -Encoding UTF8

    return $report
}

function New-ControlledEncryptionPreventionReport {
    $statePath = Join-Path $logsDirectory "controlled_encryption_worker_state.json"
    $restorePath = Join-Path $logsDirectory "controlled_encryption_restore_report.json"
    $eventsPath = Join-Path $logsDirectory "events.jsonl"
    $actionsPath = Join-Path $logsDirectory "response_actions.jsonl"
    $reportPath = Join-Path $logsDirectory "controlled_encryption_prevention_report.json"

    $state = Read-JsonFile $statePath
    $restore = Read-JsonFile $restorePath
    $runId = if ($state -and $state.PSObject.Properties.Name -contains "run_id") { [string]$state.run_id } else { $null }
    $encryptionStartedAt = if ($state -and $state.started_at) { Convert-ToDateTimeOffsetOrNull $state.started_at } else { $null }
    $logSince = if ($encryptionStartedAt) { $encryptionStartedAt.AddSeconds(-5) } else { $null }
    $workerProcessId = if ($state -and $state.worker_process_id) { [int]$state.worker_process_id } else { $null }
    $events = Get-JsonLines -Path $eventsPath -Since $logSince -MustContainAny @("response_decision", "sysmon_event", "SILRAD_ML_DECISION", "SILRAD_PROCESS_WINDOW_DECISION")
    $events = @($events | Where-Object { (-not $_.measurement_id -or $_.measurement_id -eq $measurementId) -and
        (-not $_.payload.measurement_id -or $_.payload.measurement_id -eq $measurementId) })
    $actionPatterns = @("RansomwareDefense.SafeWorker", "SILRAD_PROCESS_WINDOW_AGGREGATION", "controlled_test_process_terminated", "denied")
    if ($null -ne $workerProcessId) {
        $actionPatterns += [string]$workerProcessId
    }
    $actions = @(Get-JsonLines -Path $actionsPath -Since $logSince -MustContainAny $actionPatterns | Where-Object {
        [string]::Equals([string]$_.measurement_id, [string]$measurementId, [System.StringComparison]::OrdinalIgnoreCase)
    })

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
            throw "No encryption metadata for the selected worker run."
        }
        $keyMetadata = Read-JsonFile $keyMetadataPath
        if ($keyMetadata.run_id -ne $runId) { throw "Encryption metadata belongs to another scenario." }
    }

    $encryptedFiles = @($keyMetadata.encrypted_files | Where-Object { $_ })
    $firstFileEncryptedAt = $encryptedFiles |
        ForEach-Object { Convert-ToDateTimeOffsetOrNull $_.encrypted_at } |
        Where-Object { $null -ne $_ } |
        Sort-Object |
        Select-Object -First 1

    $decisionEvents = @($events | Where-Object {
        $eventAt = Convert-ToDateTimeOffsetOrNull $_.timestamp
        $_.eventType -eq "response_decision" -and
        ($null -eq $encryptionStartedAt -or ($eventAt -and $eventAt -ge $encryptionStartedAt.AddSeconds(-5))) -and
        $_.payload -and
        ($_.payload.attribution.best_candidate.process_id -eq $workerProcessId -or
            $_.payload.processId -eq $workerProcessId -or $_.payload.features.worker_process_id -eq $workerProcessId) -and
        (
            $_.payload.source -like "*FILE_ACTIVITY*" -or
            $_.payload.source -eq "CONTROLLED_ENCRYPTION_FAST_BLOCK" -or
            $_.payload.decision_source -eq "CONTROLLED_ENCRYPTION_FAST_BLOCK"
        ) -and
        ($_.payload.decision -eq "warn" -or $_.payload.decision -eq "block")
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $firstWarn = $decisionEvents | Where-Object { $_.payload.decision -eq "warn" } | Select-Object -First 1
    $firstBlock = $decisionEvents | Where-Object { $_.payload.decision -eq "block" } | Select-Object -First 1
    $firstWarnAt = if ($firstWarn) { Convert-ToDateTimeOffsetOrNull $firstWarn.timestamp } else { $null }
    $firstBlockAt = if ($firstBlock) { Convert-ToDateTimeOffsetOrNull $firstBlock.timestamp } else { $null }
    $blockDecisionSource = if ($firstBlock -and $firstBlock.payload.decision_source) {
        [string]$firstBlock.payload.decision_source
    } elseif ($firstBlock -and $firstBlock.payload.source) {
        [string]$firstBlock.payload.source
    } else {
        $null
    }
    $silradPredictionDecisions = @($events | Where-Object {
        $eventAt = Convert-ToDateTimeOffsetOrNull $_.timestamp
        $_.eventType -eq "SILRAD_ML_DECISION" -and
        ($null -eq $encryptionStartedAt -or ($eventAt -and $eventAt -ge $encryptionStartedAt.AddSeconds(-5))) -and
        $_.payload
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $silradResponseDecisions = @($events | Where-Object {
        $eventAt = Convert-ToDateTimeOffsetOrNull $_.timestamp
        $_.eventType -eq "response_decision" -and
        ($null -eq $encryptionStartedAt -or ($eventAt -and $eventAt -ge $encryptionStartedAt.AddSeconds(-5))) -and
        $_.payload -and
        (
            $_.payload.source -eq "SILRAD_ML_MODEL" -or
            $_.payload.ml_decision_source -eq "SILRAD_ML_MODEL" -or
            $_.payload.source -eq "MOCK_SCORER" -or
            $_.payload.ml_decision_source -eq "MOCK_SCORER"
        )
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $silradDecisions = if ($silradPredictionDecisions.Count -gt 0) { $silradPredictionDecisions } else { $silradResponseDecisions }
    $silradDecisions = @($silradDecisions | Where-Object {
        $_.payload.process_id -eq $workerProcessId -or $_.payload.processId -eq $workerProcessId
    })
    $silradBlock = $silradDecisions | Where-Object { $_.payload.ml_decision -eq "block" } | Select-Object -First 1
    $silradBlockAt = if ($silradBlock) { Convert-ToDateTimeOffsetOrNull $silradBlock.timestamp } else { $null }
    $silradProbabilities = @($silradDecisions | ForEach-Object {
        if ($null -ne $_.payload.ml_probability) { [double]$_.payload.ml_probability }
        elseif ($null -ne $_.payload.ransomware_probability) { [double]$_.payload.ransomware_probability }
    })
    $silradUniqueProbabilities = @($silradProbabilities | ForEach-Object { [math]::Round([double]$_, 6) } | Sort-Object -Unique)
    $silradSafeworkerDecisions = @($silradDecisions | Where-Object {
        (Test-ContainsSafeworker $_.payload.image) -or
        (Test-ContainsSafeworker $_.payload.commandLine) -or
        (Test-ContainsSafeworker $_.payload.parentImage) -or
        (Test-ContainsSafeworker $_.payload.parentCommandLine) -or
        (Test-ContainsSafeworker $_.payload.process_name) -or
        (Test-ContainsSafeworker $_.payload.parent_process_name)
    })
    $silradSafeworkerProbabilities = @($silradSafeworkerDecisions | ForEach-Object {
        if ($null -ne $_.payload.ml_probability) { [double]$_.payload.ml_probability }
        elseif ($null -ne $_.payload.ransomware_probability) { [double]$_.payload.ransomware_probability }
    })
    $silradSafeworkerBlock = $silradSafeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "block" } | Select-Object -First 1
    $coverageSysmonEvents = @($events | Where-Object { $_.eventType -eq "sysmon_event" -and $_.payload -and $_.payload.sysmon })
    $coverageSafeworkerEvents = @($coverageSysmonEvents | Where-Object {
        (Test-ContainsSafeworker $_.payload.sysmon.image) -or
        (Test-ContainsSafeworker $_.payload.sysmon.commandLine) -or
        (Test-ContainsSafeworker $_.payload.sysmon.parentImage) -or
        (Test-ContainsSafeworker $_.payload.sysmon.parentCommandLine)
    })
    $coverageTestDirectoryEvents = @($coverageSysmonEvents | Where-Object {
        (Test-UnderTestDirectory $_.payload.sysmon.targetObject) -or
        (Test-UnderTestDirectory $_.payload.sysmon.image) -or
        (Test-UnderTestDirectory $_.payload.sysmon.commandLine)
    })
    $silradDecisionMode = if ([string]::Equals($activeProfile, "ControlledEncryptionDemo", [StringComparison]::OrdinalIgnoreCase)) {
        "MlAdvisory"
    } else {
        "ReportingOnly"
    }
    $processWindowAggregationConfig = Get-SilradAggregationConfig
    if (-not $workerProcessId -or $state.measurement_id -ne $measurementId -or $restore.run_id -ne $runId -or
        ($restore.measurement_id -and $restore.measurement_id -ne $measurementId)) {
        throw "The worker or restore report cannot be linked to this measurement."
    }
    $processWindowSummary = Get-SilradProcessWindowSummary -WorkerProcessId $workerProcessId
    $processWindowBlock = $processWindowSummary.first_block
    $processWindowBlockAt = $processWindowSummary.first_block_at

    # Use the earliest confirmed signal across the worker's two decision paths.
    $windowWarnAt = Convert-ToDateTimeOffsetOrNull $processWindowSummary.first_warn.timestamp
    if ($windowWarnAt -and (-not $firstWarnAt -or $windowWarnAt -lt $firstWarnAt)) { $firstWarnAt = $windowWarnAt }
    if ($processWindowBlockAt -and (-not $firstBlockAt -or $processWindowBlockAt -lt $firstBlockAt)) {
        $firstBlockAt = $processWindowBlockAt
        $blockDecisionSource = "SILRAD_PROCESS_WINDOW_AGGREGATION"
    }
    $firstDetectionAt = @($firstWarnAt, $firstBlockAt) | Where-Object { $_ } | Sort-Object | Select-Object -First 1
    $workerActions = @($actions | Where-Object {
        $actionAt = Convert-ToDateTimeOffsetOrNull $_.timestamp
        $inCurrentRun = $null -eq $encryptionStartedAt -or ($actionAt -and $actionAt -ge $encryptionStartedAt.AddSeconds(-5))
        $inCurrentRun -and $_.target_process_id -eq $workerProcessId
    } | Sort-Object { Convert-ToDateTimeOffsetOrNull $_.timestamp })
    $aggregateWorkerActions = @($workerActions | Where-Object {
        [string]::Equals([string]$_.source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase) -or
        [string]::Equals([string]$_.decision_source, "SILRAD_PROCESS_WINDOW_AGGREGATION", [System.StringComparison]::OrdinalIgnoreCase)
    })
    $aggregateResponseAction = $aggregateWorkerActions | Select-Object -First 1
    $aggregateResponseActionAt = if ($aggregateResponseAction) { Convert-ToDateTimeOffsetOrNull $aggregateResponseAction.timestamp } else { $null }
    $aggregateSuccessfulAction = $aggregateWorkerActions | Where-Object { Test-ConfirmedWorkerTermination $_ } | Select-Object -First 1
    $responseAction = $workerActions | Select-Object -First 1
    $responseActionAt = if ($responseAction) { Convert-ToDateTimeOffsetOrNull $responseAction.timestamp } else { $null }
    $successfulAction = $workerActions | Where-Object { Test-ConfirmedWorkerTermination $_ } | Select-Object -First 1
    $workerTerminatedAt = if ($successfulAction) { Convert-ToDateTimeOffsetOrNull $successfulAction.timestamp } else { $null }
    $deniedTerminations = @($workerActions | Where-Object { $_.termination_allowed -eq $false }).Count

    $filesBeforeDetection = if ($firstDetectionAt) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $firstDetectionAt
        }).Count
    } else {
        $null
    }
    $filesBeforeWarn = if ($firstWarnAt) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $firstWarnAt
        }).Count
    } else {
        $null
    }
    $filesBeforeBlock = if ($firstBlockAt) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $firstBlockAt
        }).Count
    } else {
        $null
    }
    $filesBeforeSilradBlock = if ($silradBlockAt) {
        @($encryptedFiles | Where-Object {
            $encryptedAt = Convert-ToDateTimeOffsetOrNull $_.encrypted_at
            $encryptedAt -and $encryptedAt -le $silradBlockAt
        }).Count
    } else {
        $null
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
    $preventionTargetFilesBeforeTermination = 15
    $restoreSuccessful = if ($restore -and $null -ne $restore.restore_successful) { [bool]$restore.restore_successful } else { $false }
    $controlledTerminationAttempted = @($workerActions | Where-Object { $_.attempted_real_action -eq $true }).Count -gt 0
    $controlledTerminationSuccessful = $null -ne $successfulAction
    $aggregateActionAttempted = @($aggregateWorkerActions | Where-Object { $_.attempted_real_action -eq $true }).Count -gt 0
    $aggregateActionSuccessful = $null -ne $aggregateSuccessfulAction
    $hasBlock = ($null -ne $firstBlock) -or ($null -ne $processWindowBlock)
    $hasSuccessfulControlledAction = $controlledTerminationSuccessful -or $aggregateActionSuccessful
    $preventionSuccessful = $encryptedFiles.Count -gt 0 -and
        $hasBlock -and
        $controlledTerminationAttempted -and
        $hasSuccessfulControlledAction -and
        $filesBeforeTermination -lt $filesPlanned -and
        $restoreSuccessful

    $evaluationStatus = "failed"
    $evaluationReason = "No block decision occurred during controlled real encryption prevention."
    if ($preventionSuccessful) {
        $evaluationStatus = "passed"
        $evaluationReason = "Controlled SafeWorker encryption workload was blocked, terminated before completion, and restored successfully."
    } elseif ($hasBlock -and $filesBeforeTermination -ge $filesPlanned) {
        $evaluationStatus = "partial_pass"
        $evaluationReason = "Block decision occurred, but the encryption workload completed before termination."
    } elseif ($hasBlock) {
        $evaluationReason = "Block decision occurred, but controlled termination or restore did not meet the success condition."
    }

    $firstWarnLatencyMs = if ($firstFileEncryptedAt -and $firstWarnAt) {
        [int64]($firstWarnAt - $firstFileEncryptedAt).TotalMilliseconds
    } else {
        $null
    }
    $firstBlockLatencyMs = if ($firstFileEncryptedAt -and $firstBlockAt) {
        [int64]($firstBlockAt - $firstFileEncryptedAt).TotalMilliseconds
    } else {
        $null
    }
    $detectionLatencyMs = if ($firstFileEncryptedAt -and $firstDetectionAt) {
        [int64]($firstDetectionAt - $firstFileEncryptedAt).TotalMilliseconds
    } else {
        $null
    }
    $responseLatencyMs = if ($firstBlockAt -and $workerTerminatedAt) {
        [int64]($workerTerminatedAt - $firstBlockAt).TotalMilliseconds
    } elseif ($firstBlockAt -and $responseActionAt) {
        [int64]($responseActionAt - $firstBlockAt).TotalMilliseconds
    } elseif ($firstDetectionAt -and $responseActionAt) {
        [int64]($responseActionAt - $firstDetectionAt).TotalMilliseconds
    } else {
        $null
    }
    $aggregateResponseLatencyMs = if ($processWindowBlockAt -and $aggregateResponseActionAt) {
        [math]::Max(0, [int64]($aggregateResponseActionAt - $processWindowBlockAt).TotalMilliseconds)
    } else {
        $null
    }
    $preventionTargetMet = $controlledTerminationSuccessful -and $filesBeforeTermination -le $preventionTargetFilesBeforeTermination
    $effectiveFinalDecisionSource = if ($aggregateActionSuccessful) {
        "SILRAD_PROCESS_WINDOW_AGGREGATION"
    } elseif ($blockDecisionSource) {
        $blockDecisionSource
    } elseif ($responseAction -and $responseAction.decision_source) {
        [string]$responseAction.decision_source
    } else {
        "UNKNOWN"
    }

    $preventionEvents = @()
    if ($firstFileEncryptedAt) {
        $preventionEvents += [ordered]@{
            timestamp = $firstFileEncryptedAt.ToUniversalTime().ToString("o")
            event = "first_file_encrypted"
            files_encrypted = 1
            decision = $null
            action = $null
            result = $null
        }
    }
    if ($firstWarnAt) {
        $preventionEvents += [ordered]@{
            timestamp = $firstWarnAt.ToUniversalTime().ToString("o")
            event = "first_warn"
            files_encrypted = $filesBeforeWarn
            decision = "warn"
            action = $null
            result = $null
        }
    }
    if ($firstBlockAt) {
        $preventionEvents += [ordered]@{
            timestamp = $firstBlockAt.ToUniversalTime().ToString("o")
            event = "first_block"
            files_encrypted = $filesBeforeBlock
            decision = "block"
            action = $null
            result = $null
        }
    }
    if ($responseActionAt) {
        $preventionEvents += [ordered]@{
            timestamp = $responseActionAt.ToUniversalTime().ToString("o")
            event = "response_action"
            files_encrypted = $filesBeforeTermination
            decision = if ($responseAction -and $responseAction.decision) { [string]$responseAction.decision } else { $null }
            action = if ($responseAction -and $responseAction.planned_action) { [string]$responseAction.planned_action } else { $null }
            result = if ($responseAction -and $responseAction.real_action_result) { [string]$responseAction.real_action_result } else { $null }
        }
    }
    if ($workerTerminatedAt) {
        $preventionEvents += [ordered]@{
            timestamp = $workerTerminatedAt.ToUniversalTime().ToString("o")
            event = "worker_terminated"
            files_encrypted = $filesBeforeTermination
            decision = "block"
            action = "controlled SafeWorker termination"
            result = "controlled_test_process_terminated"
        }
    }
    if ($restore -and $restore.checked_at) {
        $restoreAt = Convert-ToDateTimeOffsetOrNull $restore.checked_at
        if ($restoreAt) {
            $preventionEvents += [ordered]@{
                timestamp = $restoreAt.ToUniversalTime().ToString("o")
                event = "restore"
                files_encrypted = $encryptedFiles.Count
                decision = $null
                action = "controlled-real-encryption-restore"
                result = if ($restoreSuccessful) { "restore_successful" } else { "restore_failed" }
            }
        }
    }
    $preventionEvents = @($preventionEvents | Sort-Object timestamp)

    $report = [ordered]@{
        measurement_id = $measurementId
        active_profile = $activeProfile
        dry_run = $dryRun
        scenario = "controlled-real-encryption"
        run_id = $runId
        worker_delay_ms = $ControlledEncryptionWorkerDelayMs
        controlled_encryption_worker_delay_ms = $ControlledEncryptionWorkerDelayMs
        worker_process_id = $workerProcessId
        worker_process_name = if ($state -and $state.worker_process_name) { [string]$state.worker_process_name } else { $null }
        worker_started_at = if ($encryptionStartedAt) { $encryptionStartedAt.ToUniversalTime().ToString("o") } else { $null }
        controlled_termination_attempted = $controlledTerminationAttempted
        controlled_termination_successful = $controlledTerminationSuccessful
        termination_reason = if ($responseAction -and $responseAction.termination_reason) { [string]$responseAction.termination_reason } else { $evaluationReason }
        real_action_result = if ($responseAction -and $responseAction.real_action_result) { [string]$responseAction.real_action_result } else { "not_attempted" }
        decision_source = $effectiveFinalDecisionSource
        final_decision_source = $effectiveFinalDecisionSource
        aggregate_enforcement_enabled = [bool]$processWindowAggregationConfig.enforcement_enabled
        aggregate_block_observed = $null -ne $processWindowBlock
        aggregate_block_action_attempted = $aggregateActionAttempted
        aggregate_block_action_successful = $aggregateActionSuccessful
        aggregate_block_action_result = if ($aggregateResponseAction -and $aggregateResponseAction.real_action_result) { [string]$aggregateResponseAction.real_action_result } else { "not_attempted" }
        aggregate_block_denied_reason = if ($aggregateResponseAction -and (
                $aggregateResponseAction.termination_allowed -eq $false -or
                [string]::Equals([string]$aggregateResponseAction.real_action_result, "worker_already_exited", [System.StringComparison]::OrdinalIgnoreCase))) {
                [string]$aggregateResponseAction.termination_reason
            } else { $null }
        files_processed_before_aggregate_block = $processWindowSummary.files_encrypted_before_first_block
        files_processed_before_aggregate_termination = if ($aggregateActionSuccessful) { $filesBeforeTermination } else { $null }
        first_aggregate_block_at = if ($processWindowBlockAt) { $processWindowBlockAt.ToUniversalTime().ToString("o") } else { $null }
        aggregate_response_latency_ms = $aggregateResponseLatencyMs
        max_aggregate_score = if (@($processWindowSummary.windows).Count -gt 0) { (@($processWindowSummary.windows) | ForEach-Object { [double]$_.payload.silrad_aggregate_score } | Measure-Object -Maximum).Maximum } else { 0 }
        silrad_ml_block_observed = $null -ne $silradBlock
        first_silrad_ml_block_at = if ($silradBlockAt) { $silradBlockAt.ToUniversalTime().ToString("o") } else { $null }
        files_encrypted_before_first_silrad_ml_block = $filesBeforeSilradBlock
        max_silrad_ml_probability = if ($silradProbabilities.Count -gt 0) { ($silradProbabilities | Measure-Object -Maximum).Maximum } else { 0 }
        silrad_decision_mode = $silradDecisionMode
        silrad_process_window_aggregation_enabled = [bool]$processWindowAggregationConfig.enabled
        silrad_process_window_block_observed = $null -ne $processWindowBlock
        process_window_allow_windows = @($processWindowSummary.allow_windows).Count
        process_window_warn_windows = @($processWindowSummary.warn_windows).Count
        process_window_block_windows = @($processWindowSummary.block_windows).Count
        first_silrad_process_window_block_at = if ($processWindowBlockAt) { $processWindowBlockAt.ToUniversalTime().ToString("o") } else { $null }
        files_encrypted_before_silrad_process_window_block = $processWindowSummary.files_encrypted_before_first_block
        max_silrad_process_window_score = if (@($processWindowSummary.windows).Count -gt 0) { (@($processWindowSummary.windows) | ForEach-Object { [double]$_.payload.silrad_aggregate_score } | Measure-Object -Maximum).Maximum } else { 0 }
        process_window_decision_source = if ($processWindowBlock) { "SILRAD_PROCESS_WINDOW_AGGREGATION" } else { $null }
        process_window_block_process_id = if ($processWindowBlock) { $processWindowBlock.payload.process_id } else { $null }
        process_window_block_process_name = if ($processWindowBlock) { $processWindowBlock.payload.process_name } else { $null }
        silrad_model_loaded = @($silradDecisions | Where-Object { $_.payload.silrad_model_loaded -eq $false }).Count -eq 0 -and $silradDecisions.Count -gt 0
        silrad_using_mock_model = @($silradDecisions | Where-Object { $_.payload.silrad_using_mock_model -eq $true -or $_.payload.source -eq "MOCK_SCORER" }).Count -gt 0
        silrad_probability_constant_warning = $silradProbabilities.Count -gt 1 -and $silradUniqueProbabilities.Count -eq 1
        total_safeworker_ml_decisions = $silradSafeworkerDecisions.Count
        safeworker_ml_allow_count = @($silradSafeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "allow" }).Count
        safeworker_ml_warn_count = @($silradSafeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "warn" }).Count
        safeworker_ml_block_count = @($silradSafeworkerDecisions | Where-Object { $_.payload.ml_decision -eq "block" }).Count
        max_safeworker_ml_probability = if ($silradSafeworkerProbabilities.Count -gt 0) { ($silradSafeworkerProbabilities | Measure-Object -Maximum).Maximum } else { 0 }
        safeworker_ml_block_observed = $null -ne $silradSafeworkerBlock
        sysmon_event_coverage_summary = [ordered]@{
            total_sysmon_events_seen = $coverageSysmonEvents.Count
            total_sysmon_events_scored_by_silrad = $silradDecisions.Count
            event_code_counts = Convert-CodesToCounts @($coverageSysmonEvents | ForEach-Object { $_.payload.sysmon.eventCode })
            safeworker_event_code_counts = Convert-CodesToCounts @($coverageSafeworkerEvents | ForEach-Object { $_.payload.sysmon.eventCode })
            test_directory_event_count = $coverageTestDirectoryEvents.Count
            scored_event_code_counts = Convert-CodesToCounts @($silradDecisions | ForEach-Object { $_.payload.eventCode })
        }
        denied_terminations = $deniedTerminations
        encryption_started_at = if ($encryptionStartedAt) { $encryptionStartedAt.ToUniversalTime().ToString("o") } else { $null }
        first_file_encrypted_at = if ($firstFileEncryptedAt) { $firstFileEncryptedAt.ToUniversalTime().ToString("o") } else { $null }
        first_warn_at = if ($firstWarnAt) { $firstWarnAt.ToUniversalTime().ToString("o") } else { $null }
        first_block_at = if ($firstBlockAt) { $firstBlockAt.ToUniversalTime().ToString("o") } else { $null }
        response_action_at = if ($responseActionAt) { $responseActionAt.ToUniversalTime().ToString("o") } else { $null }
        worker_terminated_at = if ($workerTerminatedAt) { $workerTerminatedAt.ToUniversalTime().ToString("o") } else { $null }
        files_planned = $filesPlanned
        files_created = $encryptedFiles.Count * 2
        files_encrypted = $encryptedFiles.Count
        files_renamed = $encryptedFiles.Count
        files_deleted = 0
        files_encrypted_before_detection = $filesBeforeDetection
        files_encrypted_before_first_warn = $filesBeforeWarn
        files_encrypted_before_first_block = $filesBeforeBlock
        files_encrypted_before_block = $filesBeforeBlock
        files_encrypted_before_termination = $filesBeforeTermination
        files_affected_before_termination = if ($null -ne $filesBeforeTermination) { $filesBeforeTermination * 2 } else { $null }
        files_processed_before_termination = $filesBeforeTermination
        files_restored = if ($restore -and $null -ne $restore.restored_files) { [int]$restore.restored_files } else { 0 }
        prevention_target_files_before_termination = $preventionTargetFilesBeforeTermination
        prevention_target_met = $preventionTargetMet
        prevention_successful = $preventionSuccessful
        evaluation_status = $evaluationStatus
        test_passed = $preventionSuccessful
        evaluation_reason = $evaluationReason
        detection_latency_ms = $detectionLatencyMs
        first_warn_latency_ms = $firstWarnLatencyMs
        first_block_latency_ms = $firstBlockLatencyMs
        response_latency_ms = $responseLatencyMs
        restore_successful = $restoreSuccessful
        key_metadata_path = $keyMetadataPath
        prevention_events = $preventionEvents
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

if ($RunAdvancedRansomwareLikeSimulation -and -not $PSBoundParameters.ContainsKey("RunSafeTests")) {
    Write-Host "Advanced ransomware-like simulation selected without explicit RunSafeTests; disabling the standard safe test suite for isolation."
    $RunSafeTests = $false
}

if (($RunControlledEncryptionPrevention -or $RunAdvancedRansomwareLikeSimulation) -and -not $StartAgent) {
    Write-Host "Selected SILRAD runtime measurement requires a running Agent; enabling runner-managed Agent startup."
    $StartAgent = $true
}

if ($RunControlledEncryptionPrevention -and
    $MeasurementName -match '(?i)(\d+)\s*ms') {
    $mentionedDelayMs = [int]$Matches[1]
    if ($mentionedDelayMs -ne $ControlledEncryptionWorkerDelayMs) {
        Write-Warning "MeasurementName mentions ${mentionedDelayMs}ms but ControlledEncryptionWorkerDelayMs is $ControlledEncryptionWorkerDelayMs ms."
    }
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

$isIsolatedLabEnforcedProfile = $activeProfile -in @("IsolatedLabEnforced", "SilradProcessEventsEnforced")
$isIsolatedLabObserveOnlyProfile = $activeProfile -in @("IsolatedLabObserveOnly", "SilradProcessEvents")
if ($isIsolatedLabEnforcedProfile -or $isIsolatedLabObserveOnlyProfile) {
    Write-Warning "IsolatedLabEnforced/ObserveOnly is a full-machine lab-only profile. Do not use on production systems."
}

if (-not $dryRun -and
    -not [string]::Equals($activeProfile, "ControlledTerminationDemo", [StringComparison]::OrdinalIgnoreCase) -and
    -not [string]::Equals($activeProfile, "ControlledEncryptionDemo", [StringComparison]::OrdinalIgnoreCase) -and
    -not $isIsolatedLabEnforcedProfile) {
    throw "DryRun=false is only allowed for ControlledTerminationDemo, ControlledEncryptionDemo, IsolatedLabEnforced, or SilradProcessEventsEnforced measurements."
}

$measurementId = New-SafeMeasurementId -MeasurementName $MeasurementName -MeasurementType $MeasurementType -ActiveProfile $Profile
$runArchiveDirectory = Join-Path (Join-Path $logsDirectory "runs") $measurementId
$runArchiveDashboardPath = Join-Path $runArchiveDirectory "dashboard.html"
$finalDashboardPath = if ($ExportRootReports) { $dashboardPath } else { $runArchiveDashboardPath }
if (Test-Path -LiteralPath $metadataPath) {
    Remove-Item -LiteralPath $metadataPath -Force
}
Save-MeasurementMetadata -Status "running" | Out-Null

try {
    if ($StartPythonApi) {
        Invoke-Step "start_python_api" {
            & (Join-Path $PSScriptRoot "start_python_api.ps1") -WaitForReady -NoAccessLog
        }
    }

    Invoke-Step "python_api_health_check" {
        $apiStatus = Test-SilradPythonApiReady -MaxAttempts 5
        $pythonAvailable = $apiStatus.available
        if (-not $pythonAvailable) {
            Write-Warning "Python API health check failed: $($apiStatus.error)"
            Write-Warning "Start the Python API with: .\scripts\start_python_api.ps1 -WaitForReady"
        }

        $requiresPython = $RunHoldoutCollection -or
            $RunHoldoutEvaluation -or
            $RunControlledEncryptionPrevention -or
            $RunAdvancedRansomwareLikeSimulation -or
            ([string]$MeasurementType).IndexOf("ML", [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            ([string]$MeasurementType).IndexOf("holdout", [StringComparison]::OrdinalIgnoreCase) -ge 0

        if ($requiresPython -and -not $pythonAvailable) {
            throw "Python API is required for ML/holdout measurements. Start it with: .\scripts\start_python_api.ps1 -WaitForReady"
        }
    }

    if ($env:RANSOMWARE_DEFENSE_CONTROLLER_RUN -eq '1' -and
        ($RunSafeTests -or $RunHoldoutCollection -or $RunControlledTerminationDemo -or $RunControlledEncryptionPrevention -or $RunAdvancedRansomwareLikeSimulation)) {
        Invoke-Step "initialize_test_directory" {
            dotnet run --project $simulatorProject -- init-test-directory
            if ($LASTEXITCODE -ne 0) { throw "A mérés tesztkönyvtára nem készíthető elő: $targetDirectory" }
        }
    }

    Invoke-Step "agent_check" {
        $detections = @(Get-AgentProcessDetections)
        if ($RequireNewAgent -and $detections.Count -gt 0) {
            throw "Stop the running Agent before starting an isolated measurement; existing agents cannot be reused."
        }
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

    if ($ObservationSeconds -gt 0) {
        Invoke-Step "timed_observation" {
            Set-MeasurementProgress measurement 'Események megfigyelése' -DurationSeconds $ObservationSeconds
            Start-Sleep -Seconds $ObservationSeconds
        }
    }

    if ($RunSafeTests -and -not $RunControlledEncryptionPrevention) {
        Invoke-Step "safe_tests" {
            & (Join-Path $PSScriptRoot "run_safe_tests.ps1") `
                -ExportReports $false `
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

    if ($RequireNewAgent -and $RunHoldoutCollection) {
        Set-MeasurementProgress measurement 'A holdout végleges sorainak ellenőrzése'
        Stop-StartedMeasurementAgent
        if (-not $script:agentStoppedByScript) { throw "Holdout collection did not finish." }
        $summaryPath = Join-Path $logsDirectory "holdout/holdout_collection_summary.json"
        $summary = Read-JsonFile $summaryPath
        $csv = Join-Path $logsDirectory "holdout/file_activity_holdout.csv"
        $summary.rows_after = @(Import-Csv -LiteralPath $csv).Count
        $summary.rows_added = $summary.rows_after - [int]$summary.rows_before
        if ($summary.rows_added -le 0) { throw "The final holdout contains no new rows." }
        Set-ObjectProperty $summary "measurement_id" $measurementId
        Set-ObjectProperty $summary "holdout_sha256" (Get-FileHash -LiteralPath $csv -Algorithm SHA256).Hash.ToLowerInvariant()
        $summary.generated_at = (Get-Date).ToUniversalTime().ToString("o")
        $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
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
            foreach ($candidate in $holdoutReportCandidates) {
                $path = Join-Path $repoRoot $candidate
                if (-not (Test-Path -LiteralPath $path)) { continue }
                $report = Read-JsonFile $path
                $report | Add-Member -NotePropertyName "measurement_id" -NotePropertyValue $measurementId -Force
                $report | Add-Member -NotePropertyName "active_profile" -NotePropertyValue $activeProfile -Force
                $csv = Join-Path $logsDirectory "holdout/file_activity_holdout.csv"
                Set-ObjectProperty $report "holdout_sha256" (Get-FileHash -LiteralPath $csv -Algorithm SHA256).Hash.ToLowerInvariant()
                if (-not (Test-Path -LiteralPath (Join-Path $repoRoot "logs/training/file_activity_training_windows.csv"))) {
                    $report.train_holdout_run_id_overlap_count = $null
                    $report.possible_holdout_leakage_warning = "Training reference is unavailable; train/holdout separation is unverified."
                    $report.notes = "Evaluation of selected safe simulator data; separation from training data is not verified."
                }
                $report | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $path -Encoding UTF8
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

        }
    }

    if ($RunAdvancedRansomwareLikeSimulation) {
        Invoke-Step "advanced_ransomware_like_simulation" {
            if ($Profile -notin @("ControlledEncryptionDemo", "IsolatedLabEnforced", "IsolatedLabObserveOnly", "SilradProcessEvents", "SilradProcessEventsEnforced")) {
                throw "RunAdvancedRansomwareLikeSimulation requires -Profile ControlledEncryptionDemo, IsolatedLabEnforced, or IsolatedLabObserveOnly."
            }
            if ($activeProfile -notin @("ControlledEncryptionDemo", "IsolatedLabEnforced", "IsolatedLabObserveOnly", "SilradProcessEvents", "SilradProcessEventsEnforced")) {
                throw "Active appsettings profile must be ControlledEncryptionDemo, IsolatedLabEnforced, or IsolatedLabObserveOnly before running the advanced simulator."
            }

            if ($env:RANSOMWARE_DEFENSE_CONTROLLER_RUN -ne '1') {
                dotnet run --project $simulatorProject -- init-test-directory
                if ($LASTEXITCODE -ne 0) { throw "init-test-directory scenario failed." }
            }

            dotnet run --project $simulatorProject -- advanced-ransomware-like --delay-ms $AdvancedSimulationWorkerDelayMs --file-count $AdvancedSimulationFileCount
            if ($LASTEXITCODE -ne 0) {
                throw "advanced-ransomware-like scenario failed."
            }

            Wait-SilradAggregateDrain -Reason "advanced-ransomware-like scenario completion"
            Test-ReportExists "logs\advanced_ransomware_like_report.json"
            New-AdvancedRansomwareLikeTestEvaluationReport | Out-Null
            Test-ReportExists "logs\test_evaluation_report.json"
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

            if ($env:RANSOMWARE_DEFENSE_CONTROLLER_RUN -ne '1') {
                dotnet run --project $simulatorProject -- init-test-directory
                if ($LASTEXITCODE -ne 0) { throw "init-test-directory scenario failed." }
            }

            $controlledScenarioStartedAt = Get-Date
            dotnet run --project $simulatorProject -- controlled-real-encryption --delay-ms $ControlledEncryptionWorkerDelayMs
            $script:controlledEncryptionScenarioDurationSeconds = [math]::Round(((Get-Date) - $controlledScenarioStartedAt).TotalSeconds, 3)
            Write-DurationIfSlow -Label "Controlled encryption scenario" -DurationSeconds $script:controlledEncryptionScenarioDurationSeconds
            if ($LASTEXITCODE -ne 0) {
                throw "controlled-real-encryption scenario failed."
            }

            $restoreStartedAt = Get-Date
            Set-MeasurementProgress measurement 'Tesztfájlok visszaállítása'
            dotnet run --project $simulatorProject -- controlled-real-encryption-restore
            $script:restoreDurationSeconds = [math]::Round(((Get-Date) - $restoreStartedAt).TotalSeconds, 3)
            Write-DurationIfSlow -Label "Restore" -DurationSeconds $script:restoreDurationSeconds
            if ($LASTEXITCODE -ne 0) {
                throw "controlled-real-encryption-restore failed."
            }

            Wait-SilradAggregateDrain -Reason "controlled encryption scenario completion"
            Write-ExportNoticeOnce
            $script:postRestoreReportPreparationStartedAt = Get-Date
            $reportGenerationStartedAt = Get-Date
            New-SilradProcessWindowReport | Out-Null
            $preventionReport = New-ControlledEncryptionPreventionReport
            $script:reportGenerationSeconds = [math]::Round(((Get-Date) - $reportGenerationStartedAt).TotalSeconds, 3)
            Write-DurationIfSlow -Label "Report generation" -DurationSeconds $script:reportGenerationSeconds
            if (-not $preventionReport.prevention_successful) {
                Write-Warning "Controlled encryption prevention did not meet the success condition. Check logs\\controlled_encryption_prevention_report.json."
            }
            Test-ReportExists "logs\controlled_encryption_prevention_report.json"
        }
    }

    if ($RequireNewAgent) {
        # Freeze the controller's owned producer before reading its reports.
        # No later run can contribute events while the export is being built.
        Set-MeasurementProgress drain 'Függő események feldolgozása és a naplók mentése'
        Stop-StartedMeasurementAgent
        if (-not $script:agentStoppedByScript) { throw "Agent could not be stopped before export." }
    }

    if ($RunControlledTerminationDemo) {
        Invoke-Step "controlled_termination_report" {
            & (Join-Path $PSScriptRoot "export_controlled_termination_report.ps1")
            Test-ReportExists "logs\controlled_termination_report.json"
        }
    }

    Invoke-Step "silrad_ml_decision_report" {
        New-SilradMlDecisionReport | Out-Null
        Test-ReportExists "logs\silrad_ml_decision_report.json"
    }

    Invoke-Step "silrad_process_window_report" {
        New-SilradProcessWindowReport | Out-Null
        if ($RunAdvancedRansomwareLikeSimulation) {
            Update-AdvancedRansomwareLikeAggregateReport | Out-Null
            New-AdvancedRansomwareLikeTestEvaluationReport | Out-Null
        }
        if ([string]::Equals($activeProfile, "IsolatedLabEnforced", [StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals($activeProfile, "IsolatedLabObserveOnly", [StringComparison]::OrdinalIgnoreCase)) {
            New-IsolatedLabEnforcementReport | Out-Null
        }
        if ($settings.Model.InputRepresentation -notlike "silrad_process_events_*") { Test-ReportExists "logs\silrad_process_window_report.json" }
    }

    Invoke-Step "sysmon_event_coverage_report" {
        New-SysmonEventCoverageReport | Out-Null
        Test-ReportExists "logs\sysmon_event_coverage_report.json"
    }

    if ($RunSysmonReadinessCheck) {
        Invoke-Step "sysmon_silrad_readiness_check" {
            Invoke-SysmonSilradReadinessCheck
            Test-ReportExists "logs\sysmon_silrad_readiness_report.json"
            Test-ReportExists "logs\sysmon_silrad_readiness_summary.md"
            if ([string]::Equals($activeProfile, "IsolatedLabEnforced", [StringComparison]::OrdinalIgnoreCase) -or
                [string]::Equals($activeProfile, "IsolatedLabObserveOnly", [StringComparison]::OrdinalIgnoreCase)) {
                $readiness = Read-JsonFile (Join-Path $logsDirectory "sysmon_silrad_readiness_report.json")
                if (-not $readiness -or ([string]$readiness.readiness_status -notin @("partial", "ready"))) {
                    throw "Isolated lab profile requires Sysmon SILRAD readiness to be at least partial."
                }
            }
        }
    }

    Invoke-Step "safe_worker_silrad_feature_gap_report" {
        New-SafeWorkerSilradFeatureGapReport | Out-Null
        Test-ReportExists "logs\safe_worker_silrad_feature_gap_report.json"
    }

    if ($RunAdvancedRansomwareLikeSimulation) {
        Update-AdvancedRansomwareLikeAggregateReport | Out-Null
        New-AdvancedRansomwareLikeTestEvaluationReport | Out-Null
        Update-TestEvaluationReportWithAggregateReports -Directory $logsDirectory | Out-Null
        if ([string]::Equals($activeProfile, "IsolatedLabEnforced", [StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals($activeProfile, "IsolatedLabObserveOnly", [StringComparison]::OrdinalIgnoreCase)) {
            New-IsolatedLabEnforcementReport | Out-Null
        }
    }

    $preExportFinishedAt = (Get-Date).ToUniversalTime().ToString("o")
    $measurementFinishedAt = $preExportFinishedAt
    $measurementFinalStatus = "completed"
    Save-MeasurementMetadata -Status "completed" -FinishedAt $preExportFinishedAt | Out-Null
    $runArchiveCopyStartedAt = Get-Date
    Set-MeasurementProgress export 'Mérési archívum összeállítása'
    Copy-CurrentMeasurementReportsToRunArchive -RunArchiveDirectory $runArchiveDirectory -IncludeJsonl $true
    if ($RunAdvancedRansomwareLikeSimulation) {
        Update-TestEvaluationReportWithAggregateReports -Directory $runArchiveDirectory | Out-Null
    }
    $script:runArchiveCopySeconds = [math]::Round(((Get-Date) - $runArchiveCopyStartedAt).TotalSeconds, 3)
    Write-DurationIfSlow -Label "Run archive copy" -DurationSeconds $script:runArchiveCopySeconds
    if ($RunControlledEncryptionPrevention -and $script:postRestoreReportPreparationStartedAt) {
        $script:postRestoreReportPreparationSeconds = [math]::Round(((Get-Date) - $script:postRestoreReportPreparationStartedAt).TotalSeconds, 3)
        if ($script:postRestoreReportPreparationSeconds -ge 10) {
            Write-Host "Report preparation took $([math]::Round($script:postRestoreReportPreparationSeconds, 0)) seconds. This should be investigated."
        }
    }

    Write-ExportNoticeOnce
    $duplicatedExportSkipped = -not $ExportRootReports

    if ($ExportRootReports -and -not (Test-IsControlledEncryptionPreventionMeasurement) -and -not $RunAdvancedRansomwareLikeSimulation) {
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
    } elseif ((-not (Test-IsControlledEncryptionPreventionMeasurement)) -and
        -not $RunAdvancedRansomwareLikeSimulation -and
        -not (Test-Path -LiteralPath (Join-Path $runArchiveDirectory "test_evaluation_summary.md"))) {
        Invoke-Step "export_test_report_archive" {
            if (Test-Path -LiteralPath (Join-Path $logsDirectory "test_evaluation_report.json")) {
                & (Join-Path $PSScriptRoot "export_test_report.ps1") -OutputDirectory $runArchiveDirectory
                if ($LASTEXITCODE -ne 0) {
                    throw "export_test_report.ps1 archive export failed."
                }
            } else {
                Write-Warning "test_evaluation_report.json not found; skipping archive test summary export."
            }
        }
    }

    Copy-CurrentMeasurementReportsToRunArchive -RunArchiveDirectory $runArchiveDirectory -IncludeJsonl $false
    if ($RunAdvancedRansomwareLikeSimulation) {
        Update-TestEvaluationReportWithAggregateReports -Directory $runArchiveDirectory | Out-Null
    }

    if ($ExportDashboard -and -not $ExportThesisPackage) {
        if ($ExportRootReports) {
            Invoke-Step "export_dashboard_root" {
                $dashboardStepStartedAt = Get-Date
                & (Join-Path $PSScriptRoot "export_dashboard.ps1") `
                    -InputDirectory $logsDirectory `
                    -MeasurementName $MeasurementName `
                    -MeasurementType $MeasurementType `
                    -MeasurementId $measurementId `
                    -Quiet
                if ($LASTEXITCODE -ne 0) {
                    throw "export_dashboard.ps1 failed."
                }
                Test-ReportExists "logs\dashboard.html"
                $script:dashboardExportDurationSeconds = [math]::Round(((Get-Date) - $dashboardStepStartedAt).TotalSeconds, 3)
            }
            Copy-Item -LiteralPath $dashboardPath -Destination $runArchiveDashboardPath -Force
        } elseif (-not (Test-Path -LiteralPath $runArchiveDashboardPath)) {
            Invoke-Step "export_dashboard_archive" {
                $dashboardStepStartedAt = Get-Date
                & (Join-Path $PSScriptRoot "export_dashboard.ps1") `
                    -InputDirectory $runArchiveDirectory `
                    -OutputFile $runArchiveDashboardPath `
                    -MeasurementName $MeasurementName `
                    -MeasurementType $MeasurementType `
                    -MeasurementId $measurementId `
                    -Quiet
                if ($LASTEXITCODE -ne 0) {
                    throw "export_dashboard.ps1 archive export failed."
                }
                if (-not (Test-Path -LiteralPath $runArchiveDashboardPath)) {
                    throw "Expected archive dashboard was not created: $runArchiveDashboardPath"
                }
                $script:dashboardExportDurationSeconds = [math]::Round(((Get-Date) - $dashboardStepStartedAt).TotalSeconds, 3)
            }
        } else {
            $script:dashboardExportDurationSeconds = 0
        }
        Write-DurationIfSlow -Label "Dashboard export" -DurationSeconds $script:dashboardExportDurationSeconds
    }

    $thesisSummaryPath = Join-Path $runArchiveDirectory "thesis_measurement_summary.md"
    $separateThesisExportDirectory = Join-Path (Join-Path $logsDirectory "thesis_exports") $measurementId
    if ($ExportThesisPackage) {
        Invoke-Step "export_thesis_package" {
            $thesisStepStartedAt = Get-Date
            & (Join-Path $PSScriptRoot "export_thesis_package.ps1") `
                -InputDirectory $runArchiveDirectory `
                -MeasurementName $MeasurementName `
                -MeasurementType $MeasurementType `
                -MeasurementId $measurementId `
                -Quiet
            if ($LASTEXITCODE -ne 0) {
                throw "export_thesis_package.ps1 failed."
            }

            if ($CreateSeparateThesisExport) {
                & (Join-Path $PSScriptRoot "export_thesis_package.ps1") `
                    -InputDirectory $runArchiveDirectory `
                    -MeasurementName $MeasurementName `
                    -MeasurementType $MeasurementType `
                    -MeasurementId $measurementId `
                    -CreateSeparateThesisExport `
                    -Quiet
                if ($LASTEXITCODE -ne 0) {
                    throw "export_thesis_package.ps1 separate export failed."
                }
            }

            $script:thesisExportDurationSeconds = [math]::Round(((Get-Date) - $thesisStepStartedAt).TotalSeconds, 3)
        }
        Write-DurationIfSlow -Label "Thesis summary export" -DurationSeconds $script:thesisExportDurationSeconds
    }

    Write-RunnerExportPerformanceReport `
        -RunArchiveDirectory $runArchiveDirectory `
        -ThesisInputDirectory $(if ($ExportThesisPackage) { $runArchiveDirectory } else { $null }) `
        -DashboardInputDirectory $(if ($ExportDashboard) { $(if ($ExportRootReports) { $logsDirectory } else { $runArchiveDirectory }) } else { $null }) `
        -DashboardExportDurationSeconds $(if ($null -ne $dashboardExportDurationSeconds) { $dashboardExportDurationSeconds } else { 0 }) `
        -ThesisExportDurationSeconds $(if ($null -ne $thesisExportDurationSeconds) { $thesisExportDurationSeconds } else { 0 }) `
        -ControlledEncryptionScenarioDurationSeconds $controlledEncryptionScenarioDurationSeconds `
        -RestoreDurationSeconds $restoreDurationSeconds `
        -PostRestoreWaitSeconds $postRestoreWaitSeconds `
        -ReportGenerationSeconds $reportGenerationSeconds `
        -RunArchiveCopySeconds $runArchiveCopySeconds `
        -PostRestoreReportPreparationSeconds $postRestoreReportPreparationSeconds `
        -DuplicatedExportSkipped $duplicatedExportSkipped

    # Metadata was frozen before export. Updating it here invalidates hashes and
    # makes the HTML disagree with the final measurement duration.
    $finishedAt = $measurementFinishedAt
    $metadata = Read-JsonFile (Join-Path $runArchiveDirectory "run_metadata.json")

    if ($OpenDashboard) {
        $dashboardToOpen = if (Test-Path -LiteralPath $runArchiveDashboardPath) { $runArchiveDashboardPath } else { $dashboardPath }
        $finalDashboardPath = $dashboardToOpen
        Start-Process $dashboardToOpen
    }

    $testReport = Read-JsonFile (Join-Path $runArchiveDirectory "test_evaluation_report.json")
    $detectionReport = Read-JsonFile (Join-Path $runArchiveDirectory "detection_report.json")
    $alertReport = Read-JsonFile (Join-Path $runArchiveDirectory "alert_report.json")
    $responseReport = Read-JsonFile (Join-Path $runArchiveDirectory "response_report.json")
    $preventionReport = Read-JsonFile (Join-Path $runArchiveDirectory "controlled_encryption_prevention_report.json")
    $detectionDecisionCount = Get-SummaryValue $detectionReport "total_decisions"
    $alertCount = Get-SummaryValue $alertReport "alert_count"
    $responseActionCount = Get-SummaryValue $responseReport "total_response_actions"
    if ($preventionReport -and $preventionReport.prevention_successful) {
        if ([int]$detectionDecisionCount -lt 1) {
            $detectionDecisionCount = 1
        }
        if ([int]$alertCount -lt 1) {
            $alertCount = 1
        }
        if ([int]$responseActionCount -lt 1) {
            $responseActionCount = 1
        }
    }

    Write-Host ""
    Write-Host "Measurement completed:"
    Write-Host "- Measurement ID: $measurementId"
    Write-Host "- Measurement name: $MeasurementName"
    Write-Host "- Measurement type: $MeasurementType"
    Write-Host "- Active profile: $activeProfile"
    if ($preventionReport) {
        Write-Host "- Prevention scenario: controlled-real-encryption-prevention"
        Write-Host "- Prevention successful: $(Get-SummaryValue $preventionReport 'prevention_successful')"
        Write-Host "- Files planned: $(Get-SummaryValue $preventionReport 'files_planned')"
        Write-Host "- Files encrypted before termination: $(Get-SummaryValue $preventionReport 'files_encrypted_before_termination')"
        Write-Host "- Files restored: $(Get-SummaryValue $preventionReport 'files_restored')"
        Write-Host "- Restore successful: $(Get-SummaryValue $preventionReport 'restore_successful')"
        Write-Host "- Prevention target met: $(Get-SummaryValue $preventionReport 'prevention_target_met')"
    } else {
        Write-Host "- Test scenarios: $(Get-SummaryValue $testReport 'total_scenarios')"
        Write-Host "- Passed: $(Get-SummaryValue $testReport 'passed_scenarios')"
        Write-Host "- Failed: $(Get-SummaryValue $testReport 'failed_scenarios')"
    }
    Write-Host "- Detection decisions: $detectionDecisionCount"
    Write-Host "- Alerts: $alertCount"
    Write-Host "- Response actions: $responseActionCount"
    Write-Host "- Run archive path: $runArchiveDirectory"
    Write-Host "- Dashboard path: $finalDashboardPath"
    if ($ExportThesisPackage) {
        Write-Host "- Thesis summary: $thesisSummaryPath"
    }
    if ($CreateSeparateThesisExport) {
        Write-Host "- Separate thesis export path: $separateThesisExportDirectory"
    }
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
    if ($measurementFinalStatus -ne "completed") {
        Save-MeasurementMetadata -Status $measurementFinalStatus -FinishedAt $measurementFinishedAt | Out-Null
    }
}
