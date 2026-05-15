param(
    [int]$Repetitions = 5,
    [bool]$CleanTestDirectory = $true,
    [int]$DelayBetweenScenariosSeconds = 2,
    [bool]$StartAgent = $false,
    [string]$MeasurementName,
    [string]$MeasurementType,
    [string]$MeasurementId
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$targetDirectory = "C:\RansomwareDefenseTest"
$logsDirectory = Join-Path $repoRoot "logs"
$holdoutDirectory = Join-Path $logsDirectory "holdout"
$holdoutCsvRelative = "logs\holdout\file_activity_holdout.csv"
$holdoutCsv = Join-Path $repoRoot $holdoutCsvRelative
$summaryPath = Join-Path $holdoutDirectory "holdout_collection_summary.json"
$measurementContextPath = Join-Path $logsDirectory "current_measurement_context.json"
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$agentProject = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj"
$appsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")

$benignScenarios = @(
    "benign-small",
    "benign-editor",
    "benign-backup",
    "benign-document-editing",
    "benign-photo-import",
    "benign-project-build",
    "benign-package-restore",
    "benign-log-rotation",
    "benign-backup-large"
)

$suspiciousScenarios = @(
    "suspicious-mass-write",
    "suspicious-rename",
    "controlled-real-encryption"
)

$allScenarios = @($benignScenarios + $suspiciousScenarios)

function Get-CsvDataRowCount {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return 0
    }

    return [math]::Max(0, @((Get-Content -LiteralPath $Path)).Count - 1)
}

function Test-AgentRunning {
    try {
        $response = Invoke-RestMethod -Uri "http://127.0.0.1:5000/health" -Method Get -TimeoutSec 2 -ErrorAction SilentlyContinue
        return $null -ne $response
    } catch {
        return $false
    }
}

function Get-AgentDetectionMethod {
    param(
        [string]$ProcessName,
        [string]$CommandLine
    )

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
        $processes = Get-CimInstance Win32_Process -ErrorAction Stop
        $detections = @()

        foreach ($process in $processes) {
            $rawProcessName = [string]$process.Name
            $processName = if ($rawProcessName.EndsWith(".exe", [StringComparison]::OrdinalIgnoreCase)) {
                [System.IO.Path]::GetFileNameWithoutExtension($rawProcessName)
            } else {
                $rawProcessName
            }
            $commandLine = if ($null -ne $process.CommandLine) { [string]$process.CommandLine } else { "" }
            $detectionMethod = Get-AgentDetectionMethod -ProcessName $processName -CommandLine $commandLine

            if ($null -ne $detectionMethod) {
                $detections += [pscustomobject]@{
                    ProcessId = [int]$process.ProcessId
                    ProcessName = $processName
                    CommandLine = $commandLine
                    DetectionMethod = $detectionMethod
                }
            }
        }

        return @($detections | Sort-Object ProcessId)
    } catch {
        Write-Warning "Agent process detection failed: $_"
        return @()
    }
}

function Get-AgentDetection {
    $detections = @(Get-AgentProcessDetections)
    $primaryDetection = if ($detections.Count -gt 0) { $detections[0] } else { $null }

    return [pscustomobject]@{
        IsRunning = $null -ne $primaryDetection
        Primary = $primaryDetection
        Processes = $detections
    }
}

function Start-AgentProcess {
    param([string]$LogDirectory)
    
    Write-Host "Starting RansomwareDefense.Agent in background..."
    
    $stdoutLog = Join-Path $LogDirectory "agent_startup_stdout.log"
    $stderrLog = Join-Path $LogDirectory "agent_startup_stderr.log"
    
    $agentProcess = Start-Process -FilePath "dotnet" `
        -ArgumentList "run --project `"$agentProject`"" `
        -WindowStyle Hidden `
        -RedirectStandardOutput $stdoutLog `
        -RedirectStandardError $stderrLog `
        -PassThru
    
    Write-Host "Agent started with PID: $($agentProcess.Id)"
    Write-Host "Stdout log: $stdoutLog"
    Write-Host "Stderr log: $stderrLog"
    
    Write-Host "Waiting for agent to be ready (max 30 seconds)..."
    $maxWaitSeconds = 30
    $elapsedSeconds = 0
    while ($elapsedSeconds -lt $maxWaitSeconds) {
        if (Test-AgentRunning) {
            Write-Host "Agent is ready."
            return @{
                Process = $agentProcess
                StdoutLog = $stdoutLog
                StderrLog = $stderrLog
            }
        }
        Start-Sleep -Seconds 1
        $elapsedSeconds++
    }
    
    throw "Agent did not become ready within $maxWaitSeconds seconds."
}

$profile = "unknown"
$dryRun = $null
$responseDryRun = $null
$originalAppsettings = $null
$updatedAppsettings = $false
$previousTrainingMode = $null
$agentDetection = Get-AgentDetection
$detectedAgent = $agentDetection.Primary
$agentWasRunning = [bool]$agentDetection.IsRunning
$startedAgent = $null
$agentProcessId = if ($detectedAgent) { $detectedAgent.ProcessId } else { $null }
$agentProcessName = if ($detectedAgent) { $detectedAgent.ProcessName } else { $null }
$agentDetectionMethod = if ($detectedAgent) { $detectedAgent.DetectionMethod } else { $null }
$agentCommandLine = if ($detectedAgent) { $detectedAgent.CommandLine } else { $null }
$agentStdoutLog = $null
$agentStderrLog = $null
$collectionSuccessful = $false
$errorMessage = $null
$trainingDataModeRequested = "Holdout"
$trainingDataModeEffective = $null
$holdoutCsvExists = $false
$agentStartRequested = $false
$agentStartedByScript = $false
$agentReusedExisting = $false

if (Test-Path -LiteralPath $appsettingsPath) {
    $originalAppsettings = Get-Content -LiteralPath $appsettingsPath -Raw
    try {
        $settings = $originalAppsettings | ConvertFrom-Json
        if ($settings.Profile) {
            $profile = [string]$settings.Profile
        }
        if ($null -ne $settings.DryRun) {
            $dryRun = [bool]$settings.DryRun
        }
        if ($settings.Response -and $null -ne $settings.Response.DryRun) {
            $responseDryRun = [bool]$settings.Response.DryRun
        }
    } catch {
        Write-Warning "Could not read appsettings.json for profile or DryRun checks."
    }
}

Write-Host "RansomwareDefense file-activity holdout data collection"
Write-Host "Active profile: $profile"
Write-Host "Target directory: $targetDirectory"
Write-Host "Holdout CSV: $holdoutCsv"
Write-Host "Repetitions: $Repetitions"
Write-Host "Agent running: $agentWasRunning"
Write-Host "detected_agent_process_id: $(if ($agentProcessId) { $agentProcessId } else { "<none>" })"
Write-Host "detected_agent_process_name: $(if ($agentProcessName) { $agentProcessName } else { "<none>" })"
Write-Host "detected_agent_command_line: $(if ($agentCommandLine) { $agentCommandLine } else { "<none>" })"
Write-Host "Safety notice: only SafeSimulator scenarios are executed; controlled-real-encryption uses real AES only on simulator-created test files with restore metadata. No malware, ransomware, destructive operations on user files, or general process termination are used."

if ($agentDetection.Processes.Count -gt 1) {
    Write-Warning "Multiple agent processes detected. Stop duplicates before running holdout collection."
}

if (-not [string]::Equals($profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase)) {
    $errorMessage = "Holdout collection must run in DemoSafe mode."
    throw $errorMessage
}

if ($null -eq $dryRun) {
    Write-Warning "DryRun setting could not be verified from appsettings.json."
} elseif (-not $dryRun) {
    $errorMessage = "Holdout collection requires DryRun=true."
    throw $errorMessage
}

if ($null -eq $responseDryRun) {
    Write-Warning "Response.DryRun setting could not be verified from appsettings.json."
} elseif (-not $responseDryRun) {
    $errorMessage = "Holdout collection requires Response.DryRun=true."
    throw $errorMessage
}

if ($allScenarios -contains "controlled-termination-demo") {
    $errorMessage = "ControlledTerminationDemo must not be part of file-activity holdout collection."
    throw $errorMessage
}

try {
    $health = Invoke-RestMethod -Uri "http://127.0.0.1:8000/health" -Method Get -TimeoutSec 5
    if (-not $health) {
        Write-Warning "Python API health check returned no data."
    }
} catch {
    Write-Warning "Python API health check failed. Ensure the ML API is running if you need live model reporting."
}

if (-not $agentWasRunning -and -not $StartAgent) {
    $errorMessage = @"
Agent is not running. Start the agent before holdout collection:

  dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj

You can verify agent process detection with:

  Get-CimInstance Win32_Process | Where-Object { `$_.CommandLine -like "*RansomwareDefense.Agent*" }

Alternatively, use the -StartAgent parameter:

  .\scripts\run_file_activity_holdout_collection.ps1 -StartAgent `$true
"@
    Write-Error $errorMessage
    exit 1
}

if ($originalAppsettings) {
    try {
        $settings = $originalAppsettings | ConvertFrom-Json
        if (-not ($settings.PSObject.Properties.Name -contains "TrainingData")) {
            $settings | Add-Member -NotePropertyName "TrainingData" -NotePropertyValue ([ordered]@{})
        }
        $trainingData = $settings.TrainingData
        $previousTrainingMode = $trainingData.Mode
        $trainingData.Mode = "Holdout"
        $trainingData.HoldoutCsvPath = $holdoutCsvRelative
        $settings | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $appsettingsPath -Encoding UTF8
        $updatedAppsettings = $true
        Write-Host "appsettings.json updated: TrainingData.Mode = Holdout, HoldoutCsvPath = $holdoutCsvRelative"
    } catch {
        Write-Warning "Failed to update TrainingData mode in appsettings.json: $_"
    }
}

New-Item -ItemType Directory -Force -Path $holdoutDirectory | Out-Null

if ($StartAgent) {
    $agentStartRequested = $true

    if ($agentWasRunning) {
        Write-Host "Agent already running; reusing PID $agentProcessId"
        $agentReusedExisting = $true
    } else {
        $agentInfo = Start-AgentProcess -LogDirectory $holdoutDirectory
        $startedAgent = $agentInfo.Process
        $agentProcessId = $startedAgent.Id
        $agentProcessName = $startedAgent.ProcessName
        $agentDetectionMethod = "started_by_script"
        $agentCommandLine = "dotnet run --project `"$agentProject`""
        $agentStdoutLog = $agentInfo.StdoutLog
        $agentStderrLog = $agentInfo.StderrLog
        $agentStartedByScript = $true
        Start-Sleep -Seconds 2

        $agentDetection = Get-AgentDetection
        $detectedAgent = $agentDetection.Primary
        if ($detectedAgent) {
            $agentProcessId = $detectedAgent.ProcessId
            $agentProcessName = $detectedAgent.ProcessName
            $agentDetectionMethod = $detectedAgent.DetectionMethod
            $agentCommandLine = $detectedAgent.CommandLine
        }

        Write-Host "detected_agent_process_id: $(if ($agentProcessId) { $agentProcessId } else { "<none>" })"
        Write-Host "detected_agent_process_name: $(if ($agentProcessName) { $agentProcessName } else { "<none>" })"
        Write-Host "detected_agent_command_line: $(if ($agentCommandLine) { $agentCommandLine } else { "<none>" })"

        if ($agentDetection.Processes.Count -gt 1) {
            Write-Warning "Multiple agent processes detected. Stop duplicates before running holdout collection."
        }
    }
} elseif (-not $agentWasRunning) {
    Write-Error "Agent is not running and -StartAgent was not specified. Verify with: Get-CimInstance Win32_Process | Where-Object { `$_.CommandLine -like `"*RansomwareDefense.Agent*`" }"
    exit 1
}

New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
New-Item -ItemType Directory -Force -Path $holdoutDirectory | Out-Null
dotnet run --project $simulatorProject -- init-test-directory
if ($LASTEXITCODE -ne 0) {
    throw "SafeSimulator init-test-directory failed."
}

$rowsBefore = Get-CsvDataRowCount $holdoutCsv
$measurementName = if (-not [string]::IsNullOrWhiteSpace($MeasurementName)) { $MeasurementName } else { "File activity holdout data collection" }
$measurementType = if (-not [string]::IsNullOrWhiteSpace($MeasurementType)) { $MeasurementType } else { "File activity ML holdout validation" }
$measurementId = if (-not [string]::IsNullOrWhiteSpace($MeasurementId)) {
    $MeasurementId
} else {
    New-SafeMeasurementId -MeasurementName $measurementName -MeasurementType $measurementType -ActiveProfile $profile
}
$startedAt = (Get-Date).ToUniversalTime().ToString("o")
$measurementContext = [ordered]@{
    measurement_name = $measurementName
    measurement_type = $measurementType
    measurement_id = $measurementId
    active_profile = $profile
    dry_run = $true
    started_at = $startedAt
    finished_at = $null
    scenario_group = "file_activity_holdout"
}
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8
$runMetadata = Get-MeasurementMetadata `
    -SourceDirectory $logsDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $measurementName `
    -MeasurementType $measurementType `
    -MeasurementId $measurementId `
    -ActiveProfile $profile `
    -DryRun $true `
    -Repetitions $Repetitions `
    -RunHoldoutCollection $true `
    -Notes "Created by run_file_activity_holdout_collection.ps1." `
    -CreateIfMissing

$totalRuns = 0
$benignRuns = 0
$suspiciousRuns = 0

try {
    for ($iteration = 1; $iteration -le $Repetitions; $iteration++) {
        Write-Host ""
        Write-Host "Holdout collection iteration $iteration of $Repetitions"

        foreach ($scenario in $allScenarios) {
            if ($CleanTestDirectory) {
                $simulatorDirectory = Join-Path $targetDirectory "SafeSimulator"
                if (Test-Path -LiteralPath $simulatorDirectory) {
                    Remove-Item -LiteralPath $simulatorDirectory -Recurse -Force
                }
            }

            Write-Host "Running scenario: $scenario"
            dotnet run --project $simulatorProject -- $scenario
            if ($LASTEXITCODE -ne 0) {
                $errorMessage = "SafeSimulator scenario failed: $scenario"
                throw $errorMessage
            }

            $totalRuns++
            if ($benignScenarios -contains $scenario) {
                $benignRuns++
            } elseif ($suspiciousScenarios -contains $scenario) {
                $suspiciousRuns++
            }

            if ($DelayBetweenScenariosSeconds -gt 0) {
                Start-Sleep -Seconds $DelayBetweenScenariosSeconds
            }
        }
    }
} finally {
    if ($updatedAppsettings -and $null -ne $originalAppsettings) {
        Set-Content -LiteralPath $appsettingsPath -Value $originalAppsettings -Encoding UTF8
        Write-Host "appsettings.json restored: TrainingData.Mode = $(if ($previousTrainingMode) { $previousTrainingMode } else { "Training" })"
    }
    
    if ($null -ne $startedAgent) {
        Write-Host "Stopping agent..."
        Stop-Process -Id $startedAgent.Id -Force -ErrorAction SilentlyContinue
    }
}

$rowsAfter = Get-CsvDataRowCount $holdoutCsv
$rowsAdded = [math]::Max(0, $rowsAfter - $rowsBefore)
$holdoutCsvExists = Test-Path -LiteralPath $holdoutCsv
$finishedAt = (Get-Date).ToUniversalTime().ToString("o")
$runMetadata = Get-MeasurementMetadata `
    -SourceDirectory $logsDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementName $measurementName `
    -MeasurementType $measurementType `
    -MeasurementId $measurementId `
    -ActiveProfile $profile `
    -DryRun $true `
    -Repetitions $Repetitions `
    -RunHoldoutCollection $true `
    -Notes "Created by run_file_activity_holdout_collection.ps1." `
    -CreateIfMissing

if ($rowsAdded -gt 0) {
    $collectionSuccessful = $true
} else {
    $errorMessage = @"
No holdout feature rows were collected. Make sure:
1. the agent is running and not blocked by firewall,
2. TrainingData.Mode is Holdout in appsettings.json,
3. the watched test directory ($targetDirectory) matches the simulator target directory,
4. FileActivityMonitor is enabled,
5. FileActivityTrainingLogger is working.
"@
}

$summary = [ordered]@{
    generated_at = $finishedAt
    collection_successful = $collectionSuccessful
    error_message = if ($errorMessage) { $errorMessage } else { $null }
    repetitions = $Repetitions
    total_runs = $totalRuns
    benign_runs = $benignRuns
    suspicious_runs = $suspiciousRuns
    scenarios = @($allScenarios)
    holdout_csv_path = $holdoutCsvRelative
    rows_before = $rowsBefore
    rows_after = $rowsAfter
    rows_added = $rowsAdded
    controlled_termination_included = $false
    agent_was_running = $agentWasRunning
    agent_start_requested = $agentStartRequested
    agent_started_by_script = $agentStartedByScript
    agent_reused_existing = $agentReusedExisting
    agent_process_id = if ($agentProcessId) { $agentProcessId } else { $null }
    agent_process_name = if ($agentProcessName) { $agentProcessName } else { $null }
    agent_detection_method = if ($agentDetectionMethod) { $agentDetectionMethod } else { $null }
    agent_command_line = if ($agentCommandLine) { $agentCommandLine } else { $null }
    agent_stdout_log = if ($agentStdoutLog) { $agentStdoutLog } else { $null }
    agent_stderr_log = if ($agentStderrLog) { $agentStderrLog } else { $null }
    training_data_mode_requested = $trainingDataModeRequested
    training_data_mode_effective = if ($updatedAppsettings) { "Holdout" } else { $previousTrainingMode }
    holdout_csv_exists = $holdoutCsvExists
    holdout_csv_full_path = $holdoutCsv
}

$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding UTF8
$measurementContext.finished_at = $finishedAt
$measurementContext | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $measurementContextPath -Encoding UTF8

Write-Host ""
Write-Host "Holdout data collection finished."
Write-Host "Rows before: $rowsBefore"
Write-Host "Rows after: $rowsAfter"
Write-Host "Rows added: $rowsAdded"
Write-Host "Collection successful: $collectionSuccessful"
if ($agentStartedByScript) {
    Write-Host "Agent started by script: PID $agentProcessId"
} elseif ($agentReusedExisting) {
    Write-Host "Agent reused existing: PID $agentProcessId"
}
Write-Host "Summary written:"
Write-Host "  $summaryPath"

if (-not $collectionSuccessful) {
    Write-Error $errorMessage
    exit 1
}
