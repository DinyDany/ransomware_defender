"""Exercise the real PowerShell exporters with deliberately mixed archives."""
from __future__ import annotations

import hashlib
import html as html_parser
import json
from pathlib import Path
import shutil
import subprocess
import unittest

from test_controller import workspace_temporary, cleanup_workspace

REPO = Path(__file__).resolve().parents[2]
POWERSHELL = shutil.which("pwsh")
MEASUREMENT = "20260522_selected"
START = "2026-05-22T00:05:13.1047080Z"
FINISH = "2026-05-22T00:10:08.2200748Z"
INSIDE = "2026-05-22T00:09:00Z"
OLD = "2026-05-11T00:00:00Z"


@unittest.skipUnless(POWERSHELL, "PowerShell 7 is required by the exporters")
class MeasurementExportTests(unittest.TestCase):
    def setUp(self):
        self.temporary = workspace_temporary()
        self.root = Path(self.temporary.name)
        (self.root / "scripts").mkdir()
        for name in ("export_dashboard.ps1", "export_thesis_package.ps1",
                     "measurement_metadata.ps1", "measurement_export_scope.ps1", "report_formatting.ps1"):
            shutil.copyfile(REPO / "scripts" / name, self.root / "scripts" / name)
        self.source = self.root / "logs/runs" / MEASUREMENT
        self.source.mkdir(parents=True)
        self.write("run_metadata.json", {
            "measurement_id": MEASUREMENT, "measurement_name": "Selected measurement",
            "measurement_type": "Scope regression", "status": "completed",
            "active_profile": "DemoSafe", "dry_run": True,
            "started_at": START, "finished_at": FINISH, "created_at": "2026-05-22T00:05:10Z",
            "scenario_run_ids": ["own-scenario"], "scenario_run_count": 1,
        })
        self.write("detection_report.json", {
            "measurement_id": MEASUREMENT, "generated_at": INSIDE,
            "total_decisions": 3, "allow_count": 1, "warn_count": 1, "block_count": 1,
            "average_probability": .5, "max_probability": .9,
        })
        self.write("health_status.json", {"timestamp": INSIDE, "active_profile": "DemoSafe", "overall_status": "healthy"})
        # Poison both the archive and every former global fallback location.
        self.write("benign_baseline_report.json", {"generated_at": OLD, "total_scenarios": 9999})
        self.write("file_activity_model_metrics.json", {"accuracy": .999999, "model_name": "UNRELATED_MODEL"})
        self.write("sysmon_event_coverage_report.json", {"measurement_id": "foreign", "generated_at": INSIDE})
        self.write("response_report.json", {
            "measurement_id": MEASUREMENT, "generated_at": INSIDE, "total_response_actions": 99,
            "latest_actions": [{"measurement_id": "foreign", "timestamp": INSIDE}],
        })
        for path in ("logs/detection_report.json", "logs/sysmon_readiness/sysmon_silrad_readiness_report.json",
                     "ml-python/reports/file_activity_model_metrics.json", "ml-python/models/file_activity_model_metadata.json"):
            target = self.root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(json.dumps({"measurement_id": MEASUREMENT, "generated_at": INSIDE,
                                          "model_name": "GLOBAL_POISON", "total_decisions": 9999}), encoding="utf-8")
        (self.source / "dashboard.html").write_text("<h1>FOREIGN_OLD_DASHBOARD</h1>", encoding="utf-8")
        (self.source / "test_evaluation_summary.csv").write_text("FOREIGN_CSV", encoding="utf-8")
        self.output = self.root / "exports"

    def tearDown(self):
        cleanup_workspace(self.temporary)

    def write(self, name, data):
        path = self.source / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data), encoding="utf-8")

    def export(self, package=False, extra=(), success=True):
        script = "export_thesis_package.ps1" if package else "export_dashboard.ps1"
        option = "-OutputDirectory" if package else "-OutputFile"
        target = self.output if package else self.output / "dashboard.html"
        result = subprocess.run([POWERSHELL, "-NoProfile", "-File", str(self.root / "scripts" / script),
                                 "-InputDirectory", str(self.source), option, str(target), "-Quiet", *extra],
                                cwd=self.root, capture_output=True, encoding="utf-8", errors="replace", timeout=40)
        if success:
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        return result

    def manifest(self):
        return json.loads((self.output / "export_manifest.json").read_text(encoding="utf-8-sig"))

    def test_dashboard_excludes_foreign_nested_rows_stale_and_unbound_reports(self):
        self.export()
        html = html_parser.unescape((self.output / "dashboard.html").read_text(encoding="utf-8-sig"))
        self.assertIn("<h2>Detection Summary</h2>", html)
        for heading in ("Response Summary", "Benign Baseline Summary", "Sysmon Event Coverage", "Deprecated Local Experiment"):
            self.assertNotIn("<h2>" + heading, html)
        manifest = self.manifest()
        self.assertTrue(manifest["started_at"].startswith(START[:-1]))
        self.assertEqual(manifest["files"]["health_status.json"]["status"], "included")
        for name in ("response_report.json", "benign_baseline_report.json", "file_activity_model_metrics.json", "sysmon_event_coverage_report.json"):
            self.assertEqual(manifest["files"][name]["status"], "excluded")
        self.assertNotIn("GLOBAL_POISON", html)

    def test_legacy_restore_requires_its_scenario_summary_and_check_time(self):
        name = "controlled_encryption_restore_report.json"
        self.write("simulator_runs/own-scenario.json", dict(run_id="own-scenario", measurement_id=MEASUREMENT))
        self.write(name, dict(run_id="own-scenario", checked_at=INSIDE, restored_files=14))
        self.export(package=True)
        self.assertEqual(self.manifest()["files"][name]["binding"], "scenario_run_id")
        self.write(name, dict(run_id="own-scenario", checked_at=OLD, restored_files=14))
        self.output = self.root / "old-restore"
        self.export(package=True)
        self.assertEqual(self.manifest()["files"][name]["status"], "excluded")

    def test_missing_results_do_not_become_zero_counts_or_use_live_logs(self):
        (self.source / "detection_report.json").unlink()
        (self.root / "logs/events.jsonl").write_text(json.dumps({
            "measurement_id": MEASUREMENT, "timestamp": INSIDE, "eventType": "response_decision",
            "payload": {"decision": "block", "risk_score": .99},
        }) + "\n", encoding="utf-8")
        self.export()
        html = (self.output / "dashboard.html").read_text(encoding="utf-8-sig")
        self.assertNotIn("<h2>Detection Summary</h2>", html)
        self.assertNotIn("<h2>Alert Summary</h2>", html)
        self.assertNotIn("<h2>Primary Detection Model</h2>", html)

    def test_dashboard_shortens_process_paths_and_omits_unused_model_comparison(self):
        private_dir = r"C:\private\test-workspace"
        self.write("silrad_ml_decision_report.json", {
            "measurement_id": MEASUREMENT, "total_ml_decisions": 1, "ml_allow_count": 1,
            "latest_decisions": [{"timestamp": INSIDE, "event_code": 11,
                "image": private_dir + r"\RansomwareDefense.SafeWorker.exe",
                "ml_decision": "allow", "ml_probability": .13,
                "final_decision": "allow", "final_decision_source": "HEURISTIC_BASELINE"}],
        })
        self.write("file_activity_model_comparison_report.json", {
            "measurement_id": MEASUREMENT, "model_available_count": 0, "model_unavailable_count": 1,
        })
        self.export()
        html = html_parser.unescape((self.output / "dashboard.html").read_text(encoding="utf-8-sig"))
        self.assertIn("<summary>Recent model decisions (1)</summary>", html)
        self.assertIn(">RansomwareDefense.SafeWorker.exe</td>", html)
        self.assertIn(">Heuristic</td>", html)
        self.assertNotIn(private_dir, html)
        self.assertNotIn("File Activity ML Comparison", html)

    def test_late_summary_is_allowed_but_old_events_and_snapshot_are_excluded(self):
        self.write("detection_report.json", {"measurement_id": MEASUREMENT,
                                             "generated_at": "2026-12-09T00:00:00Z", "total_decisions": 3})
        self.write("health_status.json", {"timestamp": OLD, "active_profile": "DemoSafe"})
        self.write("sysmon_silrad_readiness_report.json", {"measurement_id": MEASUREMENT,
                   "generated_at": "2026-12-09T00:00:00Z"})
        self.write("alert_report.json", {"measurement_id": MEASUREMENT,
                                         "latest_alerts": [{"timestamp": OLD}], "alert_count": 1})
        self.write("silrad_process_window_report.json", {"measurement_id": MEASUREMENT,
                   "top_process_windows": [{"window_start": OLD, "window_end": INSIDE}]})
        self.export()
        files = self.manifest()["files"]
        self.assertEqual(files["detection_report.json"]["status"], "included")
        self.assertEqual(files["health_status.json"]["status"], "excluded")
        self.assertEqual(files["sysmon_silrad_readiness_report.json"]["status"], "excluded")
        self.assertEqual(files["alert_report.json"]["status"], "excluded")
        self.assertEqual(files["silrad_process_window_report.json"]["status"], "excluded")

    def test_package_regenerates_html_and_does_not_modify_source_or_copy_unscoped_files(self):
        before = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in self.source.iterdir()}
        self.export(package=True)
        html = (self.output / "dashboard.html").read_text(encoding="utf-8-sig")
        self.assertIn("Selected measurement", html)
        self.assertNotIn("FOREIGN_OLD_DASHBOARD", html)
        self.assertFalse((self.output / "test_evaluation_summary.csv").exists())
        self.assertFalse((self.output / "file_activity_model_metrics.json").exists())
        self.assertFalse((self.output / "sysmon_event_coverage_report.json").exists())
        self.assertFalse((self.output / "response_report.json").exists())
        self.assertTrue((self.output / "detection_report.json").exists())
        self.assertTrue((self.output / "run_metadata.json").exists())
        self.assertEqual(before, {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in self.source.iterdir()})

    def test_export_requires_matching_id_and_finished_measurement(self):
        self.export(extra=("-MeasurementId", "different"), success=False)
        self.assertFalse(self.output.exists())
        metadata = json.loads((self.source / "run_metadata.json").read_text(encoding="utf-8"))
        metadata.pop("finished_at")
        self.write("run_metadata.json", metadata)
        self.export(success=False)
        self.assertFalse(self.output.exists())
        (self.source / "run_metadata.json").unlink()
        self.export(success=False)
        self.assertFalse(self.output.exists())

    def test_package_rejects_nonempty_destination_instead_of_retaining_old_results(self):
        self.output.mkdir()
        foreign = self.output / "foreign_report.json"
        foreign.write_text('{"measurement_id":"foreign"}', encoding="utf-8")
        self.export(package=True, success=False)
        self.assertEqual(list(self.output.iterdir()), [foreign])

    def test_loss_and_missing_decisions_are_not_presented_as_success_or_allow(self):
        self.write("logger_diagnostics.json", {"generated_at": INSIDE, "logging_write_failures": 1})
        self.write("test_evaluation_report.json", {
            "measurement_id": MEASUREMENT, "total_scenarios": 1, "passed_scenarios": 0,
            "partial_scenarios": 0, "failed_scenarios": 1,
            "scenario_results": [{"scenario": "suspicious-rename", "run_id": "own-scenario", "total_decisions": 0,
                "evaluation_status": "failed", "evaluation_reason": "Suspicious activity was mostly allowed."}]
        })
        self.export()
        html = html_parser.unescape((self.output / "dashboard.html").read_text(encoding="utf-8-sig"))
        self.assertIn("Adatgyűjtés teljessége: Hiányos", html)
        self.assertIn("inconclusive", html)
        self.assertNotIn("mostly allowed", html)
        manifest = self.manifest()
        self.assertEqual(manifest["data_quality"]["status"], "incomplete")
        self.assertEqual(manifest["files"]["logger_diagnostics.json"]["status"], "included")
        for name, entry in manifest["files"].items():
            if entry["status"] == "included":
                self.assertEqual(entry["sha256"], hashlib.sha256((self.source / name).read_bytes()).hexdigest())

    def test_completed_transport_needs_a_drained_acknowledgment(self):
        self.write("test_evaluation_report.json", {"measurement_id": MEASUREMENT, "total_scenarios": 1,
            "scenario_results": [{"scenario": "benign-small", "run_id": "own-scenario", "total_decisions": 1, "evaluation_status": "passed"}]})
        metadata = json.loads((self.source / "run_metadata.json").read_text())
        metadata["data_quality"] = "complete"
        self.write("run_metadata.json", metadata)
        self.export()
        self.assertIn("Adatgyűjtés teljessége: Nem igazolt", (self.output / "dashboard.html").read_text(encoding="utf-8-sig"))
        self.write("measurement_shutdown.json", {"measurement_id": MEASUREMENT, "generated_at": INSIDE,
            "drain_completed": True, "data_quality": "complete", "collection_health": {"data_loss_or_processing_failure": False}})
        self.export()
        self.assertIn("Adatgyűjtés teljessége: Teljes", (self.output / "dashboard.html").read_text(encoding="utf-8-sig"))

    def test_advanced_restore_and_unrelated_termination_do_not_count_as_detection(self):
        self.write("test_evaluation_report.json", {
            "measurement_id": MEASUREMENT, "total_scenarios": 1, "passed_scenarios": 1,
            "scenario_results": [{"scenario": "advanced-ransomware-like", "run_id": "own-scenario",
                "worker_process_id": 12, "total_decisions": 5, "allow_count": 5, "warn_count": 0,
                "block_count": 0, "restore_successful": True, "evaluation_status": "passed"}],
        })
        self.write("advanced_ransomware_like_report.json", {
            "measurement_id": MEASUREMENT, "run_id": "own-scenario", "worker_process_id": 42,
            "aggregate_block_action_successful": True, "restore_successful": True,
        })
        self.export(package=True)
        html = (self.output / "dashboard.html").read_text(encoding="utf-8-sig")
        self.assertIn("No warning or block was recorded for the test process.", html)
        self.assertNotIn("Aggregate enforcement success", html)
        self.assertEqual(self.manifest()["files"]["advanced_ransomware_like_report.json"]["status"], "excluded")
        summary = (self.output / "thesis_measurement_summary.md").read_text(encoding="utf-8-sig")
        self.assertIn("| advanced-ransomware-like | 5 | 0 | 0 | failed |", summary)

    def test_scoped_report_counts_benign_case_without_decisions_as_inconclusive(self):
        self.write("test_evaluation_report.json", {
            "measurement_id": MEASUREMENT, "total_scenarios": 1, "passed_scenarios": 1,
            "scenario_results": [{"scenario": "benign-small", "run_id": "own-scenario",
                                  "total_decisions": 0, "evaluation_status": "passed"}],
        })
        script = self.root / "scope_test_report.ps1"
        script.write_text(
            """param($Source)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts/measurement_metadata.ps1')
$metadata = Read-MeasurementJson (Join-Path $Source 'run_metadata.json')
$report = Read-MeasurementJson (Join-Path $Source 'test_evaluation_report.json')
Set-TestReportMeasurementScope -TestReport $report -RunMetadata $metadata -MeasurementId $metadata.measurement_id |
    ConvertTo-Json -Depth 8
""", encoding="utf-8")
        result = subprocess.run([POWERSHELL, "-NoProfile", "-File", str(script), str(self.source)],
                                cwd=self.root, capture_output=True, encoding="utf-8", timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr)
        scoped = json.loads(result.stdout)
        self.assertEqual((scoped["passed_scenarios"], scoped["inconclusive_scenarios"]), (0, 1))
        scenario = scoped["scenario_results"][0]
        self.assertEqual(scenario["evaluation_status"], "inconclusive")
        self.assertIsNone(scenario["allow_rate"])


if __name__ == "__main__":
    unittest.main()
