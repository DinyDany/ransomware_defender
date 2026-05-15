# ransomware_defender

## DryRun C# agent prototype

This repository contains a defensive ransomware-behavior research prototype. The first C# agent version is logging-only and runs in `DryRun` mode. It does not stop processes, encrypt files, destroy files, or download malware samples.

### Prerequisites

- Windows 10 or Windows 11
- .NET 8 SDK
- A dedicated test directory:

```powershell
New-Item -ItemType Directory -Force C:\RansomwareDefenseTest
```

### Run

```powershell
cd agent-csharp
dotnet run --project .\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
```

The agent watches only the directories listed in `agent-csharp/RansomwareDefense.Agent/appsettings.json`. By default this is `C:\RansomwareDefenseTest`. If the directory does not exist, the agent creates it.

In a second PowerShell window, generate a few harmless test events inside the configured test directory:

```powershell
Set-Content C:\RansomwareDefenseTest\sample.txt "hello"
Add-Content C:\RansomwareDefenseTest\sample.txt "world"
Rename-Item C:\RansomwareDefenseTest\sample.txt sample-renamed.txt
Remove-Item C:\RansomwareDefenseTest\sample-renamed.txt
```

Logs are written to:

- `logs\events.jsonl`
- `logs\features.csv`
- `logs\detection_report.json`
- `logs\alerts.jsonl`
- `logs\alert_report.json`
- `logs\response_actions.jsonl`
- `logs\response_report.json`
- `logs\health_status.json`

### Test

```powershell
dotnet test agent-csharp\RansomwareDefense.sln
```

## Measurement runner

`scripts\run_measurement.ps1` is the unified entry point for a complete measurement campaign. It initializes `logs\run_metadata.json`, checks the expected profile and services, runs the selected safe measurement steps, exports reports, refreshes `logs\dashboard.html`, and creates a thesis export package.

Full usage guide:

- [docs\measurement_runner.md](docs/measurement_runner.md)

Prerequisites:

- .NET 8 SDK
- The configured test directory, usually `C:\RansomwareDefenseTest`
- The C# Agent running, or `-StartAgent $true` so the runner can start it
- The Python FastAPI inference API running for ML, holdout collection, or holdout evaluation measurements

Start the Python API when the measurement type depends on ML or holdout validation:

```powershell
cd C:\Users\KomPhone\Documents\GitHub\ransomware_defender\ml-python
.\.venv\Scripts\activate
python -m uvicorn src.inference_api:app --host 127.0.0.1 --port 8000
```

Start the Agent manually:

```powershell
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
```

Or let the runner start it when no Agent is already running:

```powershell
.\scripts\run_measurement.ps1 -MeasurementName "DemoSafe measurement runner validation" -MeasurementType "Measurement runner validation" -StartAgent $true
```

Use `-StartAgent $true` for local DemoSafe or controlled thesis measurements when you want the runner to start the Agent and write Agent stdout/stderr to `logs\measurement_agent_stdout.log` and `logs\measurement_agent_stderr.log`. If an Agent is already detected, the runner reuses it instead of starting a duplicate.

Results are written under `logs\`, including `logs\run_metadata.json`, `logs\test_evaluation_report.json`, `logs\detection_report.json`, `logs\alert_report.json`, `logs\response_report.json`, `logs\dashboard.html`, `logs\simulator_runs\*.json`, optional holdout files under `logs\holdout\`, and the thesis package under `logs\thesis_exports\<measurement_id>\`.

The Measurement ID appears in `logs\run_metadata.json`, the dashboard header, exported reports, and thesis summary. A Measurement ID identifies the whole measurement campaign, for example `20260514_153000_demosafe_holdout_validation`. A scenario `run_id` identifies one concrete simulator scenario run, for example `20260514144939_suspicious-rename`.

### Final Measurement Workflow

The final thesis measurement is a two-step export: first run the normal `DemoSafe` DryRun measurement, then run the separate `ControlledTerminationDemo` SafeWorker-only demonstration. The export script does not change `appsettings.json`; check and switch the profile manually, then restart the agent.

Full workflow:

- `docs\final_measurement_workflow.md`

Quick command pattern:

```powershell
.\scripts\print_current_profile.ps1
.\scripts\clear_measurement_logs.ps1
.\scripts\run_safe_tests.ps1 -CleanLogs $true
.\scripts\export_test_report.ps1
.\scripts\export_dashboard.ps1 -MeasurementName "DemoSafe thesis measurement" -MeasurementType "DemoSafe safe test" -MeasurementId "20260509_final_DemoSafe"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
.\scripts\export_final_measurement_package.ps1 -MeasurementName "20260509_final"

# After manually switching to ControlledTerminationDemo and restarting the agent:
.\scripts\clear_measurement_logs.ps1
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-termination-demo
.\scripts\export_controlled_termination_report.ps1
.\scripts\export_test_report.ps1
.\scripts\export_dashboard.ps1 -MeasurementName "Controlled termination thesis measurement" -MeasurementType "Controlled termination demo" -MeasurementId "20260509_final_ControlledTerminationDemo"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
.\scripts\export_final_measurement_package.ps1 -MeasurementName "20260509_final"
```

The combined overview is written to:

```text
logs\final_measurements\<MeasurementName>\final_measurement_overview.md
```

Use `scripts\clear_measurement_logs.ps1` before each thesis measurement stage to avoid mixing current `logs\` data from DemoSafe and ControlledTerminationDemo runs. The script preserves archives under `logs\runs`, `logs\thesis_exports`, `logs\final_measurements`, and preserves `logs\training\file_activity_training_windows.csv` unless `-ClearTrainingData $true` is explicitly used.

If thesis export appears to pick an old archive or validation folder, pass the intended source explicitly:

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

### Safety

- Keep `DryRun` set to `true` for this prototype.
- Use only disposable files in the configured test directory.
- Do not run real malware samples as part of this prototype.
- The current response policy only logs `allow`, `warn`, or `block` decisions. A `block` decision is recorded as "would block" in DryRun mode.

### Sysmon Direction

SILRAD is a Sysmon-based dataset. The C# agent now has a Sysmon-compatible extension point through `SysmonEventMonitor`, `SysmonEventRecord`, `SysmonFeatureMapper`, and `FeatureColumnProvider`.

The current `FileActivityMonitor` remains a simple aggregated behavior demo. It is useful for exercising DryRun logging and the response pipeline, but its aggregate CSV features are not the same schema as the SILRAD model.

The SILRAD model expects Sysmon-style feature columns from `ml-python\models\silrad_feature_columns.json`. When `EnableSysmonEventMonitor` is enabled and `Model:Mode` is `REST`, each supported Sysmon event is now logged as `sysmon_event`, mapped through `SysmonFeatureMapper`, sent to the local FastAPI `/predict` endpoint, and logged again as a `response_decision` event. These Sysmon decisions use `source = REST_SYSMON`; if the REST API is unavailable, the agent logs a safe fallback decision with `source = MOCK_FALLBACK_SYSMON` or `REST_UNAVAILABLE_SYSMON`.

Sysmon monitoring is controlled in `agent-csharp\RansomwareDefense.Agent\appsettings.json`:

```json
"Monitoring": {
  "EnableSysmonEventMonitor": true
},
"SysmonFiltering": {
  "IgnoreImages": [
    "C:\\Program Files\\Git\\",
    "C:\\Users\\KomPhone\\AppData\\Local\\Programs\\Microsoft VS Code\\"
  ],
  "IgnoreEventCodes": [],
  "OnlyEvaluateEventCodes": [1, 11, 15, 22],
  "LogIgnoredEvents": false
},
"Model": {
  "Mode": "REST",
  "RestEndpoint": "http://127.0.0.1:8000/predict"
}
```

Set `EnableSysmonEventMonitor` to `false` to disable Sysmon monitoring without changing the FileActivity demo. To reduce development-machine noise, add process path prefixes to `SysmonFiltering:IgnoreImages`; the default example excludes Git and VS Code paths. `OnlyEvaluateEventCodes` limits which Sysmon event IDs are mapped and sent to the model. With `LogIgnoredEvents=false`, filtered events are not written to `events.jsonl`.

To experiment with Sysmon manually:

1. Download Sysmon from Microsoft Sysinternals.
2. Install it manually with a trusted configuration in a controlled test environment.
3. Confirm the Windows Event Log exists: `Microsoft-Windows-Sysmon/Operational`.
4. Set `EnableSysmonEventMonitor` to `true` in `agent-csharp\RansomwareDefense.Agent\appsettings.json`.

The program does not install Sysmon automatically. If Sysmon is missing or the log is not readable, the agent logs a warning and continues with the FileActivityMonitor path.

DryRun remains the only response mode in this prototype. Sysmon predictions only write JSON log entries; the agent does not stop processes or modify files.

### Detection Report

The agent writes a compact detection summary to `logs\detection_report.json` about every 30 seconds and again on shutdown. The report is built from `response_decision` events and includes total decisions, allow/warn/block counts, average and maximum ransomware probability, and the top suspicious process images.

The report also keeps detailed `blocked_events` and `warn_events` lists. These entries include the decision timestamp, source, probability, threshold, reason, DryRun action, Sysmon image/process/event metadata when available, and feature details. FileActivity window decisions do not have a process image, so the report labels them as `file_activity_window` and preserves `total_events` plus `estimated_write_intensity`.

For thesis measurements, keep the Python API and C# agent running, perform controlled benign test activity, then archive `events.jsonl`, `features.csv`, and `detection_report.json` with the matching configuration. The JSONL file keeps the full event trail, while the report documents the detection outcomes and makes before/after comparison easier when changing Sysmon filters or model thresholds.

Warn and block decisions also create user-facing DryRun alerts in `logs\alerts.jsonl`. The companion `logs\alert_report.json` summarizes medium/high alert counts, latest alerts, and top alert sources. This is useful in thesis demonstrations because the detailed decision trail remains in `events.jsonl`, while the alert files show only operator-visible warnings.

Console notifications for alerts are controlled by:

```json
"Notifications": {
  "EnableConsoleNotifications": true,
  "EnableWindowsToastNotifications": false,
  "MinSeverity": "medium",
  "CooldownSeconds": 10
}
```

`MinSeverity` can be `medium`, `high`, or `none`. Cooldown suppresses repeated console notifications from the same source/severity pair, but all warn/block alerts are still written to `alerts.jsonl`. Notifications are DryRun-only and do not stop processes.

### Response Engine

High/block alerts also pass through a DryRun Response Engine. It records what would happen in a future enforcement version, but it does not stop processes or modify files.

```json
"Response": {
  "DryRun": true,
  "EnableResponseEngine": true,
  "AllowProcessTermination": false,
  "AllowControlledTestTermination": false,
  "AllowedTestProcessNames": [
    "RansomwareDefense.SafeWorker"
  ]
}
```

Response outputs:

- `logs\response_actions.jsonl`
- `logs\response_report.json`

`AllowProcessTermination=false` is an explicit safety guard. In the default `DemoSafe` profile, the prototype records planned actions only.

### Controlled Termination Demo

The project includes a separate harmless worker process for a controlled response demonstration:

- `simulator\RansomwareDefense.SafeWorker`

This worker only creates, edits, and renames plain text files under `C:\RansomwareDefenseTest`. It does not encrypt files, destroy files, download malware, or touch user/system files.

To use the demo, switch `agent-csharp\RansomwareDefense.Agent\appsettings.json` to:

```json
"Profile": "ControlledTerminationDemo"
```

Then build the solution, start the Python API and C# agent, and run:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-termination-demo
```

Real termination is allowed only when all safety gates pass:

- `Response:DryRun = false`
- `AllowControlledTestTermination = true`
- target process name is exactly `RansomwareDefense.SafeWorker`
- process image/path identifies the SafeWorker binary

The simulator writes `logs\controlled_worker_state.json` so the response engine can associate a file-activity block decision with the SafeWorker process ID. The test evaluation uses `expected_result: controlled_termination`; the demo passes when a block decision occurs or the response report records `successful_test_terminations >= 1`.

After the demo, export the dedicated controlled termination report:

```powershell
.\scripts\export_controlled_termination_report.ps1
```

This writes:

```text
logs\controlled_termination_report.json
```

The report summarizes the SafeWorker PID/path, whether controlled termination was attempted and successful, the response engine result, denied terminations, and the safety checks. It is intended for the thesis demonstration package and is also shown in the HTML dashboard when present.

All other processes are denied and logged as planned/denied actions. Browsers, editors, terminals, system processes, and unknown processes are never terminated by this prototype. After the demo, switch back to:

```json
"Profile": "DemoSafe"
```

Restart the agent after switching profiles so the safe DemoSafe settings are active again.

### Health Check

The agent writes a startup and periodic component health report to:

- `logs\health_status.json`

The health check verifies the local Python API `/health` endpoint, Sysmon Event Log availability, SILRAD feature column loading, log directory writability, DryRun configuration, and Response Engine safety settings.

Status values:

- `healthy`: critical components are available and no warnings were found.
- `degraded`: the prototype can keep running, but something needs attention, such as an unavailable Python API or missing Sysmon log.
- `unhealthy`: a critical problem was found, such as an unwritable logs directory or invalid safety configuration.

If the Python API is unavailable, `REST_SYSMON` scoring may fall back safely and the agent keeps running. If Sysmon is unavailable while Sysmon monitoring is enabled, the agent reports `degraded` instead of crashing. DryRun remains the expected operating mode.

### Configuration Profiles

The agent supports named configuration profiles through the `Profile` key in `agent-csharp\RansomwareDefense.Agent\appsettings.json`:

```json
"Profile": "DemoSafe"
```

Available profiles:

- `DemoSafe`: recommended for thesis demonstrations. DryRun is enabled, FileActivity and Sysmon monitoring are enabled, REST ML scoring is used, console notifications are shown, ignored Sysmon events are not logged, and process termination is disabled.
- `Research`: same safe DryRun behavior, but with more verbose logging and `SysmonFiltering:LogIgnoredEvents=true` for analysis.
- `QuietMonitoring`: same monitoring and REST model path, but console notifications are disabled and `MinSeverity=none` for background observation.
- `ControlledTerminationDemo`: special demonstration profile for a self-owned harmless test process only. It disables DryRun for the response engine path, but real termination is still limited to `RansomwareDefense.SafeWorker`; switch back to `DemoSafe` immediately after the controlled demo.

Profile files live beside the main config:

- `appsettings.DemoSafe.json`
- `appsettings.Research.json`
- `appsettings.QuietMonitoring.json`
- `appsettings.ControlledTerminationDemo.json`

To switch profile, change `Profile` and restart the agent. Unknown profile names fall back to `DemoSafe` with a warning. `AllowProcessTermination=true` is rejected by the validator in this prototype; the system remains DryRun-only.

### Safe Test Scenarios

The `simulator\RansomwareDefense.SafeSimulator` project provides harmless thesis-demo scenarios that only create, edit, copy, or rename plain text test files under `C:\RansomwareDefenseTest`. It does not encrypt files, destroy files, download malware, or stop processes.

Example:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-small
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- suspicious-mass-write
```

Each run writes a summary to `logs\simulator_runs` and marker events to `logs\events.jsonl` with a shared `run_id`. The agent writes `logs\test_evaluation_report.json` beside `logs\detection_report.json`; this report groups decisions by simulator scenario and marks `test_passed` according to the expected benign or suspicious outcome. Full instructions are in `docs\test_scenarios.md`.

For these scenarios, Sysmon decisions remain ML-based through the Python SILRAD API (`REST_SYSMON`), while aggregated FileActivity windows are evaluated by a separate heuristic scorer (`FILE_ACTIVITY_HEURISTIC`). This separation keeps the Sysmon ML path intact and reduces false positives from benign high-volume editing or backup-style activity.

### Process Attribution v1

The agent includes an experimental process attribution layer for reporting and analysis. It tries to attach `FILE_ACTIVITY_HEURISTIC` windows to a likely process candidate using:

- ControlledTerminationDemo SafeWorker state, when that profile is active.
- Recent process starts observed by `ProcessMonitor`.
- Sysmon process create events observed by `SysmonEventMonitor`.

Attribution is heuristic and explainable. It reports candidate process name, PID, image path, confidence, and reason in decision, alert, detection, and response reports. It is not used for general process termination. ControlledTerminationDemo still uses its separate SafeWorker-only safety checks.

### Safe Test Automation

Run all safe scenarios in sequence:

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $true
```

Run the benign baseline / false positive measurement:

```powershell
.\scripts\run_benign_baseline_tests.ps1
```

This runs only benign scenarios, including document editing, photo import, project build/cache activity, package restore/cache activity, log rotation, and larger backup-like file creation. It writes:

```text
logs\benign_baseline_report.json
```

The report counts `false_positive_blocks` and `false_positive_warnings`. A benign block is a false positive and should be investigated; warnings are allowed for the more intensive `allow_or_warn` scenarios and document the detector sensitivity.

The benign baseline report also includes `false_positive_analysis`. Failed benign scenarios list their maximum file-event volume, write intensity, create/change/rename counts, heuristic reasons, ML probabilities, ML decisions, and a likely false-positive category such as `build_or_cache_activity`. For `benign-project-build`, the recommended next step is to collect more benign build/cache samples before changing the global block policy.

The file activity heuristic has a build/cache-like downgrade path for high create/change volume when rename/delete activity remains low and the paths/extensions look like normal build output (`bin`, `obj`, `cache`, `tmp`, `node_modules`, `dist`, `build`, `target`, `packages`, `.dll`, `.pdb`, `.obj`, `.cache`, `.tmp`, `.log`). This is not a whitelist and does not use the scenario name as a runtime decision shortcut. Mass rename, mass delete, suspicious extension changes, or extreme sustained write intensity can still produce `block`.

### File Activity ML Pipeline

The Sysmon/SILRAD model remains a separate ML path for Sysmon events. The FileActivity path now also has an optional training pipeline for 5-second file-activity windows collected by the C# agent. This is intended to reduce false positives over time, not to replace the current safety heuristic yet.

Collect labeled local windows in DemoSafe mode while the C# agent is running:

```powershell
.\scripts\run_training_data_collection.ps1
```

For a larger benign/suspicious safe dataset, use the extended collector. It defaults to 10 repetitions and preserves the existing training CSV unless `-ClearTrainingData $true` is explicitly provided:

```powershell
.\scripts\run_training_data_collection_extended.ps1
```

It writes:

```text
logs\training\training_data_collection_summary.json
```

This appends labeled windows to:

```text
logs\training\file_activity_training_windows.csv
```

Train and evaluate the file-activity-window model:

```powershell
.\scripts\train_file_activity_model.ps1
```

Outputs:

- `ml-python\models\file_activity_window_model.joblib`
- `ml-python\models\file_activity_window_preprocessor.joblib`
- `ml-python\models\file_activity_window_feature_columns.json`
- `ml-python\models\file_activity_model_metadata.json`
- `ml-python\reports\file_activity_model_metrics.json`
- `ml-python\reports\file_activity_threshold_evaluation.csv`
- `ml-python\reports\file_activity_model_evaluation.json`

Verify metadata output:

```powershell
Get-Content .\ml-python\models\file_activity_model_metadata.json
```

The file-activity model validation now uses grouped splitting when possible. If `run_id` is available, all windows from the same simulator run stay together in either train or test; otherwise the pipeline falls back to `scenario` grouping, and only then to row-level random split with a leakage warning. This makes high metrics easier to interpret because similar windows from the same run are not mixed across train and test.

Holdout collection (new data not used for training):

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true
```

This writes:

```text
logs\holdout\file_activity_holdout.csv
logs\holdout\holdout_collection_summary.json
```

The script can automatically start the agent with `-StartAgent $true`. If you prefer to manage the agent yourself:

```powershell
# Terminal 1: Start the agent
dotnet run --project .\agent-csharp\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj

# Terminal 2: Run collection (the agent must already be running)
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5
```

If collection produces 0 rows, check `logs\holdout\holdout_collection_summary.json` for diagnostics:

```json
{
  "collection_successful": false,
  "error_message": "No holdout feature rows were collected. Make sure the agent is running...",
  "agent_was_running": true,
  "training_data_mode_effective": "Holdout",
  "holdout_csv_exists": false
}
```

See `docs\holdout_collection_troubleshooting.md` for detailed help.

Evaluate the holdout CSV with the already trained model:

```powershell
.\scripts\evaluate_file_activity_holdout.ps1
```

This writes `logs\file_activity_model_holdout_report.json` and checks for run_id overlap between training and holdout.

Full ML holdout validation sequence:

Training:

```powershell
.\scripts\run_training_data_collection_extended.ps1 -Repetitions 10
.\scripts\train_file_activity_model.ps1
```

Holdout:

```powershell
.\scripts\run_file_activity_holdout_collection.ps1 -Repetitions 5 -StartAgent $true
.\scripts\evaluate_file_activity_holdout.ps1
```

Export:

```powershell
.\scripts\export_dashboard.ps1 -InputDirectory .\logs -MeasurementName "DemoSafe ML holdout validation" -MeasurementType "ML holdout validation"
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

The FastAPI server exposes an optional endpoint:

```text
POST /predict-file-activity
```

The C# agent can call it only when this config is enabled:

```json
"FileActivityModel": {
  "EnableFileActivityModel": true,
  "Endpoint": "http://127.0.0.1:8000/predict-file-activity",
  "WarnThreshold": 0.3,
  "BlockThreshold": 0.7,
  "ReportingOnly": true
}
```

In v1 this model is reporting-only. Its probability and decision are written beside the existing `FILE_ACTIVITY_HEURISTIC` decision, but it does not override the final allow/warn/block decision and does not trigger process termination. The agent also writes:

- `heuristic_decision`
- `ml_decision`
- `decision_agreement`
- `decision_disagreement_type`
- `logs\file_activity_model_comparison_report.json`

Use this comparison report to prepare later decision fusion work. `ml_higher` means the ML model suggested a higher severity than the heuristic; `heuristic_higher` means the heuristic was stricter.

The comparison report includes `scenario_breakdown` and scenario metadata on `latest_disagreements` so false positive cases can be analyzed per SafeSimulator scenario. Scenario names are used only for reporting and data analysis, not as runtime decision features.

Each automated run creates a timestamped archive under:

```text
logs\runs\<timestamp>_<profile>\
```

The archive contains the JSONL logs, reports, simulator summaries, health status, exported markdown/CSV summaries, and `run_metadata.json`.
It also includes `dashboard.html`, a local static dashboard for thesis demonstrations.

Final measurement workflow: `docs/final_measurement_workflow.md`

Export thesis-friendly markdown and CSV summaries from `logs\test_evaluation_report.json` manually:

```powershell
.\scripts\export_test_report.ps1
```

Or export summaries into a specific directory:

```powershell
.\scripts\export_test_report.ps1 -OutputDirectory .\logs\runs\20260507_210000_DemoSafe
```

Generated files:

- `logs\test_evaluation_summary.md`
- `logs\test_evaluation_summary.csv`

Generate a dashboard from current `logs\`:

```powershell
.\scripts\export_dashboard.ps1 -MeasurementName "Benign baseline after file-activity ML training" -MeasurementType "Benign baseline" -MeasurementId "20260511_005156"
```

Generate a dashboard from an archived run:

```powershell
.\scripts\export_dashboard.ps1 -InputDirectory ".\logs\runs\20260507_210000_DemoSafe" -OutputFile ".\logs\runs\20260507_210000_DemoSafe\dashboard.html"
```

Open `dashboard.html` directly in a browser. It is a static offline file with embedded CSS and no CDN or internet dependency. The dashboard summarizes system health, test results, detection counts, alerts, and DryRun response actions. Missing report files are shown on the dashboard instead of causing the export to fail.

The dashboard header now shows the measurement identity: measurement name, measurement type, measurement ID, active profile, DryRun state, export source, and the raw source directory as secondary information. If DemoSafe logs also contain controlled termination evidence, the dashboard shows a mixed/stale data warning. For thesis use, export DemoSafe and ControlledTerminationDemo as separate measurement stages.

The dashboard is not a live monitor. The System Health section shows the latest `health_status.json` snapshot written by the running agent. It includes the health timestamp, age in seconds, and a freshness flag. If the health data is older than 60 seconds, the dashboard shows a warning that Python API, Sysmon, and Response Engine values may be stale. To refresh this section, keep the agent running so it can update `logs\health_status.json`, then regenerate the dashboard.

Timestamp formatting is intentionally split by audience. JSON and JSONL reports keep ISO timestamps for machine processing, while HTML and Markdown exports render local human-readable dates in `MM/dd/yyyy HH:mm:ss` format.

List archived runs:

```powershell
.\scripts\list_test_runs.ps1
```

Compare two archived runs:

```powershell
.\scripts\compare_test_runs.ps1 -RunA 20260507_210000_DemoSafe -RunB 20260507_213000_Research
```

The comparison script prints a scenario table and writes `logs\run_comparison_<timestamp>.md`.

Export a thesis measurement package from the current `logs\` reports:

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory .\logs
```

By default this creates:

```text
logs\thesis_exports\<timestamp>\
```

The package includes the dashboard, markdown/CSV summaries, JSON reports, optional run metadata, and `thesis_measurement_summary.md`, a Hungarian text summary suitable for thesis notes or demo handout material. To export from a run archive:

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory ".\logs\runs\20260507_210000_DemoSafe"
```

To export from a final measurement profile folder:

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory ".\logs\final_measurements\<measurement>\<profile>"
```

When exporting from the root `logs\` folder, `run_metadata.json` is optional because it is only created inside timestamped run archives. When exporting from `logs\runs\<run_id>\`, `run_metadata.json` is expected and will be reported as missing if absent.

## Python ML baseline

The `ml-python` module trains a baseline `RandomForestClassifier` from local SILRAD CSV files. It never downloads datasets automatically.

Default SILRAD files:

- `SILRAD-dataset-SILRAD-1.0\fasttext-trainmodel.csv`
- `SILRAD-dataset-SILRAD-1.0\fasttext-testmodel.csv`
- `SILRAD-dataset-SILRAD-1.0\fasttext-all-nofamily.csv`

SILRAD uses `class` as the label column:

- `0` = goodware
- `1` = ransomware

Install dependencies:

```powershell
cd ml-python
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
```

Train and export:

```powershell
python src\train_model.py
python src\evaluate_model.py
python src\predict_silrad_csv.py --input ..\SILRAD-dataset-SILRAD-1.0\fasttext-testmodel.csv
python src\export_onnx.py --output models\silrad_random_forest.onnx
```

Training writes `models\silrad_feature_columns.json`, which the C# Sysmon-compatible mapper uses to preserve the same feature order as Python training.

Evaluation also performs threshold tuning for ransomware probability values from `0.10` to `0.70` and writes:

- `reports\threshold_evaluation.csv`
- `models\model_metadata.json` with `recommended_threshold`

For ransomware defense, recall is especially important because missed detections are costly. Lowering the probability threshold can catch more ransomware-like rows, while usually increasing false positives; the report makes that tradeoff visible.

### Local Inference API

Start the Python API from the `ml-python` directory:

```powershell
cd ml-python
python -m uvicorn src.inference_api:app --reload --host 127.0.0.1 --port 8000
```

Health check:

```text
http://127.0.0.1:8000/health
```

The `/predict` endpoint accepts a SILRAD-style feature dictionary. Missing features are filled with `0`, and extra features are ignored:

```json
{
  "features": {
    "event.code": 1,
    "CallTrace": 0,
    "CommandLine": 0
  }
}
```

Smoke-test the endpoint from another terminal:

```powershell
cd ml-python
python src\test_inference_api.py
```

The C# agent can be configured to call this endpoint through:

```json
"Model": {
  "Mode": "REST",
  "RestEndpoint": "http://127.0.0.1:8000/predict"
}
```

If the API is not reachable, the C# `RestModelScorer` logs a warning and falls back to the safe mock scorer. DryRun remains enabled; no process is stopped.

### Controlled Real Encryption Workload

`controlled-real-encryption` is a defensive test workload for encryption-behavior detection. It uses real AES encryption only on SafeSimulator-created test files under `C:\RansomwareDefenseTest`, requires the safety marker `C:\RansomwareDefenseTest\.ransomware_defense_test_marker`, writes local restore metadata under `logs\encryption_test`, and can be restored with:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- init-test-directory
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-real-encryption
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-real-encryption-restore
```

This is not ransomware and must not be used on Desktop, Documents, a full drive, user data, or arbitrary recursive paths. The restore metadata is stored only for test recovery.

### Controlled Real Encryption Prevention

`ControlledEncryptionDemo` measures whether the Agent can warn/block and then stop only the controlled `RansomwareDefense.SafeWorker` encryption workload before all planned test files are encrypted. The worker state is written to `logs\controlled_encryption_worker_state.json`, the prevention report is written to `logs\controlled_encryption_prevention_report.json`, and restore is still required after the run.

```powershell
.\scripts\run_measurement.ps1 `
  -MeasurementName "Controlled real encryption prevention" `
  -MeasurementType "Controlled encryption prevention" `
  -Profile ControlledEncryptionDemo `
  -RunControlledEncryptionPrevention $true `
  -OpenDashboard $true
```

The response engine may terminate only `RansomwareDefense.SafeWorker` after the controlled worker state, target directory, safety marker, process name, and SafeWorker binary path checks pass. DemoSafe remains dry-run and only logs the intended action.
