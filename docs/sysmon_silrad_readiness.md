# Sysmon SILRAD readiness

The primary runtime detection path uses the SILRAD Sysmon ML model. The model was trained on multiple Sysmon event types, so runtime scoring is only meaningful if the local Sysmon configuration emits more than process creation events.

## Why Event ID 1 is not enough

Offline SILRAD verification can pass while runtime detection stays weak if the agent only receives Event ID 1. Controlled encryption is mostly visible through file and registry activity, but the model cannot score those signals when Sysmon does not log them.

Event ID 11 `File Create` and Event ID 23 `File Delete` are especially important for the controlled encryption measurement because they provide `TargetFilename`, which the runtime mapper normalizes into the SILRAD `TargetObject` feature. Without file events, the runtime feature vector mostly describes process creation and stays far away from the richer SILRAD ransomware rows.

## Important event codes

- `1` Process Create
- `7` Image Loaded
- `10` Process Access
- `11` File Create
- `12` Registry Object Create/Delete
- `13` Registry Value Set
- `22` DNS Query
- `23` File Delete

The runtime scorer is configured to evaluate SILRAD-relevant event codes: `1, 7, 10, 11, 12, 13, 17, 22, 23, 25`.

## Readiness check

Run:

```powershell
.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 60 -MaxEvents 5000 -OpenReport
```

Outputs:

- `logs\sysmon_readiness\sysmon_silrad_readiness_report.json`
- `logs\sysmon_readiness\sysmon_silrad_readiness_summary.md`

The script is read-only. It does not download Sysmon configuration and does not modify system-level Sysmon settings.

## Export current Sysmon configuration

Run:

```powershell
.\scripts\export_sysmon_current_config.ps1
```

Outputs:

- `logs\sysmon_readiness\current_sysmon_config.xml`
- `logs\sysmon_readiness\current_sysmon_config_summary.json`
- `logs\sysmon_readiness\current_sysmon_config_summary.md`

If export fails, run from an Administrator PowerShell and verify that `Sysmon.exe` or `Sysmon64.exe` is available through the Sysmon service path or `PATH`.

### No rules installed baseline

Sysmon can be installed without an active XML ruleset. In that case:

```text
No rules installed
```

This means there is no restorable XML configuration to export. The export script records this as:

- `export_successful: false`
- `xml_backup_available: false`
- `no_rules_installed: true`
- `backup_usable_for_restore: false`
- `raw_output_available: true`

The raw baseline is saved here:

```text
logs\sysmon_readiness\current_sysmon_config_raw.txt
```

A no-rules baseline commonly explains why readiness shows only Event ID `1` and `5`: Sysmon is present, but file, registry, process access, image load, and DNS rules are not configured broadly enough for SILRAD runtime validation.

Some Sysmon versions print current rules in a human-readable format instead of returning restorable XML through `Sysmon64.exe -c`. In that case the export script records `export_status: human_readable_config_only` and saves the raw output. Treat that raw file as evidence, not as a restore XML.

## SILRAD test configuration

The repository includes a focused test configuration:

```powershell
config\sysmon\sysmon_silrad_test_config.xml
```

It is designed for the RansomwareDefense measurement folder, especially:

```text
C:\RansomwareDefenseTest
```

It is not a production hardening configuration and not a complete enterprise Sysmon policy. It is a thesis/demo measurement helper for SILRAD runtime event coverage.

Validate it without applying:

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -ValidateOnly
```

Dry-run behavior without `-Apply`:

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1
```

Explicit apply from Administrator PowerShell:

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -Apply
```

If Sysmon currently has `No rules installed`, there is no XML restore backup. The script stops by default. To intentionally apply the SILRAD test configuration from this clean baseline, use:

```powershell
.\scripts\apply_sysmon_silrad_test_config.ps1 -Apply -AllowApplyWhenNoRulesInstalled
```

After applying, run:

```powershell
.\scripts\check_sysmon_silrad_readiness.ps1 -LastMinutes 10 -OpenReport
```

Only label a measurement as "after config" when `apply_sysmon_silrad_test_config.ps1` completed successfully. If the apply step failed or stopped at the no-rules safety prompt, the next measurement is still a pre-config/baseline measurement and should not be interpreted as SILRAD event coverage after configuration.

The apply script backs up the current configuration by default into:

```text
logs\sysmon_readiness\backups\<timestamp>\
```

## Restoring from backup

The apply script intentionally does not auto-restore. To restore manually, use the backed-up XML from an Administrator PowerShell with your local Sysmon executable, for example:

```powershell
Sysmon64.exe -c .\logs\sysmon_readiness\backups\<timestamp>\current_sysmon_config.xml
```

If your system uses `Sysmon.exe` instead of `Sysmon64.exe`, use that executable. Do not guess paths; inspect the Sysmon service path if needed.

## Interpreting results

- `ready`: Event ID 1 is present and file/registry coverage is present, or several SILRAD-relevant event types are present.
- `partial`: Event ID 1 is present, but file or registry event coverage is missing.
- `insufficient`: the Sysmon log is unavailable, empty, or does not contain enough SILRAD-relevant events.

If only Event ID 1 appears, SILRAD runtime detection is limited because the model is not receiving the file/registry event types used in the SILRAD ransomware samples.

## Measurement integration

The measurement runner can archive the readiness report:

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "SILRAD Sysmon readiness validation 20ms" `
  -MeasurementType "SILRAD Sysmon readiness validation" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -ControlledEncryptionWorkerDelayMs 20 `
  -RunSysmonReadinessCheck $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

When enabled, the run archive includes:

- `sysmon_silrad_readiness_report.json`
- `sysmon_silrad_readiness_summary.md`
