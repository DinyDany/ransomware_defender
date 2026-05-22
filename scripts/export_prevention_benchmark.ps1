param(
    [string]$InputRoot = ".\logs\runs",
    [string]$OutputDirectory = ".\logs\prevention_benchmark",
    [int]$Latest = 0,
    [string]$MeasurementNameContains,
    [switch]$OpenReport
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")

function Resolve-RepoPath {
    param([string]$Path)

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return [System.IO.Path]::GetFullPath($Path)
    }

    return [System.IO.Path]::GetFullPath((Join-Path $repoRoot $Path))
}

function Read-JsonOrNull {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        Write-Warning "Skipping invalid JSON: $Path"
        return $null
    }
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

function Get-FirstValue {
    param($Object, [string[]]$Names)

    foreach ($name in $Names) {
        $value = Get-ObjectValue -Object $Object -Name $name
        if ($null -ne $value -and -not [string]::IsNullOrWhiteSpace([string]$value)) {
            return $value
        }
    }

    return $null
}

function Convert-ToNullableDouble {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    try {
        return [double]$Value
    } catch {
        return $null
    }
}

function Convert-ToNullableInt {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    try {
        return [int]$Value
    } catch {
        return $null
    }
}

function Convert-ToBoolOrNull {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }

    try {
        return [bool]$Value
    } catch {
        return $null
    }
}

function Get-DelayFromText {
    param([string]$Text)

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return $null
    }

    if ($Text -match '(?i)(?:benchmark[_\s-]*)?(\d+)\s*ms') {
        return [int]$Matches[1]
    }

    return $null
}

function Get-WorkerDelayMs {
    param(
        $Report,
        $Metadata,
        [string]$MeasurementName,
        [string]$RunArchivePath
    )

    $delay = Convert-ToNullableInt (Get-ObjectValue -Object $Report -Name "worker_delay_ms")
    if ($null -ne $delay) {
        return $delay
    }

    $delay = Convert-ToNullableInt (Get-ObjectValue -Object $Report -Name "controlled_encryption_worker_delay_ms")
    if ($null -ne $delay) {
        return $delay
    }

    $delay = Convert-ToNullableInt (Get-ObjectValue -Object $Metadata -Name "controlled_encryption_worker_delay_ms")
    if ($null -ne $delay) {
        return $delay
    }

    $delay = Get-DelayFromText -Text $MeasurementName
    if ($null -ne $delay) {
        return $delay
    }

    return Get-DelayFromText -Text (Split-Path -Leaf $RunArchivePath)
}

function Test-PreventionLikeRun {
    param($Report, $Metadata)

    $measurementType = [string](Get-ObjectValue -Object $Metadata -Name "measurement_type")
    $runPrevention = Get-ObjectValue -Object $Metadata -Name "run_controlled_encryption_prevention"
    $scenario = [string](Get-ObjectValue -Object $Report -Name "scenario")

    return $measurementType.IndexOf("prevention", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
        $runPrevention -eq $true -or
        $scenario.IndexOf("prevention", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -or
        ($scenario.IndexOf("controlled-real-encryption", [System.StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            $null -ne (Get-ObjectValue -Object $Report -Name "prevention_successful"))
}

function Get-Average {
    param([object[]]$Values)

    $numbers = @($Values | ForEach-Object { Convert-ToNullableDouble $_ } | Where-Object { $null -ne $_ })
    if ($numbers.Count -eq 0) {
        return $null
    }

    return [math]::Round((($numbers | Measure-Object -Average).Average), 3)
}

function Format-Value {
    param($Value)

    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return "n/a"
    }

    return [string]$Value
}

$resolvedInputRoot = Resolve-RepoPath $InputRoot
$resolvedOutputDirectory = Resolve-RepoPath $OutputDirectory
$thesisExportsRoot = [System.IO.Path]::GetFullPath((Join-Path $repoRoot "logs\thesis_exports")).TrimEnd('\') + "\"
if ($resolvedInputRoot.TrimEnd('\').StartsWith($thesisExportsRoot, [System.StringComparison]::OrdinalIgnoreCase) -or
    [string]::Equals($resolvedInputRoot.TrimEnd('\'), $thesisExportsRoot.TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Prevention benchmark reads only logs\runs archives. Do not use logs\thesis_exports as InputRoot."
}

if (-not (Test-Path -LiteralPath $resolvedInputRoot)) {
    throw "Input root not found: $resolvedInputRoot"
}

New-Item -ItemType Directory -Force -Path $resolvedOutputDirectory | Out-Null

$rows = Get-ChildItem -LiteralPath $resolvedInputRoot -Directory |
    ForEach-Object {
        $runDirectory = $_.FullName
        $preventionReportPath = Join-Path $runDirectory "controlled_encryption_prevention_report.json"
        if (-not (Test-Path -LiteralPath $preventionReportPath)) {
            return
        }

        $report = Read-JsonOrNull $preventionReportPath
        if (-not $report) {
            return
        }

        $metadata = Read-JsonOrNull (Join-Path $runDirectory "run_metadata.json")
        if (-not (Test-PreventionLikeRun -Report $report -Metadata $metadata)) {
            return
        }

        $measurementName = [string](Get-FirstValue -Object $metadata -Names @("measurement_name"))
        if (-not [string]::IsNullOrWhiteSpace($MeasurementNameContains) -and
            $measurementName.IndexOf($MeasurementNameContains, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
            return
        }

        $measurementId = [string](Get-FirstValue -Object $metadata -Names @("measurement_id"))
        if ([string]::IsNullOrWhiteSpace($measurementId)) {
            $measurementId = [string](Get-FirstValue -Object $report -Names @("measurement_id"))
        }
        if ([string]::IsNullOrWhiteSpace($measurementId)) {
            $measurementId = Split-Path -Leaf $runDirectory
        }

        $delayMs = Get-WorkerDelayMs -Report $report -Metadata $metadata -MeasurementName $measurementName -RunArchivePath $runDirectory

        [pscustomobject]@{
            measurement_id = $measurementId
            measurement_name = $measurementName
            measurement_type = [string](Get-FirstValue -Object $metadata -Names @("measurement_type"))
            active_profile = [string](Get-FirstValue -Object $report -Names @("active_profile"))
            dry_run = Convert-ToBoolOrNull (Get-FirstValue -Object $report -Names @("dry_run"))
            worker_delay_ms = $delayMs
            controlled_encryption_worker_delay_ms = $delayMs
            files_planned = Convert-ToNullableInt (Get-ObjectValue -Object $report -Name "files_planned")
            files_encrypted_before_first_warn = Convert-ToNullableInt (Get-ObjectValue -Object $report -Name "files_encrypted_before_first_warn")
            files_encrypted_before_first_block = Convert-ToNullableInt (Get-ObjectValue -Object $report -Name "files_encrypted_before_first_block")
            files_encrypted_before_termination = Convert-ToNullableInt (Get-ObjectValue -Object $report -Name "files_encrypted_before_termination")
            files_restored = Convert-ToNullableInt (Get-ObjectValue -Object $report -Name "files_restored")
            restore_successful = Convert-ToBoolOrNull (Get-ObjectValue -Object $report -Name "restore_successful")
            prevention_successful = Convert-ToBoolOrNull (Get-ObjectValue -Object $report -Name "prevention_successful")
            prevention_target_files_before_termination = Convert-ToNullableInt (Get-ObjectValue -Object $report -Name "prevention_target_files_before_termination")
            prevention_target_met = Convert-ToBoolOrNull (Get-ObjectValue -Object $report -Name "prevention_target_met")
            detection_latency_ms = Convert-ToNullableDouble (Get-ObjectValue -Object $report -Name "detection_latency_ms")
            first_warn_latency_ms = Convert-ToNullableDouble (Get-ObjectValue -Object $report -Name "first_warn_latency_ms")
            response_latency_ms = Convert-ToNullableDouble (Get-ObjectValue -Object $report -Name "response_latency_ms")
            controlled_termination_successful = Convert-ToBoolOrNull (Get-ObjectValue -Object $report -Name "controlled_termination_successful")
            real_action_result = [string](Get-ObjectValue -Object $report -Name "real_action_result")
            generated_at = [string](Get-FirstValue -Object $metadata -Names @("finished_at", "created_at"))
            run_archive_path = $runDirectory
        }
    } |
    Sort-Object @{ Expression = { $_.generated_at }; Descending = $true }, @{ Expression = { $_.measurement_id }; Descending = $true }

if ($Latest -gt 0) {
    $rows = @($rows | Select-Object -First $Latest)
} else {
    $rows = @($rows)
}
$rows = @($rows | Sort-Object @{ Expression = { if ($null -eq $_.worker_delay_ms) { [int]::MaxValue } else { $_.worker_delay_ms } } }, measurement_id)

$jsonPath = Join-Path $resolvedOutputDirectory "prevention_benchmark_summary.json"
$csvPath = Join-Path $resolvedOutputDirectory "prevention_benchmark_summary.csv"
$markdownPath = Join-Path $resolvedOutputDirectory "prevention_benchmark_summary.md"

$summary = [ordered]@{
    generated_at = (Get-Date).ToUniversalTime().ToString("o")
    input_root = $resolvedInputRoot
    latest = if ($Latest -gt 0) { $Latest } else { $null }
    measurement_name_contains = $MeasurementNameContains
    measurement_count = $rows.Count
    measurements = $rows
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $jsonPath -Encoding UTF8
$rows | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding UTF8

$best = $rows |
    Where-Object { $null -ne $_.files_encrypted_before_termination } |
    Sort-Object files_encrypted_before_termination, detection_latency_ms, response_latency_ms |
    Select-Object -First 1
$worst = $rows |
    Where-Object { $null -ne $_.files_encrypted_before_termination } |
    Sort-Object @{ Expression = "files_encrypted_before_termination"; Descending = $true }, @{ Expression = "detection_latency_ms"; Descending = $true } |
    Select-Object -First 1
$successfulCount = @($rows | Where-Object { $_.prevention_successful -eq $true }).Count
$targetMetCount = @($rows | Where-Object { $_.prevention_target_met -eq $true }).Count
$averageFilesBeforeTermination = Get-Average @($rows | ForEach-Object { $_.files_encrypted_before_termination })
$averageDetectionLatency = Get-Average @($rows | ForEach-Object { $_.detection_latency_ms })
$averageResponseLatency = Get-Average @($rows | ForEach-Object { $_.response_latency_ms })
$delayRows = @($rows | Where-Object { $null -ne $_.worker_delay_ms })
$smallestDelay = $delayRows | Sort-Object worker_delay_ms | Select-Object -First 1
$largestDelay = $delayRows | Sort-Object worker_delay_ms -Descending | Select-Object -First 1
$fastestSuccessful = $delayRows | Where-Object { $_.prevention_successful -eq $true } | Sort-Object worker_delay_ms | Select-Object -First 1
$fastestTargetMet = $delayRows | Where-Object { $_.prevention_target_met -eq $true } | Sort-Object worker_delay_ms | Select-Object -First 1

$markdown = New-Object System.Collections.Generic.List[string]
$markdown.Add("# Controlled Encryption Prevention Benchmark")
$markdown.Add("")
$markdown.Add("- Generated at: $((Get-Date).ToString("yyyy-MM-dd HH:mm:ss"))")
$markdown.Add("- Input root: $resolvedInputRoot")
$markdown.Add("- Measurements included: $($rows.Count)")
if ($Latest -gt 0) {
    $markdown.Add("- Latest limit: $Latest")
}
if (-not [string]::IsNullOrWhiteSpace($MeasurementNameContains)) {
    $markdown.Add("- Measurement name filter: $MeasurementNameContains")
}
$markdown.Add("")
$markdown.Add("| delay_ms | files_planned | encrypted_before_block | encrypted_before_termination | restored | prevention_successful | target_met | detection_latency_ms | response_latency_ms |")
$markdown.Add("|---:|---:|---:|---:|---:|---:|---:|---:|---:|")
foreach ($row in $rows) {
    $markdown.Add("| $(Format-Value $row.worker_delay_ms) | $(Format-Value $row.files_planned) | $(Format-Value $row.files_encrypted_before_first_block) | $(Format-Value $row.files_encrypted_before_termination) | $(Format-Value $row.files_restored) | $(Format-Value $row.prevention_successful) | $(Format-Value $row.prevention_target_met) | $(Format-Value $row.detection_latency_ms) | $(Format-Value $row.response_latency_ms) |")
}

$markdown.Add("")
$markdown.Add("## Evaluation")
$markdown.Add("")
if ($rows.Count -eq 0) {
    $markdown.Add("No controlled encryption prevention measurements were found.")
} else {
    $markdown.Add("- Best result: delay $(Format-Value $best.worker_delay_ms) ms, $(Format-Value $best.files_encrypted_before_termination) files encrypted before termination, measurement $($best.measurement_id).")
    $markdown.Add("- Worst result: delay $(Format-Value $worst.worker_delay_ms) ms, $(Format-Value $worst.files_encrypted_before_termination) files encrypted before termination, measurement $($worst.measurement_id).")
    $markdown.Add("- Prevention successful: $successfulCount / $($rows.Count).")
    $markdown.Add("- Prevention target met: $targetMetCount / $($rows.Count).")
    $markdown.Add("- Smallest delay tested: $(Format-Value $(if ($smallestDelay) { $smallestDelay.worker_delay_ms } else { $null })) ms.")
    $markdown.Add("- Largest delay tested: $(Format-Value $(if ($largestDelay) { $largestDelay.worker_delay_ms } else { $null })) ms.")
    $markdown.Add("- Fastest successful prevention delay: $(Format-Value $(if ($fastestSuccessful) { $fastestSuccessful.worker_delay_ms } else { $null })) ms.")
    $markdown.Add("- Fastest target-met delay: $(Format-Value $(if ($fastestTargetMet) { $fastestTargetMet.worker_delay_ms } else { $null })) ms.")
    $markdown.Add("- Average files encrypted before termination: $(Format-Value $averageFilesBeforeTermination).")
    $markdown.Add("- Average detection latency ms: $(Format-Value $averageDetectionLatency).")
    $markdown.Add("- Average response latency ms: $(Format-Value $averageResponseLatency).")
}

$markdown | Set-Content -LiteralPath $markdownPath -Encoding UTF8

Write-Host "Prevention benchmark exported:"
Write-Host "  $jsonPath"
Write-Host "  $csvPath"
Write-Host "  $markdownPath"
Write-Host "Measurements included: $($rows.Count)"

if ($OpenReport) {
    Start-Process $markdownPath
}
