param()

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$appsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"
$healthPath = Join-Path $repoRoot "logs\health_status.json"

function Read-OptionalJson {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        Write-Warning "Invalid JSON skipped: $Path"
        return $null
    }
}

function Format-Value {
    param($Value)

    if ($null -eq $Value) {
        return "n/a"
    }

    return [string]$Value
}

$appsettings = Read-OptionalJson $appsettingsPath
$health = Read-OptionalJson $healthPath

$activeProfile = if ($appsettings -and $appsettings.Profile) {
    $appsettings.Profile
} elseif ($health -and $health.active_profile) {
    $health.active_profile
} else {
    "unknown"
}

$dryRun = if ($appsettings -and $null -ne $appsettings.DryRun) {
    $appsettings.DryRun
} elseif ($health -and $null -ne $health.dry_run) {
    $health.dry_run
} else {
    $null
}

$allowControlled = if ($appsettings -and $appsettings.Response -and $null -ne $appsettings.Response.AllowControlledTestTermination) {
    $appsettings.Response.AllowControlledTestTermination
} else {
    "n/a"
}

$allowProcessTermination = if ($appsettings -and $appsettings.Response -and $null -ne $appsettings.Response.AllowProcessTermination) {
    $appsettings.Response.AllowProcessTermination
} else {
    "n/a"
}

$responseEngineEnabled = if ($appsettings -and $appsettings.Response -and $null -ne $appsettings.Response.EnableResponseEngine) {
    $appsettings.Response.EnableResponseEngine
} else {
    "n/a"
}

$targetDirectory = if ($appsettings -and $appsettings.TargetDirectory) {
    $appsettings.TargetDirectory
} elseif ($appsettings -and $appsettings.WatchDirectories -and @($appsettings.WatchDirectories).Count -gt 0) {
    @($appsettings.WatchDirectories)[0]
} else {
    "n/a"
}

$allowedTerminationProcessName = if ($appsettings -and $appsettings.Response -and $appsettings.Response.AllowedTerminationProcessName) {
    $appsettings.Response.AllowedTerminationProcessName
} elseif ($appsettings -and $appsettings.Response -and $appsettings.Response.AllowedTestProcessNames) {
    @($appsettings.Response.AllowedTestProcessNames) -join ", "
} else {
    "n/a"
}

Write-Host "Current RansomwareDefense profile"
Write-Host "  active_profile: $(Format-Value $activeProfile)"
Write-Host "  dry_run: $(Format-Value $dryRun)"
Write-Host "  response_engine_enabled: $(Format-Value $responseEngineEnabled)"
Write-Host "  allow_process_termination: $(Format-Value $allowProcessTermination)"
Write-Host "  allow_controlled_test_termination: $(Format-Value $allowControlled)"
Write-Host "  target_directory: $(Format-Value $targetDirectory)"
Write-Host "  allowed_termination_process_name: $(Format-Value $allowedTerminationProcessName)"
