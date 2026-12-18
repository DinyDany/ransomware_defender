"""Measurement orchestration tests; no malware or real simulator is executed."""
from __future__ import annotations

import json
from pathlib import Path
import shutil
import subprocess
import sys
import time
import unittest
from unittest.mock import patch

from pydantic import ValidationError

from controller_jobs import JobManager
from controller_measurements import (MeasurementRequest, MODES, PROFILE_NAMES, api_health, catalog,
    execute_plan, make_plan, measurement_lock, prepare_runtime, profile_config, publish_measurement,
    read_json, runner_parameters, write_json)
import test_controller as controller_test_support
from test_controller import workspace_temporary, cleanup_workspace

REPO = Path(__file__).resolve().parents[2]


class MeasurementPlanTests(unittest.TestCase):
    def setUp(self):
        self.temporary = workspace_temporary()
        self.root = Path(self.temporary.name)
        for relative in ("agent-csharp/RansomwareDefense.Agent", "simulator/RansomwareDefense.SafeSimulator",
                         "simulator/RansomwareDefense.SafeWorker", "config", "ml-python/src", "ml-python/models", "scripts", "logs/runs"):
            (self.root / relative).mkdir(parents=True)
        settings = self.root / "agent-csharp/RansomwareDefense.Agent"
        for path in (REPO / "agent-csharp/RansomwareDefense.Agent").glob("appsettings*.json"):
            shutil.copyfile(path, settings / path.name)
        base = read_json(settings / "appsettings.json")
        base["Model"]["InputRepresentation"] = "silrad_process_events_v2"
        base["Model"]["RestEndpoint"] = "http://127.0.0.1:8000/predict-process-events"
        write_json(settings / "appsettings.json", base)
        for filename in ("silrad_random_forest.joblib", "silrad_process_events.joblib",
                         "file_activity_window_model.joblib", "file_activity_window_preprocessor.joblib", "file_activity_window_feature_columns.json"):
            (self.root / "ml-python/models" / filename).write_bytes(b"fixture model, never loaded")
        shutil.copyfile(REPO / "scripts/run_controller_measurement.ps1", self.root / "scripts/run_controller_measurement.ps1")
        (self.root / "ml-python/src/source_marker.py").write_text("# fixture", encoding="utf-8")
        self.holdout = self.root / "logs/runs/previous"
        write_json(self.holdout / "run_metadata.json", {"measurement_id": "previous", "status": "completed",
                   "started_at": "2026-12-10T00:00:00Z", "finished_at": "2026-12-10T00:01:00Z", "scenario_run_ids": ["own"]})
        (self.holdout / "holdout").mkdir()
        (self.holdout / "holdout/file_activity_holdout.csv").write_text("timestamp,run_id,label\n2026-12-10T00:00:30Z,own,0\n", encoding="utf-8")

    def tearDown(self):
        cleanup_workspace(self.temporary)

    def request(self, mode="safe_suite", profile="DemoSafe", **kwargs):
        return MeasurementRequest(mode=mode, profile=profile, **kwargs)

    def plan(self, request=None):
        return make_plan(self.root, request or self.request(), self.holdout if request and request.holdout_source else None)

    def test_live_modes_and_profiles_have_compatible_typed_runner_parameters(self):
        exercised = set()
        for mode in MODES:
            if mode["id"] in {"silrad_replay", "model_comparison", "cluster_model_comparison", "holdout_evaluation"}:
                continue  # Offline modes have separate entry points.
            for profile in mode["profiles"]:
                with self.subTest(mode=mode["id"], profile=profile):
                    request = self.request(mode["id"], profile, confirm_enforcement=True)
                    plan = self.plan(request)
                    values = runner_parameters(plan)
                    self.assertEqual(values["Profile"], profile)
                    self.assertEqual(values["RunSafeTests"], mode["id"] == "safe_suite")
                    self.assertTrue(values["RequireNewAgent"])
                    self.assertFalse(values["StartPythonApi"])
                    self.assertEqual({key for key, value in values.items() if key.startswith("Run") and value and key != "RunSysmonReadinessCheck"}, set(mode["flags"]))
                    exercised.add(profile)
        self.assertEqual(exercised, set(PROFILE_NAMES))

    def test_replay_is_a_separate_non_enforcing_mode_without_simulator(self):
        request = self.request("silrad_replay", "SilradProcessEvents", replay_group="T007")
        self.assertFalse(request.sysmon_check)
        with self.assertRaisesRegex(ValueError, "SILRAD"):
            self.plan(request)
        write_json(self.root / "ml-python/models/silrad_process_events_metadata.json", {})
        data = self.root / "SILRAD-dataset-SILRAD-1.0/fasttext-all-nofamily.csv"
        data.parent.mkdir()
        data.touch()
        plan = self.plan(request)
        self.assertEqual(plan["representation"], "silrad_process_events_v2")
        runtime = prepare_runtime(self.root, plan)
        self.assertFalse((runtime / "simulator").exists())
        self.assertFalse((runtime / "test-files").exists())
        with self.assertRaises(ValueError):
            runner_parameters(plan)
        for changes in ({"profile": "SilradProcessEventsEnforced"}, {"confirm_enforcement": True},
                        {"mode": "observation"}, {"repetitions": 2}, {"replay_group": "../a"}):
            with self.subTest(changes=changes), self.assertRaises(ValidationError):
                MeasurementRequest(**(request.model_dump() | changes))

    def test_browser_cannot_supply_commands_paths_or_incompatible_options(self):
        for fields in ({"mode": "unknown"}, {"profile": "../../evil"}, {"mode": "encryption_prevention", "profile": "DemoSafe"},
                       {"repetitions": 0}, {"file_count": 999999}, {"worker_delay_ms": -1}, {"repetitions": True},
                       {"observation_seconds": "60"}, {"arguments": "-Force"}, {"name": "first\nsecond"},
                       {"mode": "holdout_evaluation", "holdout_source": "C:/outside"}):
            with self.subTest(fields=fields), self.assertRaises(ValidationError):
                MeasurementRequest(**dict(mode="safe_suite", profile="DemoSafe") | fields)
        with self.assertRaises(ValueError):
            self.plan(self.request("advanced_simulation", "IsolatedLabEnforced"))

    def test_profiles_are_isolated_and_legacy_does_not_inherit_v2_contract(self):
        base = self.root / "agent-csharp/RansomwareDefense.Agent/appsettings.json"
        previous = base.read_bytes()
        config = profile_config(self.root, "DemoSafe")
        self.assertEqual(config["Model"]["InputRepresentation"], "legacy_event_features")
        self.assertTrue(config["DryRun"])
        self.assertEqual(config["TrainingData"]["Mode"], "Disabled")
        self.assertEqual(profile_config(self.root, "SilradProcessEvents")["Model"]["InputRepresentation"], "silrad_process_events_v2")
        (self.root / "logs/events.jsonl").write_text("FOREIGN GLOBAL EVENTS", encoding="utf-8")
        runtime = prepare_runtime(self.root, self.plan())
        self.assertFalse((runtime / "logs/events.jsonl").exists())
        normalized = read_json(runtime / "agent-csharp/RansomwareDefense.Agent/appsettings.DemoSafe.json")
        self.assertEqual(normalized["JsonLogPath"], "logs\\events.jsonl")
        target = runtime / "test-files"
        self.assertTrue(target.is_dir())
        self.assertEqual(normalized["TargetDirectory"], str(target))
        self.assertEqual(normalized["WatchDirectories"], [str(target)])
        self.assertEqual(normalized["MonitoringScope"]["ProtectedPaths"], [str(target)])
        self.assertEqual(base.read_bytes(), previous)
        with self.assertRaises(ValueError):
            prepare_runtime(self.root, dict(self.plan(), runtime="../outside"))

    def test_holdout_requires_existing_assets_and_a_selected_catalog_source(self):
        (self.root / "ml-python/models/file_activity_window_model.joblib").unlink()
        self.assertFalse(next(mode for mode in catalog(self.root)["modes"] if mode["id"] == "holdout_full")["available"])
        with self.assertRaisesRegex(ValueError, "modellfájl"):
            self.plan(self.request("holdout_full"))
        (self.root / "ml-python/models/file_activity_window_model.joblib").write_bytes(b"fixture")
        with self.assertRaises(ValueError):
            make_plan(self.root, self.request("holdout_evaluation", holdout_source="a" * 24), self.root / "artifacts")
        plan = self.plan(self.request("holdout_evaluation", holdout_source="a" * 24))
        runtime = prepare_runtime(self.root, plan)
        self.assertEqual((runtime / "logs/holdout/file_activity_holdout.csv").read_bytes(), (self.holdout / "holdout/file_activity_holdout.csv").read_bytes())

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 is required by the exporters")
    def test_saved_holdout_runs_without_live_services_and_only_exports_its_own_report(self):
        for path in (REPO / "scripts").glob("*.ps1"):
            shutil.copyfile(path, self.root / "scripts" / path.name)
        plan = self.plan(self.request("holdout_evaluation", holdout_source="a" * 24))
        self.assertFalse(plan["request"]["sysmon_check"])
        with self.assertRaises(ValueError):
            runner_parameters(plan)
        with patch("controller_measurements.api_health", side_effect=AssertionError("Unexpected API")), \
                patch("evaluate_file_activity_holdout.evaluate_holdout", return_value={"rows": 1}) as evaluate:
            execute_plan(self.root, plan)
        evaluate.assert_called_once()
        row = {"status": "succeeded"}
        publish_measurement(self.root, plan, row)
        dest = self.root / row["measurement_source"]
        self.assertFalse((dest / "holdout").exists())
        self.assertEqual(read_json(dest / "controller_measurement.json")["input_origin"], "saved_holdout")
        self.assertEqual(read_json(dest / "export_manifest.json")["data_quality"]["status"], "complete")
        html = (dest / "dashboard.html").read_text(encoding="utf-8-sig")
        self.assertIn("Offline", html)
        self.assertIn("File Activity", html)
        self.assertNotIn("Sysmon", html)

    def test_multiple_controllers_cannot_share_a_measurement_lock(self):
        with measurement_lock(self.root):
            with self.assertRaisesRegex(ValueError, "másik mérés"):
                with measurement_lock(self.root):
                    self.fail("The second measurement obtained the lock")
        with measurement_lock(self.root):
            pass

    def test_holdout_rejects_foreign_rows_and_changed_input(self):
        request = self.request("holdout_evaluation", holdout_source="a" * 24)
        plan = self.plan(request)
        path = self.holdout / "holdout/file_activity_holdout.csv"
        original = path.read_text(encoding="utf-8")
        path.write_text(original + "2026-12-10T00:00:35Z,foreign,1\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "nem köthető"):
            self.plan(request)
        path.write_text(original.replace(",own,0", ",own,1"), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "megváltozott"):
            prepare_runtime(self.root, plan)

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 required")
    def test_real_powershell_bridge_preserves_types_literals_and_publishes_only_this_run(self):
        request = self.request(name='Mérés $(Set-Content INJECTED bad); "quoted"', sysmon_check=False)
        plan = self.plan(request)
        values = runner_parameters(plan)
        # Use the actual runner parameter declaration: this catches mismatched
        # names/types between the HTTP plan and the PowerShell entry point.
        extractor = self.root / "extract_parameters.ps1"
        extractor.write_text(r'''param($Runner)
$ast = [System.Management.Automation.Language.Parser]::ParseFile($Runner, [ref]$null, [ref]$null)
$ast.ParamBlock.Extent.Text
''', encoding="utf-8")
        declaration = subprocess.check_output([shutil.which("pwsh"), "-NoProfile", "-File", str(extractor),
            str(REPO / "scripts/run_measurement.ps1")], encoding="utf-8")
        script = declaration + "\n" + r'''
New-Item -ItemType Directory -Force logs/runs/fixture_measurement | Out-Null
$PSBoundParameters | ConvertTo-Json -Depth 10 | Set-Content logs/captured.json -Encoding UTF8
@{ measurement_id='fixture_measurement'; status='completed'; started_at='2026-12-11T00:00:00Z'; finished_at='2026-12-11T00:00:01Z' } | ConvertTo-Json | Set-Content logs/runs/fixture_measurement/run_metadata.json -Encoding UTF8
'<h1>Only this run</h1>' | Set-Content logs/runs/fixture_measurement/dashboard.html
'''
        (self.root / "scripts/run_measurement.ps1").write_text(script, encoding="utf-8")
        original_settings = (self.root / "agent-csharp/RansomwareDefense.Agent/appsettings.json").read_bytes()
        with patch("controller_measurements.api_health", return_value={"model_loaded": True}):
            execute_plan(self.root, plan)
        runtime = self.root / plan["runtime"]
        captured = read_json(runtime / "logs/captured.json")
        self.assertEqual(captured["MeasurementName"], values["MeasurementName"])
        self.assertIs(captured["RunSafeTests"], True)
        self.assertIs(captured["RunAdvancedRansomwareLikeSimulation"], False)
        self.assertEqual(captured["Repetitions"], 1)
        self.assertFalse((runtime / "INJECTED").exists())
        row = {"status": "succeeded"}
        publish_measurement(self.root, plan, row)
        self.assertEqual(row["measurement_source"], "logs/runs/fixture_measurement")
        self.assertIn("dashboard_id", row)
        provenance = read_json(self.root / row["measurement_source"] / "controller_measurement.json")
        self.assertFalse(provenance["model_training_performed"])
        self.assertEqual(original_settings, (self.root / "agent-csharp/RansomwareDefense.Agent/appsettings.json").read_bytes())
        with self.assertRaisesRegex(ValueError, "felül"):
            publish_measurement(self.root, plan, row)

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 required")
    def test_v2_report_counts_only_its_own_scored_process_events(self):
        script = self.root / "extract_reporting_functions.ps1"
        script.write_text(r'''param($Runner, $CaseRoot)
$ErrorActionPreference = 'Stop'
$ast = [System.Management.Automation.Language.Parser]::ParseFile($Runner, [ref]$null, [ref]$null)
$names = @('Read-JsonFile','Convert-ToDateTimeOffsetOrNull','Get-JsonLines','New-ProcessEventMeasurementReport','New-SafeWorkerSilradFeatureGapReport')
$functions = $ast.FindAll({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -in $names}, $true)
foreach ($function in $functions) { Invoke-Expression $function.Extent.Text }
function Test-SilradPythonApiReady { param($MaxAttempts) return @{available=$true} }
$repoRoot = $CaseRoot
$logsDirectory = Join-Path $CaseRoot 'logs'
$measurementId = 'selected'
$measurementStartedAt = '2026-12-11T00:00:00.1234567Z'
$activeProfile = 'SilradProcessEvents'
$settings = Get-Content (Join-Path $CaseRoot 'agent-csharp/RansomwareDefense.Agent/appsettings.SilradProcessEvents.json') -Raw | ConvertFrom-Json
New-ProcessEventMeasurementReport | Out-Null
New-SafeWorkerSilradFeatureGapReport | Out-Null
''', encoding="utf-8")
        shutil.copyfile(REPO / "config/silrad_process_events_v2.json", self.root / "config/silrad_process_events_v2.json")
        events = [
            {"timestamp": "2026-12-10T00:00:00Z", "eventType": "SILRAD_PROCESS_EVENT_DECISION", "payload": {"model_available": True, "ml_decision": "block", "ransomware_probability": .99}},
            {"timestamp": "2026-12-11T00:00:01Z", "eventType": "SILRAD_ML_DECISION", "payload": {"model_available": True, "ml_decision": "block", "ransomware_probability": .99}},
            {"timestamp": "2026-12-11T00:00:02Z", "eventType": "SILRAD_PROCESS_EVENT_DECISION", "payload": {"model_available": True, "ml_decision": "allow", "ransomware_probability": .1}},
            {"timestamp": "2026-12-11T00:00:03Z", "eventType": "SILRAD_PROCESS_EVENT_DECISION", "payload": {"model_available": True, "ml_decision": "block", "ransomware_probability": .9}},
            {"timestamp": "2026-12-11T00:00:04Z", "eventType": "SILRAD_PROCESS_EVENT_DECISION", "payload": {"model_available": False}},
        ]
        for i in (2, 3):
            events[i]["payload"].update(image="RansomwareDefense.SafeWorker.exe", process_id=i, event_code=11)
        write_json(self.root / "logs/simulator_runs/current.json", dict(run_id="current", measurement_id="selected",
                   started_at=events[1]["timestamp"], finished_at=events[4]["timestamp"], worker_process_id=2))
        write_json(self.root / "logs/simulator_runs/other.json", dict(run_id="other", measurement_id="foreign",
                   started_at=events[1]["timestamp"], finished_at=events[4]["timestamp"], worker_process_id=3))
        (self.root / "logs/events.jsonl").write_text("\n".join(json.dumps(event) for event in events), encoding="utf-8")
        result = subprocess.run([shutil.which("pwsh"), "-NoProfile", "-File", str(script), str(REPO / "scripts/run_measurement.ps1"), str(self.root)],
            capture_output=True, encoding="utf-8", timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr)
        report = read_json(self.root / "logs/silrad_ml_decision_report.json")
        self.assertEqual(report["total_ml_decisions"], 2)
        self.assertEqual(report["unavailable_predictions"], 1)
        self.assertEqual(report["ml_allow_count"], 1)
        self.assertEqual(report["ml_block_count"], 1)
        self.assertEqual(report["max_ml_probability"], .9)
        self.assertEqual(report["feature_count"], 188)
        self.assertEqual(report["input_representation"], "silrad_process_events_v2")
        self.assertEqual([row["event_code"] for row in report["latest_decisions"]], [11, 11])
        self.assertEqual(report["total_safeworker_ml_decisions"], 1)
        self.assertEqual(report["safeworker_ml_block_count"], 0)
        worker = read_json(self.root / "logs/safe_worker_silrad_feature_gap_report.json")
        self.assertEqual(worker["safe_worker_max_probability"], .1)
        self.assertEqual(worker["feature_count"], 188)
        for i in (2, 3):
            events[i]["payload"]["model_sha256"] = str(i) * 64
        (self.root / "logs/events.jsonl").write_text("\n".join(json.dumps(event) for event in events), encoding="utf-8")
        self.assertNotEqual(subprocess.run(result.args, capture_output=True, timeout=20).returncode, 0)

    def test_holdout_binds_final_csv_and_copies_only_training_run_ids(self):
        request = self.request("holdout_evaluation", holdout_source="a" * 24)
        plan = self.plan(request)
        write_json(self.holdout / "holdout/holdout_collection_summary.json", {
            "measurement_id": "previous", "rows_after": 1, "holdout_sha256": plan["holdout_sha256"]})
        training = self.root / "logs/training/file_activity_training_windows.csv"
        training.parent.mkdir()
        training.write_text("timestamp,run_id,other\nt,old,private\nt,second,private,more\n", encoding="utf-8")
        runtime = prepare_runtime(self.root, self.plan(request))
        self.assertEqual((runtime / training.relative_to(self.root)).read_text().splitlines(), ["run_id", "old", "second"])
        csv_path = self.holdout / "holdout/file_activity_holdout.csv"
        csv_path.write_text(csv_path.read_text().replace(",own,0", ",own,1"))
        with self.assertRaises(ValueError):
            self.plan(request)

    def test_cancellation_publishes_partial_data_without_success_html(self):
        plan = self.plan()
        runtime = self.root / plan["runtime"]
        write_json(runtime / "logs/run_metadata.json", {"measurement_id": "cancelled_measurement", "status": "completed"})
        (runtime / "logs/dashboard.html").write_text("OUTDATED SUCCESS", encoding="utf-8")
        jobs = JobManager(self.root)
        try:
            row = jobs.launch("run_measurement", "Measurement cancellation fixture",
                [sys.executable, "-c", "import time; time.sleep(60)"],
                finish=lambda result: publish_measurement(self.root, plan, result))
            deadline = time.monotonic() + 10
            while jobs.records[row["id"]]["status"] == "queued" and time.monotonic() < deadline:
                time.sleep(.02)
            jobs.cancel(row["id"])
            jobs.records[row["id"]]["_thread"].join(timeout=10)
            result = jobs.records[row["id"]]
            self.assertEqual(result["status"], "cancelled")
            destination = self.root / result["measurement_source"]
            self.assertEqual(read_json(destination / "run_metadata.json")["status"], "cancelled")
            self.assertFalse((destination / "dashboard.html").exists())
        finally:
            jobs.close()

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 required")
    def test_legacy_report_does_not_label_defender_as_worker_or_count_response_twice(self):
        script = self.root / "legacy_functions.ps1"
        script.write_text(r'''param($Runner, $CaseRoot)
$ErrorActionPreference = 'Stop'
$ast = [System.Management.Automation.Language.Parser]::ParseFile($Runner, [ref]$null, [ref]$null)
foreach ($function in $ast.FindAll({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst]}, $true)) { Invoke-Expression $function.Extent.Text }
$repoRoot=$CaseRoot
$logsDirectory=Join-Path $CaseRoot 'logs'
$measurementId='selected'
$measurementStartedAt='2026-12-11T00:00:00Z'
$activeProfile='DemoSafe'
$settings=Read-JsonFile (Join-Path $CaseRoot 'agent-csharp/RansomwareDefense.Agent/appsettings.json')
New-SilradMlDecisionReport | Out-Null
New-SysmonEventCoverageReport | Out-Null
''', encoding="utf-8")
        config = profile_config(self.root, "DemoSafe")
        write_json(self.root / "agent-csharp/RansomwareDefense.Agent/appsettings.json", config)
        events = []
        for image in ("MsMpEng.exe", "RansomwareDefense.SafeWorker.exe"):
            events.append({"timestamp": "2026-12-11T00:00:01Z", "eventType": "SILRAD_ML_DECISION", "payload": {
                "image": image, "commandLine": "ordinary", "parentImage": "parent.exe", "eventCode": 11,
                "source": "SILRAD_ML_MODEL", "ml_decision": "allow", "ml_probability": .1}})
            events.append({"timestamp": "2026-12-11T00:00:01Z", "eventType": "sysmon_event", "payload": {
                "sysmon": {"image": image, "commandLine": "ordinary", "parentImage": "parent.exe", "eventCode": 11}}})
        events.append({"timestamp": "2026-12-11T00:00:01Z", "eventType": "response_decision", "payload": {
            "source": "SILRAD_ML_MODEL", "eventCode": 11, "decision": "allow"}})
        (self.root / "logs/events.jsonl").write_text("\n".join(json.dumps(event) for event in events), encoding="utf-8")
        result = subprocess.run([shutil.which("pwsh"), "-NoProfile", "-File", str(script), str(REPO / "scripts/run_measurement.ps1"), str(self.root)],
            capture_output=True, encoding="utf-8", timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(read_json(self.root / "logs/silrad_ml_decision_report.json")["total_safeworker_ml_decisions"], 1)
        coverage = read_json(self.root / "logs/sysmon_event_coverage_report.json")
        self.assertEqual(coverage["total_sysmon_events_scored_by_silrad"], 2)
        self.assertEqual(coverage["safeworker_event_code_counts"], {"11": 1})


class MeasurementHTTPTests(unittest.IsolatedAsyncioTestCase):
    setUp = controller_test_support.ControllerHTTPTests.setUp
    tearDown = controller_test_support.ControllerHTTPTests.tearDown
    request = controller_test_support.ControllerHTTPTests.request
    authorization = controller_test_support.ControllerHTTPTests.authorization

    async def test_only_a_test_group_key_can_be_submitted_for_replay(self):
        choice = {"id": "T012", "events": 26, "label": 1}
        with patch("silrad_replay.replay_groups", return_value=[choice]):
            status, _, body = await self.request("/api/measurements/replay-groups")
            self.assertEqual(status, 200)
            self.assertEqual(json.loads(body), [choice])
        headers = await self.authorization()
        request = {"mode": "silrad_replay", "profile": "SilradProcessEvents", "replay_group": "T012"}
        with patch.object(self.jobs, "start_measurement", return_value={"id": "fixture"}) as start:
            status, _, _ = await self.request("/api/measurements", "POST", request, headers)
            self.assertEqual(status, 202)
            self.assertEqual(start.call_args.args[0].replay_group, choice["id"])
            for key, value in (("events", [1]), ("label", 1), ("input", "input.csv")):
                status, _, _ = await self.request("/api/measurements", "POST", request | {key:value}, headers)
                self.assertEqual(status, 422)
            start.assert_called_once()

    async def test_measurement_endpoint_requires_token_and_rejects_shell_parameters(self):
        status, _, _ = await self.request("/api/measurements", "POST", {"mode": "safe_suite", "profile": "DemoSafe"})
        self.assertEqual(status, 403)
        headers = await self.authorization()
        status, _, _ = await self.request("/api/measurements", "POST", {"mode": "safe_suite", "profile": "DemoSafe", "command": "bad"}, headers)
        self.assertEqual(status, 422)
        with patch.object(self.jobs, "start_measurement", return_value={"id": "fixture", "status": "queued"}) as start:
            status, _, _ = await self.request("/api/measurements", "POST", {"mode": "observation", "profile": "SilradProcessEvents", "observation_seconds": 7}, headers)
            self.assertEqual(status, 202)
            self.assertEqual(start.call_args.args[0].observation_seconds, 7)


if __name__ == "__main__":
    unittest.main()
