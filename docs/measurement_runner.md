# Measurement runner guide

## Purpose

`run_measurement.ps1` is a unified measurement campaign runner that connects:

- metadata initialization
- safe simulator execution
- holdout collection/evaluation
- controlled termination demo
- report export
- dashboard export
- thesis package export

Use it when a measurement should be reproducible and traceable through a single `measurement_id`.

## Safety model

- In the `DemoSafe` profile, `DryRun=true` remains the expected default.
- `ControlledTerminationDemo` permits controlled termination only for the `RansomwareDefense.SafeWorker` process.
- `ControlledEncryptionDemo` permits controlled termination only for the `RansomwareDefense.SafeWorker` controlled encryption workload.
- The project does not run real malware.
- Controlled real encryption is used only as a bounded defensive test workload on simulator-created files in `C:\RansomwareDefenseTest`.
- The project does not add destructive file operations.
- The project does not perform general process termination.

## Prerequisites

Python API startup for ML and holdout measurements:

```powershell
cd C:\Users\KomPhone\Documents\GitHub\ransomware_defender\ml-python
.\.venv\Scripts\activate
python -m uvicorn src.inference_api:app --host 127.0.0.1 --port 8000
```

Manual Agent startup:

```powershell
cd C:\Users\KomPhone\Documents\GitHub\ransomware_defender
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
```

Or start the Agent through the runner:

```powershell
.\scripts\run_measurement.ps1 ... -StartAgent $true
```

When `-StartAgent $true` is used, the runner starts the Agent only if one is not already detected. If an Agent is already running, the existing process is reused and left running. If the runner starts its own Agent instance, it stops that same process at the end of the measurement or during cleanup after failure/cancellation.

## Basic DemoSafe measurement

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "DemoSafe measurement runner validation" `
  -MeasurementType "Measurement runner validation" `
  -Profile DemoSafe `
  -Repetitions 1 `
  -RunSafeTests $true `
  -OpenDashboard $true
```

## Holdout validation measurement

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "DemoSafe ML holdout validation" `
  -MeasurementType "ML holdout validation" `
  -Profile DemoSafe `
  -Repetitions 5 `
  -RunHoldoutCollection $true `
  -RunHoldoutEvaluation $true `
  -OpenDashboard $true
```

This measurement requires the Python API and the Agent. The holdout CSV is written to:

```text
logs\holdout\file_activity_holdout.csv
```

## Controlled termination demo

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled SafeWorker termination demo" `
  -MeasurementType "Controlled termination demo" `
  -Profile ControlledTerminationDemo `
  -RunControlledTerminationDemo $true `
  -OpenDashboard $true
```

This mode is valid only with the `ControlledTerminationDemo` profile. It can terminate only the `RansomwareDefense.SafeWorker` process. The `DemoSafe` profile must not be used for real process termination.

## Controlled encryption prevention

Before switching to this profile, stop all Agent and SafeWorker processes. The measurement runner checks the active profile but does not switch profiles automatically.

Check the active profile:

```powershell
.\scripts\print_current_profile.ps1
```

Switch to `ControlledEncryptionDemo`:

```powershell
.\scripts\switch_profile.ps1 -Profile ControlledEncryptionDemo
```

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled real encryption prevention" `
  -MeasurementType "Controlled encryption prevention" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -OpenDashboard $true
```

This mode uses a controlled SafeWorker process to run the `controlled-real-encryption` workload. The workload still requires `C:\RansomwareDefenseTest\.ransomware_defense_test_marker`, writes restore metadata under `logs\encryption_test`, and runs only on simulator-created test files. Real termination is allowed only for `RansomwareDefense.SafeWorker` after the worker state, target directory, safety marker, process name, and SafeWorker binary path checks pass. `DemoSafe` remains dry-run and logs what it would do.

The prevention result is written to:

```text
logs\controlled_encryption_prevention_report.json
```

Switch back to `DemoSafe` after the prevention measurement:

```powershell
.\scripts\switch_profile.ps1 -Profile DemoSafe
```

## Profile switching

Profile check:

```powershell
.\scripts\print_current_profile.ps1
```

Switch to DemoSafe:

```powershell
.\scripts\switch_profile.ps1 -Profile DemoSafe
```

Switch to ControlledEncryptionDemo:

```powershell
.\scripts\switch_profile.ps1 -Profile ControlledEncryptionDemo
```

Prevention measurement workflow:

1. Stop all Agent/SafeWorker processes.
2. Switch profile:

```powershell
.\scripts\switch_profile.ps1 -Profile ControlledEncryptionDemo
```

3. Run the measurement:

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled real encryption prevention validation" `
  -MeasurementType "Controlled encryption prevention" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -StartAgent $true `
  -AgentReadyTimeoutSeconds 60 `
  -OpenDashboard $true
```

4. Switch back:

```powershell
.\scripts\switch_profile.ps1 -Profile DemoSafe
```

## Output files

- `logs\run_metadata.json`
- `logs\test_evaluation_report.json`
- `logs\detection_report.json`
- `logs\alert_report.json`
- `logs\response_report.json`
- `logs\dashboard.html`
- `logs\thesis_exports\<measurement_id>\thesis_measurement_summary.md`
- `logs\thesis_exports\<measurement_id>\dashboard.html`
- `logs\simulator_runs\*.json`
- `logs\holdout\file_activity_holdout.csv`
- `logs\holdout\holdout_collection_summary.json`
- `logs\holdout\file_activity_holdout_evaluation_report.json`
- `logs\controlled_encryption_prevention_report.json`

## Measurement ID vs scenario run_id

Measurement ID:

- identifies a full measurement campaign
- example: `20260514_153000_demosafe_holdout_validation`

Scenario `run_id`:

- identifies one concrete simulator scenario execution
- example: `20260514144939_suspicious-rename`

The thesis export and dashboard use `measurement_id` as the primary identifier. Individual simulator JSON files keep their scenario `run_id`.

## Measurement scoping

`-CleanLogs $true` is optional. Reports must remain reproducible even when older files stay under `logs`.

The runner and export scripts scope measurement data as follows:

- files with `measurement_id` are included only when it matches the current measurement
- legacy files without `measurement_id` are included only when their own timestamp falls between `started_at` and `finished_at + 30 seconds`
- file creation/write time is used only as a fallback for legacy files that do not contain a timestamp
- `test_evaluation_report.json`, dashboard, thesis summary, and scenario run metadata are filtered to the current measurement

This prevents old `logs\simulator_runs`, stale scenario results, and previous JSONL decision lines from contaminating a new measurement export.

## Troubleshooting

### Agent is not running

Start the Agent manually, or use `-StartAgent $true` with the measurement runner.

Check detected Agent processes:

```powershell
Get-CimInstance Win32_Process |
  Where-Object { $_.CommandLine -like "*RansomwareDefense.Agent*" } |
  Select-Object ProcessId, Name, CommandLine
```

### Agent did not become ready

If `run_measurement.ps1` reports `Agent did not become ready`, check:

```text
logs\measurement_agent_stdout.log
logs\measurement_agent_stderr.log
logs\health_status.json
```

If stdout contains `Application started`, `health_status=healthy`, or `Health status healthy`, the Agent probably started correctly and the readiness detection path should be investigated. The runner also prints the Agent PID, whether the process is still running, stdout/stderr log paths, the last 30 stdout/stderr lines, and whether `health_status.json` exists.

You can increase the wait window:

```powershell
.\scripts\run_measurement.ps1 ... -StartAgent $true -AgentReadyTimeoutSeconds 90
```

### Python API unavailable

Start the FastAPI inference API from the `ml-python` directory before running ML or holdout measurements.

### events.jsonl is being used by another process

This usually means multiple Agent processes are running, or an export/script is reading or writing the log at the same time.

Check Agent processes:

```powershell
Get-CimInstance Win32_Process |
  Where-Object { $_.CommandLine -like "*RansomwareDefense.Agent*" } |
  Select-Object ProcessId, Name, CommandLine
```

If more than one Agent is listed, stop the duplicate Agent processes before starting the measurement again.

### Beragadt Agent leállítása

Ha egy korábbi mérés után kézzel szeretnéd leállítani a háttérben maradt Agent folyamatot:

```powershell
Get-CimInstance Win32_Process |
  Where-Object { $_.CommandLine -like "*RansomwareDefense.Agent*" } |
  ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
```

### Run ID: n/a

`Run ID: n/a` is no longer expected in thesis summaries. If it appears, check `logs\run_metadata.json` and rerun the measurement through `scripts\run_measurement.ps1` so the export pipeline receives a valid `measurement_id`.

## Recommended workflow

1. Python API indítása
2. Measurement runner futtatása
3. Dashboard ellenőrzése
4. Thesis export ellenőrzése
5. Eredmények archiválása

## Testing

Use the fast unit/default path during normal development. It excludes simulator and manual measurement paths that create many files or start SafeWorker:

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter "Category!=Integration&Category!=LongRunning&Category!=Manual"
```

If only compilation is needed:

```powershell
dotnet build
```

Script/integration tests:

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter "Category=Integration"
```

Long/manual tests:

```powershell
dotnet test .\agent-csharp\RansomwareDefense.Agent.Tests\RansomwareDefense.Agent.Tests.csproj --filter "Category=LongRunning|Category=Manual"
```
# Controlled Real Encryption Safety

The DemoSafe measurement can include `controlled-real-encryption`. This scenario uses real AES encryption only on simulator-created files in `C:\RansomwareDefenseTest`, requires `.ransomware_defense_test_marker`, writes key/IV restore metadata to `logs\encryption_test`, and supports `controlled-real-encryption-restore`.

It is a controlled defensive workload, not ransomware. It must not run on user directories, Desktop, Documents, full drives, or arbitrary recursive paths.
