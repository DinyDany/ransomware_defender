# Live controller state only; this file is never part of measurement evidence.
function Set-MeasurementProgress {
    param(
        [ValidateSet('prepare', 'agent', 'measurement', 'drain', 'reports', 'export')][string]$Phase,
        [string]$Detail,
        [int]$Current = 0,
        [int]$Total = 0,
        [string]$Unit = '',
        [int]$DurationSeconds = 0
    )
    $path = $env:RANSOMWARE_DEFENSE_PROGRESS_PATH
    if ([string]::IsNullOrWhiteSpace($path)) { return }
    try {
        $now = [DateTimeOffset]::UtcNow.ToString('o')
        $previous = if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Raw | ConvertFrom-Json }
        $value = [ordered]@{
            request_id = $env:RANSOMWARE_DEFENSE_PROGRESS_ID
            phase = $Phase
            detail = $Detail
            updated_at = $now
            phase_started_at = if ($previous -and $previous.phase -eq $Phase) { $previous.phase_started_at } else { $now }
            current = $Current
            total = $Total
            unit = $Unit
            duration_seconds = $DurationSeconds
            activity_started_at = $now
        }
        $temporary = "$path.tmp"
        [IO.File]::WriteAllText($temporary, ($value | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temporary, $path, $true)
    } catch {
        # A display update must not interrupt measurement acquisition or export.
        Write-Warning "A folyamatjelző nem frissíthető: $($_.Exception.Message)"
    }
}
