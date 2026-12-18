function Get-MeasurementTestDirectory {
    param([string]$Workspace)
    if ($env:RANSOMWARE_DEFENSE_CONTROLLER_RUN -ne '1') { return 'C:\RansomwareDefenseTest' }
    return Join-Path $Workspace 'test-files'
}
