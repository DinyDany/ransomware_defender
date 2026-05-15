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
    -MeasurementType "Controlled termination demo" `
    -CreateIfMissing

$responseReportPath = Join-Path $sourceDirectory "response_report.json"
$responseActionsPath = Join-Path $sourceDirectory "response_actions.jsonl"
$testReportPath = Join-Path $sourceDirectory "test_evaluation_report.json"
$workerStatePath = Join-Path $sourceDirectory "controlled_worker_state.json"
$simulatorRunsPath = Join-Path $sourceDirectory "simulator_runs"

$responseReport = Read-OptionalJson -Path $responseReportPath -MissingFiles $missingFiles
$testReport = Read-OptionalJson -Path $testReportPath -MissingFiles $missingFiles
$workerState = Read-OptionalJson -Path $workerStatePath -MissingFiles $missingFiles
$responseActions = Read-JsonLines -Path $responseActionsPath -MissingFiles $missingFiles

$summary = $null
if (Test-Path -LiteralPath $simulatorRunsPath) {
    $summaryFile = Get-ChildItem -LiteralPath $simulatorRunsPath -Filter "*controlled-termination-demo.json" -File |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if ($summaryFile) {
        $summary = Read-OptionalJson -Path $summaryFile.FullName -MissingFiles $missingFiles
    } else {
        $missingFiles.Add("simulator_runs/*controlled-termination-demo.json")
    }
} else {
    $missingFiles.Add("simulator_runs")
}

$safeWorkerActions = @($responseActions | Where-Object {
    ([string](Get-PropertyOrNull $_ "real_action_result")).Equals("controlled_test_process_terminated", [System.StringComparison]::OrdinalIgnoreCase) -or
    ([string](Get-PropertyOrNull $_ "target_process_name")).Equals("RansomwareDefense.SafeWorker", [System.StringComparison]::OrdinalIgnoreCase)
})

$latestAction = $safeWorkerActions |
    Sort-Object { [DateTimeOffset]::Parse([string]$_.timestamp).UtcDateTime } -Descending |
    Select-Object -First 1

$scenarioResult = $null
if ($testReport -and $testReport.scenario_results) {
    $scenarioResult = @($testReport.scenario_results | Where-Object {
        [string]$_.scenario -eq "controlled-termination-demo"
    } | Select-Object -First 1)
}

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

$successfulTerminations = if ($responseReport -and $null -ne $responseReport.successful_test_terminations) {
    [int]$responseReport.successful_test_terminations
} else {
    @($responseActions | Where-Object {
        ([string](Get-PropertyOrNull $_ "real_action_result")).Equals("controlled_test_process_terminated", [System.StringComparison]::OrdinalIgnoreCase)
    }).Count
}

$deniedTerminations = if ($responseReport -and $null -ne $responseReport.denied_terminations) {
    [int]$responseReport.denied_terminations
} else {
    @($responseActions | Where-Object { (Get-PropertyOrNull $_ "termination_allowed") -eq $false }).Count
}

$realActions = if ($responseReport -and $null -ne $responseReport.real_actions) {
    [int]$responseReport.real_actions
} else {
    @($responseActions | Where-Object { (Get-PropertyOrNull $_ "dryRun") -eq $false }).Count
}

$attempted = if ($latestAction) {
    [bool](Get-PropertyOrNull $latestAction "attempted_real_action")
} elseif ($responseReport -and $responseReport.attempted_real_actions) {
    [int]$responseReport.attempted_real_actions -gt 0
} else {
    $false
}

$success = $successfulTerminations -ge 1 -or
    ($latestAction -and ([string]$latestAction.real_action_result).Equals("controlled_test_process_terminated", [System.StringComparison]::OrdinalIgnoreCase))

$dryRun = if ($latestAction -and $null -ne (Get-PropertyOrNull $latestAction "dryRun")) {
    [bool]$latestAction.dryRun
} else {
    -not $success
}

$targetNameAllowed = [string]$workerProcessName -eq "RansomwareDefense.SafeWorker"
$targetPathAllowed = Test-SafeWorkerPath $workerProcessPath

$report = [ordered]@{
    generated_at = (Get-Date).ToUniversalTime().ToString("o")
    measurement_id = $runMetadata.measurement_id
    measurement_name = $runMetadata.measurement_name
    measurement_type = $runMetadata.measurement_type
    active_profile = if ($responseReport -and $responseReport.active_profile) { $responseReport.active_profile } else { $runMetadata.active_profile }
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
        expected_result = if ($scenarioResult -and $scenarioResult.expected_result) { $scenarioResult.expected_result } else { "controlled_termination" }
        test_passed = if ($scenarioResult -and $null -ne $scenarioResult.test_passed) { [bool]$scenarioResult.test_passed } else { [bool]$success }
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
