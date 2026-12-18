"""Live progress checks without model loading, simulator activity or agent startup."""
import json
from datetime import datetime
import os
from pathlib import Path
import shutil
import subprocess
import sys
import unittest

from controller_jobs import JobManager
from controller_progress import progress_path, read_progress, write_progress
from test_controller import workspace_temporary, cleanup_workspace

REPO = Path(__file__).resolve().parents[2]
REQUEST = "20261212_200000_aabbccdd"


class MeasurementProgressTests(unittest.TestCase):
    def setUp(self):
        self.temporary = workspace_temporary()
        self.root = Path(self.temporary.name)

    def tearDown(self):
        cleanup_workspace(self.temporary)

    def test_request_isolation_and_incomplete_updates(self):
        write_progress(self.root, REQUEST, "prepare", "Mérési környezet másolása")
        start = read_progress(self.root, REQUEST)["phase_started_at"]
        write_progress(self.root, REQUEST, "prepare", "Modell betöltése")
        self.assertEqual(read_progress(self.root, REQUEST)["phase_started_at"], start)
        self.assertIsNone(read_progress(self.root, "20261212_200000_11223344"))
        path = progress_path(self.root, REQUEST)
        path.write_text('{"request_id":', encoding="utf-8")
        self.assertIsNone(read_progress(self.root, REQUEST))
        path.write_text(json.dumps({"request_id": "foreign", "phase": "measurement", "detail": "stale"}), encoding="utf-8")
        self.assertIsNone(read_progress(self.root, REQUEST))
        with self.assertRaises(ValueError):
            progress_path(self.root, "../../outside")

    def test_job_polls_live_progress_and_retains_failed_phase_after_restart(self):
        jobs = JobManager(self.root)
        release = self.root / "release"
        try:
            write_progress(self.root, REQUEST, "agent", "Agent fordítása")
            row = jobs.launch("run_measurement", "Fixture", [sys.executable, "-c",
                "import pathlib,sys,time; p=pathlib.Path(sys.argv[1]); "
                "exec('while not p.exists(): time.sleep(.02)'); sys.exit(3)", str(release)])
            with jobs.lock:
                jobs.records[row["id"]]["_measurement_progress_id"] = REQUEST
            self.assertEqual(jobs.jobs()[0]["progress"]["phase"], "agent")
            write_progress(self.root, REQUEST, "measurement", "Tesztfolyamat vizsgálata")
            self.assertEqual(jobs.jobs()[0]["progress"]["detail"], "Tesztfolyamat vizsgálata")
            self.assertNotIn("_measurement_progress_id", jobs.jobs()[0])
            release.touch()
            jobs.records[row["id"]]["_thread"].join(timeout=10)
            self.assertEqual(jobs.jobs()[0]["status"], "failed")
            self.assertEqual(jobs.jobs()[0]["progress"]["phase"], "measurement")
            other = JobManager(self.root)
            try:
                self.assertEqual(other.jobs()[0]["progress"]["phase"], "measurement")
            finally:
                other.close()
        finally:
            jobs.close()

    @unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 required")
    def test_real_powershell_updates_counts_timers_and_phase_without_log_parsing(self):
        write_progress(self.root, REQUEST, "measurement", "Tesztcsomag")
        phase_start = read_progress(self.root, REQUEST)["phase_started_at"]
        script = self.root / "progress.ps1"
        script.write_text(r'''param($Helper)
$ErrorActionPreference='Stop'
. $Helper
Set-MeasurementProgress measurement 'benign-editor · 1/2. ismétlés' -Current 2 -Total 12 -Unit 'teszteset'
Copy-Item -LiteralPath $env:RANSOMWARE_DEFENSE_PROGRESS_PATH -Destination "$env:RANSOMWARE_DEFENSE_PROGRESS_PATH.count"
Set-MeasurementProgress measurement 'Események megfigyelése' -DurationSeconds 30
Copy-Item -LiteralPath $env:RANSOMWARE_DEFENSE_PROGRESS_PATH -Destination "$env:RANSOMWARE_DEFENSE_PROGRESS_PATH.timer"
Set-MeasurementProgress drain 'Függő események feldolgozása'
''', encoding="utf-8")
        path = progress_path(self.root, REQUEST)
        result = subprocess.run([shutil.which("pwsh"), "-NoProfile", "-File", str(script),
            str(REPO / "scripts/measurement_progress.ps1")], env=dict(os.environ,
                RANSOMWARE_DEFENSE_PROGRESS_PATH=str(path), RANSOMWARE_DEFENSE_PROGRESS_ID=REQUEST),
            capture_output=True, encoding="utf-8", timeout=20)
        self.assertEqual(result.returncode, 0, result.stderr)
        count = json.loads(Path(str(path) + ".count").read_text(encoding="utf-8"))
        self.assertEqual((count["current"], count["total"], count["unit"]), (2, 12, "teszteset"))
        self.assertEqual(datetime.fromisoformat(count["phase_started_at"]), datetime.fromisoformat(phase_start))
        self.assertIn("ismétlés", count["detail"])
        timer = json.loads(Path(str(path) + ".timer").read_text(encoding="utf-8"))
        self.assertEqual(timer["duration_seconds"], 30)
        self.assertEqual(datetime.fromisoformat(timer["phase_started_at"]), datetime.fromisoformat(phase_start))
        self.assertEqual(read_progress(self.root, REQUEST)["phase"], "drain")
        self.assertNotEqual(read_progress(self.root, REQUEST)["phase_started_at"], phase_start)


if __name__ == "__main__":
    unittest.main()
