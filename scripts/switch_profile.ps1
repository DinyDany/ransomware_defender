param(
    [Parameter(Mandatory = $true)]
    [string]$Profile,
    [switch]$Force,
    [switch]$PrintOnly
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$agentSettingsDirectory = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent"
$appsettingsPath = Join-Path $agentSettingsDirectory "appsettings.json"

function Read-JsonFile {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "JSON file not found: $Path"
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        throw "Invalid JSON file: $Path. $($_.Exception.Message)"
    }
}

function Format-Value {
    param($Value)

    if ($null -eq $Value) {
        return "n/a"
    }

    return [string]$Value
}

function Get-PropertyValue {
    param($Object, [string[]]$Names)

    if ($null -eq $Object) {
        return $null
    }

    foreach ($name in $Names) {
        $property = $Object.PSObject.Properties |
            Where-Object { [string]::Equals($_.Name, $name, [System.StringComparison]::OrdinalIgnoreCase) } |
            Select-Object -First 1
        if ($property) {
            return $property.Value
        }
    }

    return $null
}

function Get-ProfileFieldName {
    param($Object, [string]$Path)

    foreach ($name in @("ActiveProfile", "active_profile", "Profile")) {
        $property = $Object.PSObject.Properties |
            Where-Object { [string]::Equals($_.Name, $name, [System.StringComparison]::OrdinalIgnoreCase) } |
            Select-Object -First 1
        if ($property) {
            return $property.Name
        }
    }

    throw "No active profile field found in $Path. Expected one of: ActiveProfile, active_profile, Profile."
}

function Get-AvailableProfiles {
    $profiles = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $agentSettingsDirectory -Filter "appsettings.*.json" -File)) {
        if ([string]::Equals($file.Name, "appsettings.json", [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        $json = Read-JsonFile $file.FullName
        $fieldName = Get-ProfileFieldName -Object $json -Path $file.FullName
        $profileName = [string](Get-PropertyValue -Object $json -Names @($fieldName))
        if ([string]::IsNullOrWhiteSpace($profileName)) {
            $profileName = $file.BaseName.Substring("appsettings.".Length)
        }

        $profiles += [pscustomobject]@{
            Name = $profileName
            Path = $file.FullName
            Config = $json
        }
    }

    return @($profiles | Sort-Object Name)
}

function Get-ResponseConfig {
    param($Config)
    return Get-PropertyValue -Object $Config -Names @("Response", "response")
}

function Get-SafetySummary {
    param($Config)

    $response = Get-ResponseConfig $Config
    $allowedNames = @(Get-PropertyValue -Object $response -Names @("AllowedTestProcessNames", "allowed_test_process_names"))
    $allowedTerminationName = Get-PropertyValue -Object $response -Names @("AllowedTerminationProcessName", "allowed_termination_process_name")
    if ([string]::IsNullOrWhiteSpace([string]$allowedTerminationName) -and $allowedNames.Count -gt 0) {
        $allowedTerminationName = ($allowedNames -join ", ")
    }
    $targetDirectory = Get-PropertyValue -Object $Config -Names @("TargetDirectory", "target_directory")
    if ($null -eq $targetDirectory) {
        $watchDirectories = @(Get-PropertyValue -Object $Config -Names @("WatchDirectories", "watch_directories"))
        if ($watchDirectories.Count -gt 0) {
            $targetDirectory = $watchDirectories[0]
        }
    }

    return [pscustomobject]@{
        DryRun = Get-PropertyValue -Object $Config -Names @("DryRun", "dry_run")
        ResponseEngineEnabled = Get-PropertyValue -Object $response -Names @("EnableResponseEngine", "response_engine_enabled", "enable_response_engine")
        AllowProcessTermination = Get-PropertyValue -Object $response -Names @("AllowProcessTermination", "allow_process_termination")
        AllowControlledTestTermination = Get-PropertyValue -Object $response -Names @("AllowControlledTestTermination", "allow_controlled_test_termination")
        TargetDirectory = $targetDirectory
        AllowedTerminationProcessName = $allowedTerminationName
    }
}

function Write-ProfileSummary {
    param([string]$Label, $Config)

    $fieldName = Get-ProfileFieldName -Object $Config -Path $Label
    $summary = Get-SafetySummary $Config
    Write-Host "$Label"
    Write-Host "  active_profile: $(Format-Value (Get-PropertyValue -Object $Config -Names @($fieldName)))"
    Write-Host "  dry_run: $(Format-Value $summary.DryRun)"
    Write-Host "  response_engine_enabled: $(Format-Value $summary.ResponseEngineEnabled)"
    Write-Host "  allow_process_termination: $(Format-Value $summary.AllowProcessTermination)"
    Write-Host "  allow_controlled_test_termination: $(Format-Value $summary.AllowControlledTestTermination)"
    Write-Host "  target_directory: $(Format-Value $summary.TargetDirectory)"
    Write-Host "  allowed_termination_process_name: $(Format-Value $summary.AllowedTerminationProcessName)"
}

function Get-ProjectProcesses {
    try {
        $processes = @(Get-CimInstance Win32_Process -ErrorAction Stop | Where-Object {
            ([string]$_.CommandLine).IndexOf("RansomwareDefense.Agent", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            ([string]$_.CommandLine).IndexOf("RansomwareDefense.SafeWorker", [System.StringComparison]::OrdinalIgnoreCase) -ge 0
        } | Select-Object ProcessId, Name, CommandLine)
        return [pscustomobject]@{
            InspectionFailed = $false
            Processes = $processes
            ErrorMessage = $null
        }
    } catch {
        return [pscustomobject]@{
            InspectionFailed = $true
            Processes = @()
            ErrorMessage = $_.Exception.Message
        }
    }
}

function Assert-ControlledEncryptionProfileIsSafe {
    param($Config, [switch]$Force)

    $summary = Get-SafetySummary $Config
    $failures = @()

    if ($summary.DryRun -ne $false) {
        $failures += "DryRun should be false for ControlledEncryptionDemo."
    }
    if ($summary.AllowProcessTermination -ne $false) {
        $failures += "allow_process_termination / AllowProcessTermination must be false."
    }
    if ($summary.AllowControlledTestTermination -ne $true) {
        $failures += "allow_controlled_test_termination / AllowControlledTestTermination must be true."
    }
    if ($null -ne $summary.TargetDirectory -and
        -not [string]::Equals([string]$summary.TargetDirectory, "C:\RansomwareDefenseTest", [System.StringComparison]::OrdinalIgnoreCase)) {
        $failures += "target_directory / TargetDirectory must be C:\RansomwareDefenseTest."
    }
    if ($null -ne $summary.AllowedTerminationProcessName -and
        ([string]$summary.AllowedTerminationProcessName).IndexOf("RansomwareDefense.SafeWorker", [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
        $failures += "allowed termination process name must be RansomwareDefense.SafeWorker."
    }

    if ($failures.Count -eq 0) {
        return
    }

    Write-Warning "ControlledEncryptionDemo safety validation failed:"
    foreach ($failure in $failures) {
        Write-Warning "  $failure"
    }

    if (-not $Force) {
        throw "Refusing to switch to ControlledEncryptionDemo because safety validation failed. Use -Force only if this is intentional."
    }

    Write-Warning "FORCE was specified. Switching despite ControlledEncryptionDemo safety validation warnings."
}

function Assert-IsolatedLabProfileIsExplicit {
    param($Config, [switch]$Force)

    $summary = Get-SafetySummary $Config
    $scope = Get-PropertyValue -Object $Config -Names @("MonitoringScope", "monitoring_scope")
    $mode = Get-PropertyValue -Object $scope -Names @("Mode", "mode")
    $labOnly = Get-PropertyValue -Object $scope -Names @("LabOnly", "lab_only")
    $failures = @()

    if (-not [string]::Equals([string]$mode, "FullMachineLab", [System.StringComparison]::OrdinalIgnoreCase)) {
        $failures += "MonitoringScope.Mode must be FullMachineLab."
    }
    if ($labOnly -ne $true) {
        $failures += "MonitoringScope.LabOnly must be true."
    }
    if ($summary.AllowProcessTermination -eq $true) {
        $failures += "general AllowProcessTermination must remain false."
    }

    Write-Host ""
    Write-Host "WARNING:" -ForegroundColor Yellow
    Write-Host "IsolatedLabEnforced/ObserveOnly is a full-machine lab-only profile." -ForegroundColor Yellow
    Write-Host "Use only on isolated, network-disconnected lab machines." -ForegroundColor Yellow
    Write-Host "Never-kill denylist remains active for critical processes." -ForegroundColor Yellow
    Write-Host ""

    if ($failures.Count -eq 0) {
        return
    }

    Write-Warning "Isolated lab profile validation failed:"
    foreach ($failure in $failures) {
        Write-Warning "  $failure"
    }

    if (-not $Force) {
        throw "Refusing to switch to isolated lab profile because validation failed. Use -Force only if this is intentional."
    }
}

$availableProfiles = @(Get-AvailableProfiles)
$target = $availableProfiles |
    Where-Object { [string]::Equals($_.Name, $Profile, [System.StringComparison]::OrdinalIgnoreCase) } |
    Select-Object -First 1

if (-not $target) {
    Write-Error "Profile '$Profile' was not found. Available profiles: $(@($availableProfiles.Name) -join ', ')"
    exit 1
}

$currentConfig = Read-JsonFile $appsettingsPath
$currentFieldName = Get-ProfileFieldName -Object $currentConfig -Path $appsettingsPath
$previousProfile = [string](Get-PropertyValue -Object $currentConfig -Names @($currentFieldName))
$targetFieldName = Get-ProfileFieldName -Object $target.Config -Path $target.Path

if ($PrintOnly) {
    Write-ProfileSummary -Label "Current profile" -Config $currentConfig
    Write-Host ""
    Write-Host "Available profiles:"
    foreach ($profileInfo in $availableProfiles) {
        Write-Host "  - $($profileInfo.Name)"
    }
    Write-Host ""
    Write-ProfileSummary -Label "Target profile: $($target.Name)" -Config $target.Config
    return
}

$processInspection = Get-ProjectProcesses
if ($processInspection.InspectionFailed) {
    Write-Warning "Could not inspect running Agent/SafeWorker processes: $($processInspection.ErrorMessage)"
    if (-not $Force) {
        throw "Refusing to switch profile because running process inspection failed. Use -Force only if this is intentional."
    }
}

if (-not $processInspection.InspectionFailed -and @($processInspection.Processes).Count -gt 0) {
    Write-Warning "Stop running Agent/SafeWorker processes before switching profile."
    foreach ($process in @($processInspection.Processes)) {
        Write-Warning "  PID $($process.ProcessId) $($process.Name): $($process.CommandLine)"
    }

    if (-not $Force) {
        throw "Refusing to switch profile while Agent/SafeWorker processes are running. Use -Force only if this is intentional."
    }

    Write-Warning "FORCE was specified. No processes will be stopped automatically."
}

if ([string]::Equals($target.Name, "ControlledEncryptionDemo", [System.StringComparison]::OrdinalIgnoreCase)) {
    Write-Host ""
    Write-Host "WARNING:" -ForegroundColor Yellow
    Write-Host "ControlledEncryptionDemo is a controlled prevention profile." -ForegroundColor Yellow
    Write-Host "It may run with DryRun=false." -ForegroundColor Yellow
    Write-Host "It is allowed to terminate only RansomwareDefense.SafeWorker controlled test process." -ForegroundColor Yellow
    Write-Host "Use only with C:\RansomwareDefenseTest and the safety marker." -ForegroundColor Yellow
    Write-Host ""
    Assert-ControlledEncryptionProfileIsSafe -Config $target.Config -Force:$Force
}

if ([string]::Equals($target.Name, "IsolatedLabEnforced", [System.StringComparison]::OrdinalIgnoreCase) -or
    [string]::Equals($target.Name, "IsolatedLabObserveOnly", [System.StringComparison]::OrdinalIgnoreCase)) {
    Assert-IsolatedLabProfileIsExplicit -Config $target.Config -Force:$Force
}

$target.Config.$targetFieldName = $target.Name
$json = $target.Config | ConvertTo-Json -Depth 32
$json | Set-Content -LiteralPath $appsettingsPath -Encoding UTF8

$newConfig = Read-JsonFile $appsettingsPath
$newFieldName = Get-ProfileFieldName -Object $newConfig -Path $appsettingsPath
$newSummary = Get-SafetySummary $newConfig

Write-Host "Profile switched."
Write-Host "  Previous profile: $(Format-Value $previousProfile)"
Write-Host "  Active profile: $(Format-Value (Get-PropertyValue -Object $newConfig -Names @($newFieldName)))"
Write-Host "  DryRun: $(Format-Value $newSummary.DryRun)"
Write-Host "  Response engine enabled: $(Format-Value $newSummary.ResponseEngineEnabled)"
Write-Host "  Controlled termination allowed: $(Format-Value $newSummary.AllowControlledTestTermination)"
