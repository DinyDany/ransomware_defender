# Safe Test Scenarios

This document describes harmless local test scenarios for the DryRun ransomware-defense prototype. The simulator does not encrypt files, destroy files, download malware, run malware, or stop processes. It only writes plain text test files under `C:\RansomwareDefenseTest`.

## 1. Start The Python Inference API

From the repository root:

```powershell
cd ml-python
.\.venv\Scripts\Activate.ps1
python -m uvicorn src.inference_api:app --reload --host 127.0.0.1 --port 8000
```

Health check:

```text
http://127.0.0.1:8000/health
```

## 2. Start The C# Agent

In another terminal:

```powershell
cd agent-csharp
dotnet run --project .\RansomwareDefense.Agent\RansomwareDefense.Agent.csproj
```

Keep `DryRun` set to `true`. Sysmon monitoring remains controlled by `agent-csharp\RansomwareDefense.Agent\appsettings.json`.

Safe scenario testing should use the `DemoSafe` profile:

```json
"Profile": "DemoSafe"
```

`DemoSafe` is intended for thesis demonstrations: DryRun, Sysmon and FileActivity monitoring, REST model scoring, console notifications, and the DryRun Response Engine are enabled, while process termination is disabled.

Other profiles:

- `Research`: use when you need more detailed logs and ignored Sysmon events for analysis.
- `QuietMonitoring`: use for background monitoring without console notifications.
- `ControlledTerminationDemo`: use only for the harmless `RansomwareDefense.SafeWorker` controlled termination demonstration.

Change the `Profile` value in `appsettings.json`, then restart the agent. Unknown profiles fall back to `DemoSafe`.

At startup, the agent also writes a health report to:

```text
logs\health_status.json
```

The health check verifies the Python API `/health` endpoint, Sysmon log availability, SILRAD feature columns, log directory writability, DryRun mode, and Response Engine safety settings.

Health status values:

- `healthy`: the main configured components are available.
- `degraded`: the system can continue, but a component needs attention, such as the Python API being unavailable or the Sysmon log missing.
- `unhealthy`: a critical problem exists, such as an unwritable logs directory or invalid safety configuration.

For manual troubleshooting, check `http://127.0.0.1:8000/health` for the Python API and confirm that the Windows Event Log `Microsoft-Windows-Sysmon/Operational` exists when Sysmon monitoring is enabled.

## 3. Run The SafeSimulator

Run each scenario from the repository root:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-small
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-backup
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-editor
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-document-editing
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-photo-import
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-project-build
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-log-rotation
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- benign-backup-large
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- suspicious-mass-write
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- suspicious-rename
```

Or run the full automated safe test sequence:

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $true
```

Optional delay between scenarios:

```powershell
.\scripts\run_safe_tests.ps1 -CleanLogs $false -DelayBetweenScenariosSeconds 5
```

Run only the benign baseline / false positive scenarios:

```powershell
.\scripts\run_benign_baseline_tests.ps1
```

This creates:

```text
logs\benign_baseline_report.json
```

Use this report to measure false positives on normal activity. `false_positive_blocks` counts benign scenarios where at least one block decision happened. `false_positive_warnings` counts benign scenarios where warning decisions happened. A warning may be acceptable for `allow_or_warn` scenarios, but a block in any benign baseline scenario should be investigated.

Optional file-activity ML training data collection:

```powershell
.\scripts\run_training_data_collection.ps1
.\scripts\train_file_activity_model.ps1
```

This keeps appending labeled 5-second FileActivity windows to:

```text
logs\training\file_activity_training_windows.csv
```

The training collection uses benign and suspicious SafeSimulator scenarios only. It does not run `controlled-termination-demo`, does not execute malware, and does not replace the current safety heuristic. The resulting model is exposed through `/predict-file-activity` and is reporting-only in v1.

For thesis measurements, prefer the automated run archive. Each full run creates:

```text
logs\runs\<timestamp>_<profile>\
```

The run archive contains:

- `run_metadata.json`
- `events.jsonl`
- `alerts.jsonl`
- `response_actions.jsonl`
- `detection_report.json`
- `test_evaluation_report.json`
- `alert_report.json`
- `response_report.json`
- `health_status.json`
- `simulator_runs\`
- `test_evaluation_summary.md`
- `test_evaluation_summary.csv`
- `dashboard.html`

The root `logs\` directory remains the current working output. The timestamped `logs\runs\...` folder is the stable snapshot to keep for later comparison.
The dashboard is the visual summary for the automated measurement run; it is generated from the JSON reports in the same archive folder.

Each run prints the scenario name, target directory, planned file count, and a safety notice. A per-run summary is written to:

```text
logs\simulator_runs\<timestamp>_<scenario>.json
```

The simulator also writes marker events to `logs\events.jsonl`:

- `simulator_scenario_start`
- `simulator_scenario_end`

Both marker events include a `run_id` such as `<timestamp>_<scenario>`. The report service uses the timestamps between these markers to assign `response_decision` events to the matching test scenario.

## Scenario Meanings

- `benign-small`: creates 10 `.txt` files and modifies 5, with short pauses. Expected result: usually `allow`.
- `benign-backup`: creates 100 files and copies them to a `Backup` subfolder. Expected result: `allow` or mild `warn`.
- `benign-editor`: creates 20 document-like files and performs small repeated edits. Expected result: usually `allow`.
- `benign-document-editing`: creates several small text documents and edits them slowly in small batches. Expected result: `allow`.
- `benign-photo-import`: creates image-named placeholder files across multiple album folders, similar to importing photos. Expected result: `allow` or mild `warn`.
- `benign-project-build`: creates and updates build/cache-style temporary files under `obj`, `bin`, `.cache`, and generated folders. Expected result: `allow` or `warn`.
- `benign-log-rotation`: creates log files, appends normal log lines, and rotates a small number of older logs by renaming them. Expected result: `allow` or `warn`.
- `benign-backup-large`: creates a larger source set and copy-like backup files across multiple backup folders without ransomware-like rename/delete patterns. Expected result: `allow` or `warn`.
- `suspicious-mass-write`: creates 100 files and quickly appends harmless text to all of them. Expected result: `warn` or `block`.
- `suspicious-rename`: creates 100 files, renames them to `.lockedtest`, then restores the original names. Expected result: `warn` or `block`.

The suspicious scenarios are detection-pattern tests only. They do not perform encryption or destructive actions.

## Detection Paths

The prototype uses two separate decision paths:

- Sysmon events use the SILRAD-compatible feature mapper and the Python FastAPI ML model. These decisions are logged with `source = REST_SYSMON`.
- FileActivity windows use a dedicated rule-based `FileActivityHeuristicScorer`. These decisions are logged with `source = FILE_ACTIVITY_HEURISTIC`.

These paths are intentionally separate. SILRAD is a Sysmon-based dataset, while the FileActivity monitor produces aggregate window features such as `created_count`, `changed_count`, `renamed_count`, and `estimated_write_intensity`. Keeping the FileActivity path heuristic reduces false positives for benign but intensive actions such as editing or backup-like file creation.

The FileActivity heuristic treats backup-like activity as a special case: many create/copy events alone are not enough for a `block` decision when there is no mass rename/delete activity and only a small number of extensions/directories are involved. In that case, high volume is downgraded to `warn`. Mass rename and mass delete remain strong suspicious signals, and high-volume changes across several extensions are still expected to trigger `warn` or `block`.

## Reading Results

Detailed event logs:

```text
logs\events.jsonl
```

Detection summary:

```text
logs\detection_report.json
```

Measurement summary for thesis evaluation:

```text
logs\test_evaluation_report.json
```

User-visible DryRun alerts:

```text
logs\alerts.jsonl
logs\alert_report.json
```

DryRun response actions:

```text
logs\response_actions.jsonl
logs\response_report.json
```

Use `detection_report.json` to inspect overall decisions, maximum and average ransomware probability, top suspicious processes, and detailed `blocked_events` / `warn_events`.

Use `test_evaluation_report.json` for scenario-based measurement. Its top-level fields are:

- `generated_at`
- `total_scenarios`
- `passed_scenarios`
- `failed_scenarios`
- `scenario_results`

Each `scenario_results` item contains the scenario name, `run_id`, start/end timestamps, allow/warn/block counts, maximum and average probability, blocked events, expected result, and `test_passed`.

Expected result rules:

- `benign-small`: `allow`
- `benign-editor`: `allow`
- `benign-backup`: `allow_or_warn`
- `benign-document-editing`: `allow`
- `benign-photo-import`: `allow_or_warn`
- `benign-project-build`: `allow_or_warn`
- `benign-log-rotation`: `allow_or_warn`
- `benign-backup-large`: `allow_or_warn`
- `suspicious-mass-write`: `warn_or_block`
- `suspicious-rename`: `warn_or_block`
- `controlled-termination-demo`: `controlled_termination`

`test_passed` means:

- `allow`: passed if `block_count = 0`
- `allow_or_warn`: passed if `block_count = 0`
- `warn_or_block`: passed if `warn_count > 0` or `block_count > 0`
- `controlled_termination`: passed if a block decision occurred, or at least one controlled SafeWorker termination was recorded, or the simulator summary says `worker_was_terminated=true`

Decision meanings:

- `allow`: the observed activity stayed below the current detection thresholds.
- `warn`: the activity should be reviewed, but DryRun performs no enforcement.
- `block`: the prototype would block in a future enforcement version, but in DryRun it only logs the decision.

`passed_scenarios` is the number of scenario results matching the expected behavior. `failed_scenarios` is the number of scenarios where benign behavior was blocked or suspicious behavior did not produce at least a warning.

## Alert Logs

`alerts.jsonl` contains only `warn` and `block` decisions. `allow` decisions stay in `events.jsonl` as `response_decision` entries, but they do not create alerts.

Alert severity values:

- `medium`: warning; the activity should be reviewed.
- `high`: suspicious behavior that would be blocked in a future enforcement version. In DryRun mode it is only logged and printed to the console.

`alert_report.json` summarizes alerts across both decision sources:

- `REST_SYSMON`
- `FILE_ACTIVITY_HEURISTIC`

The report includes total alert counts, medium/high counts, latest alerts, and top alert sources. In SafeSimulator runs, benign-small should produce no alert, benign-editor and benign-backup may produce medium alerts but should not produce high alerts, while suspicious scenarios should produce at least medium or high alerts.

## Process Attribution v1

Process Attribution v1 is an experimental reporting layer. It tries to identify a likely process candidate for aggregated `FILE_ACTIVITY_HEURISTIC` windows, but it does not enable general process termination.

Attribution sources:

- `controlled_worker_state.json` during `ControlledTerminationDemo`
- recent process starts from `ProcessMonitor`
- Sysmon process create events from `SysmonEventMonitor`

The output appears in:

- `events.jsonl` response decision payloads as `attribution`
- `detection_report.json` blocked/warn events
- `alert_report.json` latest alerts and attribution summary fields
- `response_actions.jsonl` response action records
- `dashboard.html` under `Attribution Summary`
- `thesis_measurement_summary.md` under `Folyamat-hozzarendeles elokeszitese`

This is a heuristic v1 feature for thesis measurement and later engineering work. ControlledTerminationDemo still uses a separate SafeWorker-only safety mechanism; attribution data must not be treated as permission to terminate arbitrary processes.

## User Notifications

Console notifications are controlled in `agent-csharp\RansomwareDefense.Agent\appsettings.json`:

```json
"Notifications": {
  "EnableConsoleNotifications": true,
  "EnableWindowsToastNotifications": false,
  "MinSeverity": "medium",
  "CooldownSeconds": 10
}
```

`MinSeverity` controls which alerts are shown to the user:

- `medium`: medium and high alerts are shown.
- `high`: only high alerts are shown.
- `none`: no user notification is shown.

`CooldownSeconds` suppresses repeated user notifications from the same `source` and `severity` within the configured time window. This reduces alert noise during high-volume tests. The cooldown only affects user-visible notifications; every warn/block alert is still written to `alerts.jsonl`.

Windows toast notifications are intentionally disabled by default. The current implementation is a DryRun stub and does not require extra packages. The prototype remains safe because notifications only display/log alerts and never stop processes or modify files.

## Response Engine

The Response Engine records what the prototype would do after a `high` / `block` alert. It does not perform real enforcement in this version.

Configuration:

```json
"Response": {
  "DryRun": true,
  "EnableResponseEngine": true,
  "AllowProcessTermination": false
}
```

`DryRun=true` means actions are recorded only as planned actions. `AllowProcessTermination=false` is an additional safety guard: even if DryRun were changed later, process termination remains disabled unless this flag is explicitly changed in a future enforcement-focused version.

Response action outputs:

- `logs\response_actions.jsonl`: one JSONL entry per high/block planned response.
- `logs\response_report.json`: total response actions, dry-run vs real action counts, latest actions, and actions grouped by source.

In the default `DemoSafe` profile, planned actions are descriptive only:

- `REST_SYSMON`: would isolate or terminate a suspicious process in a non-DryRun mode.
- `FILE_ACTIVITY_HEURISTIC`: would pause or block suspicious file activity in a non-DryRun mode.

## Controlled Termination Demo

The controlled termination demo is intentionally separate from the default safe scenario suite. It is not malware testing. It only uses a self-owned harmless worker process:

```text
simulator\RansomwareDefense.SafeWorker
```

The worker only modifies plain text test files under `C:\RansomwareDefenseTest`. It does not encrypt files, destroy files, download malware, or touch user/system files.

To run the demo:

1. Change `agent-csharp\RansomwareDefense.Agent\appsettings.json`:

```json
"Profile": "ControlledTerminationDemo"
```

2. Build the solution.
3. Start the Python API.
4. Start the C# agent.
5. Run:

```powershell
dotnet run --project .\simulator\RansomwareDefense.SafeSimulator -- controlled-termination-demo
```

The agent may attempt real termination only if every safety condition is true:

- `Response:DryRun = false`
- `AllowControlledTestTermination = true`
- the target process name is `RansomwareDefense.SafeWorker`
- the target image/path identifies the SafeWorker binary

All other processes are denied and logged. Browsers, editors, terminals, system processes, and unknown processes must never be terminated by this prototype. After the demo, switch back to:

```json
"Profile": "DemoSafe"
```

The SafeSimulator summary for `controlled-termination-demo` includes:

- `worker_process_id`
- `worker_process_name`
- `worker_process_start_time`
- `worker_executable_path`
- `worker_started_at`
- `worker_exit_code`
- `worker_was_terminated`
- `controlled_worker_state_path`

In `logs\test_evaluation_report.json`, this scenario uses `expected_result: controlled_termination`. A successful result means the demo produced a block-level response and/or the response engine recorded a controlled termination of the SafeWorker process. The evaluation result may also include `worker_process_id`, `worker_process_name`, `worker_was_terminated`, and `successful_test_terminations`.

The controlled termination demo is a separate measurement and is not part of the normal DemoSafe automated suite in `scripts\run_safe_tests.ps1`. It should be run only after switching to `ControlledTerminationDemo`, and the agent must be restarted after switching profiles.

To export the dedicated report:

```powershell
.\scripts\export_controlled_termination_report.ps1
```

Output:

```text
logs\controlled_termination_report.json
```

The report combines `response_report.json`, `response_actions.jsonl`, `test_evaluation_report.json`, `controlled_worker_state.json`, and the latest `simulator_runs\*controlled-termination-demo.json` summary. The success condition is `controlled_termination_successful=true`, which is normally driven by `successful_test_terminations >= 1` and `real_action_result=controlled_test_process_terminated`.

## Export Thesis Report

Generate a markdown and CSV summary from `logs\test_evaluation_report.json`:

```powershell
.\scripts\export_test_report.ps1
```

Export into a selected run archive:

```powershell
.\scripts\export_test_report.ps1 -OutputDirectory .\logs\runs\20260507_210000_DemoSafe
```

Outputs:

```text
logs\test_evaluation_summary.md
logs\test_evaluation_summary.csv
```

Generate a local HTML dashboard from the current `logs\` reports:

```powershell
.\scripts\export_dashboard.ps1
```

Generate a dashboard from a run archive:

```powershell
.\scripts\export_dashboard.ps1 -InputDirectory ".\logs\runs\20260507_210000_DemoSafe" -OutputFile ".\logs\runs\20260507_210000_DemoSafe\dashboard.html"
```

The dashboard is a static HTML report, not a live monitor. It reads these reports when present:

- `health_status.json`
- `test_evaluation_report.json`
- `detection_report.json`
- `alert_report.json`
- `response_report.json`

It does not require internet access or external CSS/JavaScript. If a report is missing, the dashboard still renders and shows the missing file in a dedicated section.

The System Health section shows the latest health check snapshot from `health_status.json`. It includes `health_timestamp`, `health_status_age_seconds`, and `health_data_fresh`. If the health data is older than 60 seconds, the dashboard warns that it may be stale. To refresh it, run the agent and wait for `health_status.json` to update, then regenerate `dashboard.html`.

The markdown file includes a compact table with `scenario`, `expected_result`, `total_decisions`, `allow_count`, `warn_count`, `block_count`, `max_probability`, and `test_passed`, plus a short automatic evaluation sentence for thesis documentation.

List previous run archives:

```powershell
.\scripts\list_test_runs.ps1
```

Compare two run archives:

```powershell
.\scripts\compare_test_runs.ps1 -RunA 20260507_210000_DemoSafe -RunB 20260507_213000_Research
```

The comparison shows per-scenario allow/warn/block counts and pass/fail status for both runs, then writes a markdown report to `logs\run_comparison_<timestamp>.md`.

Create a thesis measurement package:

```powershell
.\scripts\export_thesis_package.ps1
```

Or export from a selected run archive:

```powershell
.\scripts\export_thesis_package.ps1 -InputDirectory ".\logs\runs\20260507_210000_DemoSafe"
```

The export folder is created under:

```text
logs\thesis_exports\<timestamp>\
```

It contains the copied dashboard, CSV/markdown summaries, JSON reports, optional `run_metadata.json`, and `thesis_measurement_summary.md`. For thesis submission or screenshots, the most useful files are usually:

- `dashboard.html`
- `thesis_measurement_summary.md`
- `test_evaluation_summary.md`
- `test_evaluation_summary.csv`
- `test_evaluation_report.json`
- `detection_report.json`
- `alert_report.json`
- `response_report.json`

For a repeatable thesis measurement, archive these files together after each run:

- `logs\events.jsonl`
- `logs\detection_report.json`
- `logs\test_evaluation_report.json`
- `logs\alerts.jsonl`
- `logs\alert_report.json`
- `logs\response_actions.jsonl`
- `logs\response_report.json`
- `logs\health_status.json`
- `logs\test_evaluation_summary.md`
- `logs\test_evaluation_summary.csv`
- the matching `logs\simulator_runs\<timestamp>_<scenario>.json`
- `agent-csharp\RansomwareDefense.Agent\appsettings.json`
# Controlled Real Encryption Scenario

`controlled-real-encryption` is a suspicious safe scenario with `expected_result=warn_or_block`. It creates simulator-owned text files under `C:\RansomwareDefenseTest`, backs them up, encrypts them with AES, renames them to `.enc.test`, and writes restore metadata to `logs\encryption_test`.

It only runs when `C:\RansomwareDefenseTest\.ransomware_defense_test_marker` exists. Use `init-test-directory` to create the marker and `controlled-real-encryption-restore` to restore the original `.txt` files.
