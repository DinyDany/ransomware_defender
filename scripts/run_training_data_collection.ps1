param(
    [int]$Repetitions = 3,
    [bool]$CleanTestDirectory = $true,
    [int]$DelayBetweenScenariosSeconds = 2
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$targetDirectory = "C:\RansomwareDefenseTest"
$simulatorProject = Join-Path $repoRoot "simulator\RansomwareDefense.SafeSimulator"
$trainingCsv = Join-Path $repoRoot "logs\training\file_activity_training_windows.csv"
$appsettingsPath = Join-Path $repoRoot "agent-csharp\RansomwareDefense.Agent\appsettings.json"

$scenarios = @(
    "benign-small",
    "benign-editor",
    "benign-backup",
    "benign-document-editing",
    "benign-photo-import",
    "benign-project-build",
    "benign-package-restore",
    "benign-log-rotation",
    "benign-backup-large",
    "suspicious-mass-write",
    "suspicious-rename",
    "controlled-real-encryption"
)

$profile = "unknown"
if (Test-Path -LiteralPath $appsettingsPath) {
    $settings = Get-Content -LiteralPath $appsettingsPath -Raw | ConvertFrom-Json
    if ($settings.Profile) {
        $profile = [string]$settings.Profile
    }
}

Write-Host "RansomwareDefense file-activity training data collection"
Write-Host "Active profile: $profile"
Write-Host "Target directory: $targetDirectory"
Write-Host "Training CSV accumulates at: $trainingCsv"
Write-Host "Safety notice: only SafeSimulator scenarios are executed; controlled-real-encryption uses real AES only on simulator-created test files with restore metadata. No malware, ransomware, destructive operations on user files, or general process termination are used."

if (-not [string]::Equals($profile, "DemoSafe", [StringComparison]::OrdinalIgnoreCase)) {
    Write-Warning "Training data collection is intended for DemoSafe. The script will not change appsettings.json automatically."
}

New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $trainingCsv) | Out-Null
dotnet run --project $simulatorProject -- init-test-directory
if ($LASTEXITCODE -ne 0) {
    throw "SafeSimulator init-test-directory failed."
}

for ($iteration = 1; $iteration -le $Repetitions; $iteration++) {
    Write-Host ""
    Write-Host "Training collection iteration $iteration of $Repetitions"

    foreach ($scenario in $scenarios) {
        if ($CleanTestDirectory) {
            $simulatorDirectory = Join-Path $targetDirectory "SafeSimulator"
            if (Test-Path -LiteralPath $simulatorDirectory) {
                Remove-Item -LiteralPath $simulatorDirectory -Recurse -Force
            }
        }

        Write-Host "Running scenario: $scenario"
        dotnet run --project $simulatorProject -- $scenario
        if ($LASTEXITCODE -ne 0) {
            throw "SafeSimulator scenario failed: $scenario"
        }

        if ($DelayBetweenScenariosSeconds -gt 0) {
            Start-Sleep -Seconds $DelayBetweenScenariosSeconds
        }
    }
}

Write-Host ""
Write-Host "Training data collection finished."
Write-Host "Keep the C# agent running during collection so it can append labeled windows to:"
Write-Host "  $trainingCsv"
Write-Host "ControlledTerminationDemo is intentionally not part of this training data collection."
