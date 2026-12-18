param(
    [string]$InputDirectory,
    [string]$OutputFile
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$logsDirectory = Join-Path $repoRoot "logs"
. (Join-Path $PSScriptRoot "measurement_metadata.ps1")
$sourceDirectory = if ([string]::IsNullOrWhiteSpace($InputDirectory)) {
    $logsDirectory
} elseif ([System.IO.Path]::IsPathRooted($InputDirectory)) {
    $InputDirectory
} else {
    Join-Path $repoRoot $InputDirectory
}

$outputPath = if ([string]::IsNullOrWhiteSpace($OutputFile)) {
    Join-Path $sourceDirectory "controlled_termination_report.json"
} elseif ([System.IO.Path]::IsPathRooted($OutputFile)) {
    $OutputFile
} else {
    Join-Path $repoRoot $OutputFile
}

function Read-OptionalJson {
    param(
        [string]$Path,
        [System.Collections.Generic.List[string]]$MissingFiles
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        $MissingFiles.Add((Split-Path -Leaf $Path))
        return $null
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        Write-Warning "Invalid JSON skipped: $Path"
        return $null
    }
}

function Read-JsonLines {
    param(
        [string]$Path,
        [System.Collections.Generic.List[string]]$MissingFiles
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        $MissingFiles.Add((Split-Path -Leaf $Path))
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
            Write-Warning "Invalid JSONL line skipped in $Path"
        }
    }

    return $items
}

function Test-SafeWorkerPath {
    param($PathValue)

    if ([string]::IsNullOrWhiteSpace([string]$PathValue)) {
        return $false
    }

    $pathText = [string]$PathValue
    return $pathText.IndexOf("RansomwareDefense.SafeWorker", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -and
        ($pathText.IndexOf("\simulator\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
         $pathText.IndexOf("\bin\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
         $pathText.EndsWith("RansomwareDefense.SafeWorker.exe", [System.StringComparison]::OrdinalIgnoreCase))
}

function Get-PropertyOrNull {
    param($Object, [string]$Name)

    if ($null -eq $Object) {
        return $null
    }

    if ($Object.PSObject.Properties.Name -contains $Name) {
        return $Object.$Name
    }

    return $null
}

$missingFiles = [System.Collections.Generic.List[string]]::new()
$runMetadata = Get-MeasurementMetadata `
    -SourceDirectory $sourceDirectory `
    -LogsDirectory $logsDirectory `
    -MeasurementType "Controlled termination demo"

$responseActionsPath = Join-Path $sourceDirectory "response_actions.jsonl"
$workerStatePath = Join-Path $sourceDirectory "controlled_worker_state.json"
$simulatorRunsPath = Join-Path $sourceDirectory "simulator_runs"

$workerState = Read-OptionalJson -Path $workerStatePath -MissingFiles $missingFiles
$responseActions = Read-JsonLines -Path $responseActionsPath -MissingFiles $missingFiles

$summaries = @(Get-ChildItem -LiteralPath $simulatorRunsPath -Filter "*controlled-termination-demo.json" -File -ErrorAction SilentlyContinue |
    ForEach-Object {
        $item = Read-OptionalJson -Path $_.FullName -MissingFiles $missingFiles
        if ($item.measurement_id -eq $runMetadata.measurement_id -and $item.run_id -eq $_.BaseName -and
            $item.scenario -eq "controlled-termination-demo" -and [int]$item.worker_process_id -gt 0 -and
            (-not $runMetadata.scenario_run_ids -or $item.run_id -in $runMetadata.scenario_run_ids)) { $item }
    })
if ($summaries.Count -ne 1) { throw "Expected one controlled SafeWorker scenario for this measurement." }
$summary = $summaries[0]
if ($workerState.worker_process_id -ne $summary.worker_process_id) { $workerState = $null }
$safeWorkerActions = @($responseActions | Where-Object {
    ($_.measurement_id -eq $runMetadata.measurement_id -or
        ($_.measurement_id -eq $summary.run_id -and $summary.worker_was_terminated -eq $true -and
         $summary.run_id -in $runMetadata.scenario_run_ids)) -and
    $_.target_process_name -eq "RansomwareDefense.SafeWorker" -and
    $_.target_process_id -eq $summary.worker_process_id -and
    [DateTimeOffset]$_.timestamp -ge [DateTimeOffset]$summary.started_at -and
    [DateTimeOffset]$_.timestamp -le [DateTimeOffset]$summary.finished_at
})

$latestAction = $safeWorkerActions |
    Sort-Object { [DateTimeOffset]::Parse([string]$_.timestamp).UtcDateTime } -Descending |
    Select-Object -First 1

$workerProcessId = if ($latestAction -and $latestAction.target_process_id) {
    $latestAction.target_process_id
} elseif ($workerState -and $workerState.worker_process_id) {
    $workerState.worker_process_id
} elseif ($summary -and $summary.worker_process_id) {
    $summary.worker_process_id
} else {
    0
}

$workerProcessName = if ($latestAction -and $latestAction.target_process_name) {
    $latestAction.target_process_name
} elseif ($workerState -and $workerState.worker_process_name) {
    $workerState.worker_process_name
} elseif ($summary -and $summary.worker_process_name) {
    $summary.worker_process_name
} else {
    "RansomwareDefense.SafeWorker"
}

$workerProcessPath = if ($latestAction -and $latestAction.target_process_path) {
    $latestAction.target_process_path
} elseif ($workerState -and $workerState.worker_executable_path) {
    $workerState.worker_executable_path
} elseif ($summary -and $summary.worker_executable_path) {
    $summary.worker_executable_path
} else {
    $null
}

$successfulTerminations = @($safeWorkerActions | Where-Object {
    $_.dryRun -eq $false -and $_.attempted_real_action -eq $true -and $_.termination_allowed -eq $true -and
    $_.real_action_result -eq "controlled_test_process_terminated"
}).Count
$deniedTerminations = @($safeWorkerActions | Where-Object { $_.termination_allowed -eq $false }).Count
$realActions = @($safeWorkerActions | Where-Object { $_.dryRun -eq $false -and $_.attempted_real_action -eq $true }).Count
$attempted = $realActions -gt 0
$success = $successfulTerminations -ge 1

$dryRun = if ($latestAction -and $null -ne (Get-PropertyOrNull $latestAction "dryRun")) {
    [bool]$latestAction.dryRun
} else {
    $runMetadata.dry_run
}

$targetNameAllowed = [string]$workerProcessName -eq "RansomwareDefense.SafeWorker"
$targetPathAllowed = Test-SafeWorkerPath $workerProcessPath

$report = [ordered]@{
    generated_at = (Get-Date).ToUniversalTime().ToString("o")
    measurement_id = $runMetadata.measurement_id
    measurement_name = $runMetadata.measurement_name
    measurement_type = $runMetadata.measurement_type
    active_profile = $runMetadata.active_profile
    dry_run = $dryRun
    scenario = "controlled-termination-demo"
    worker_process_id = $workerProcessId
    worker_process_name = $workerProcessName
    worker_process_path = $workerProcessPath
    controlled_termination_attempted = $attempted
    controlled_termination_successful = [bool]$success
    successful_test_terminations = $successfulTerminations
    denied_terminations = $deniedTerminations
    real_actions = $realActions
    safety_checks = [ordered]@{
        only_safeworker_allowed = $targetNameAllowed
        allow_process_termination = $false
        allow_controlled_test_termination = [bool]($success -or ($workerState -and $workerState.allowed_for_controlled_termination))
        target_name_allowed = $targetNameAllowed
        target_path_allowed = $targetPathAllowed
    }
    termination_reason = if ($latestAction) { $latestAction.termination_reason } else { "No SafeWorker response action found." }
    real_action_result = if ($latestAction) { $latestAction.real_action_result } else { "not_found" }
    evaluation_result = [ordered]@{
        expected_result = "controlled_termination"
        test_passed = [bool]$success
    }
    missing_files = @($missingFiles)
}

$outputDirectory = Split-Path -Parent $outputPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}

$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outputPath -Encoding UTF8

Write-Host "Controlled termination report exported:"
Write-Host "  $outputPath"
if ($missingFiles.Count -gt 0) {
    Write-Host "Missing files:"
    foreach ($missing in $missingFiles) {
        Write-Host "  $missing"
    }
}
