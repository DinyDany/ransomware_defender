"""Controller boundaries and actual subprocess lifecycle checks, without malware."""
from __future__ import annotations

import asyncio
import json
import os
from pathlib import Path
import sys
import shutil
import subprocess
import time
import unittest
import uuid
from unittest.mock import Mock, patch

from controller_app import create_app
from controller_data import ResearchData
from controller_jobs import JobManager
from controller_identity import APPLICATION, workspace_id

TEST_ROOT = Path(__file__).resolve().parents[2] / "artifacts/controller_tests"


def workspace_temporary():
    TEST_ROOT.mkdir(parents=True, exist_ok=True)
    # Python 3.13's Windows mode=0700 temporary directories exclude the sandbox
    # token. Inherit the workspace ACL instead, in a unique checked directory.
    class WorkspaceTemporary:
        def __init__(self):
            self.name = str(TEST_ROOT / uuid.uuid4().hex)
            Path(self.name).mkdir()

        def cleanup(self):
            path = Path(self.name).resolve()
            if not path.is_relative_to(TEST_ROOT.resolve()):
                raise ValueError("Temporary test directory escaped the workspace")
            shutil.rmtree(path)
    return WorkspaceTemporary()


def cleanup_workspace(temporary):
    if not Path(temporary.name).resolve().is_relative_to(TEST_ROOT.resolve()):
        raise ValueError("Temporary test directory escaped the workspace")
    temporary.cleanup()


class ControllerHTTPTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.temporary = workspace_temporary()
        self.root = Path(self.temporary.name)
        (self.root / "ml-python/reports").mkdir(parents=True)
        (self.root / "logs").mkdir()
        (self.root / "logs/dashboard.html").write_text("<script>parent.location='bad'</script><h1>Report</h1>", encoding="utf-8")
        (self.root / "ml-python/reports/predictions.csv").write_text(
            "guid,label,predicted,partition,method\na,1,1,test,selected\nb,1,0,test,selected\nc,0,1,test,selected\nd,0,0,nested,reference\n", encoding="utf-8")
        self.jobs = JobManager(self.root)
        self.app = create_app(self.root, self.jobs)

    def tearDown(self):
        self.jobs.close()
        cleanup_workspace(self.temporary)

    async def request(self, path, method="GET", body=None, headers=None):
        from urllib.parse import urlsplit
        parsed = urlsplit(path)
        raw_body = json.dumps(body).encode() if body is not None else b""
        values = {"host":"127.0.0.1:8765", **(headers or {})}
        if body is not None:
            values.update({"content-type":"application/json", "content-length":str(len(raw_body))})
        scope = {"type":"http", "asgi":{"version":"3.0","spec_version":"2.4"}, "http_version":"1.1",
            "method":method, "scheme":"http", "path":parsed.path, "raw_path":parsed.path.encode(),
            "query_string":parsed.query.encode(), "root_path":"", "headers":[(k.encode(),v.encode()) for k,v in values.items()],
            "client":("127.0.0.1",12345), "server":("127.0.0.1",8765)}
        messages, sent = [], False
        async def receive():
            nonlocal sent
            if not sent:
                sent = True
                return {"type":"http.request", "body":raw_body, "more_body":False}
            await asyncio.Event().wait()
        async def send(message):
            messages.append(message)
        await self.app(scope, receive, send)
        start = next(m for m in messages if m["type"] == "http.response.start")
        payload = b"".join(m.get("body",b"") for m in messages if m["type"] == "http.response.body")
        response_headers = {k.decode():v.decode() for k,v in start["headers"]}
        return start["status"], response_headers, payload

    async def authorization(self):
        code, _, body = await self.request("/api/bootstrap")
        self.assertEqual(code,200)
        return {"origin":"http://127.0.0.1:8765", "x-controller-token":json.loads(body)["token"]}

    async def test_cross_site_and_hostile_host_cannot_read_control_session(self):
        self.assertEqual((await self.request("/api/bootstrap", headers={"origin":"https://outside.example"}))[0],403)
        self.assertEqual((await self.request("/api/bootstrap", headers={"host":"outside.example"}))[0],400)
        self.assertEqual((await self.request("/api/bootstrap", headers={"sec-fetch-site":"cross-site"}))[0],403)

    async def test_actions_require_session_token_and_reject_shell_arguments(self):
        with patch.object(self.jobs,"action") as action:
            self.assertEqual((await self.request("/api/actions","POST",{"action":"python_tests"}))[0],403)
            auth = await self.authorization()
            self.assertEqual((await self.request("/api/actions","POST",{"action":"python_tests","command":"anything"},auth))[0],422)
            action.assert_not_called()
        self.assertEqual((await self.request("/api/actions","POST",{"action":"anything"},auth))[0],409)

    async def test_table_filters_count_false_positives_and_preserve_source_row(self):
        _, _, body = await self.request("/api/bootstrap")
        identifier = next(f["id"] for f in json.loads(body)["files"] if f["name"] == "predictions.csv")
        code, _, body = await self.request(f"/api/tables/{identifier}?outcome=fp&partition=test&method=selected")
        data = json.loads(body)
        self.assertEqual(code,200)
        self.assertEqual(data["total"],4)
        self.assertEqual(data["filtered"],1)
        self.assertEqual(data["rows"][0]["guid"],"c")
        self.assertEqual(data["rows"][0]["csv_row"],4)

    async def test_html_report_is_sandboxed_and_unknown_files_are_inaccessible(self):
        _, _, body = await self.request("/api/bootstrap")
        identifier = next(f["id"] for f in json.loads(body)["files"] if f["name"] == "dashboard.html")
        code, headers, body = await self.request(f"/api/files/{identifier}/preview")
        self.assertEqual(code,200)
        self.assertIn("sandbox allow-scripts",headers["content-security-policy"])
        self.assertNotIn("allow-same-origin",headers["content-security-policy"])
        self.assertEqual((await self.request("/api/files/not-a-file/content"))[0],409)
        self.assertFalse(ResearchData(self.root).allowed(self.root / "../private.json"))

    async def test_only_owned_processes_can_be_cancelled(self):
        auth = await self.authorization()
        code, _, _ = await self.request("/api/jobs/12345/cancel","POST",{},auth)
        self.assertEqual(code,409)
        code, _, _ = await self.request("/api/services/api/stop","POST",{},auth)
        self.assertEqual(code,409)

    async def test_enforcement_requires_explicit_boolean_confirmation_and_rejects_targets(self):
        auth = await self.authorization()
        endpoint = "/api/services/agent/start"
        confirmed = {"enforce": True, "confirm_enforcement": True}
        self.assertEqual((await self.request(endpoint, "POST", confirmed))[0], 403)
        for body in ({"enforce": True}, {"confirm_enforcement": True}):
            self.assertEqual((await self.request(endpoint, "POST", body, auth))[0], 409)
        for body in ({**confirmed, "pid": 42}, {**confirmed, "enforce": "true"}, {"profile": "DemoSafe"}):
            self.assertEqual((await self.request(endpoint, "POST", body, auth))[0], 422)
        self.assertEqual((await self.request("/api/services/api/start", "POST", confirmed, auth))[0], 409)
        with patch.object(self.jobs, "start_agent", return_value={"id":"test"}) as start:
            for body in (None, {}, confirmed, {}):
                self.assertEqual((await self.request(endpoint, "POST", body, auth))[0], 202)
                start.assert_called_with(enforce=body == confirmed, confirm_enforcement=body == confirmed)

    async def test_live_counters_require_a_fresh_matching_owned_agent(self):
        session = uuid.uuid4().hex
        row = dict(id="test", status="running", kind="service", created_at="", service="agent", pid=42,
                   _session=session, _launched=time.time()-15, enforce=False, finished_at=None)
        self.jobs.records["test"] = row
        data = dict(session=session, pid=42, profile="SilradProcessEvents", updated=int(time.time()*1000),
                    received=30, scored=3, warnings=1, blocks=2, terminated=0, unavailable=1, unconfirmed=0,
                    sysmon=True, processing_error=False, model_error=False)
        path = self.jobs.directory / (session + ".status")
        try:
            with patch.object(self.jobs, "api_status", return_value={}):
                path.write_text(json.dumps(data))
                _, _, body = await self.request("/api/state")
                self.assertEqual(json.loads(body)["agent"]["live"], data)
                recent = [dict(at="2026-12-18T12:02:13+00:00", name="ő"*250 + ".exe", pid=pid,
                               decision="block", probability=.9) for pid in range(110, 100, -1)]
                history = dict(data, scored=12, warnings=1, blocks=11, recent_detections=recent, last_detection=recent[0])
                path.write_text(json.dumps(history))
                _, _, body = await self.request("/api/state")
                self.assertEqual(json.loads(body)["agent"]["live"], history)
                for override in ({"session": "other"}, {"pid": 5}, {"profile": "SilradProcessEventsEnforced"},
                                 {"updated": 1}, {"scored": -1}, {"sysmon": "yes"}, {"extra": "x"*32768}):
                    path.write_text(json.dumps({**data, **override}))
                    agent = self.jobs.agent_state()
                    self.assertTrue(agent["status_missing"])
                    self.assertNotIn("live", agent)
                path.write_text("{")
                self.assertNotIn("live", self.jobs.agent_state())
                row["status"] = "cancelled"
                self.assertIsNone(self.jobs.agent_state())
        finally:
            self.jobs.records.clear()

    async def test_recent_exports_stay_on_first_page_with_many_documents(self):
        docs = self.root / "docs"
        docs.mkdir()
        for i in range(60):
            (docs / f"notes-{i}.md").write_text("notes", encoding="utf-8")
        await self.request("/api/bootstrap")
        folder = self.root / "logs/controller/exports/new"
        folder.mkdir(parents=True)
        now = time.time()
        for offset, name in enumerate(("thesis_measurement_summary.md", "dashboard.html", "export_manifest.json"), 1):
            path = folder / name
            path.write_text("{}", encoding="utf-8")
            os.utime(path, (now + offset, now + offset))
        for endpoint in ("/api/catalog", "/api/bootstrap"):
            code, _, body = await self.request(endpoint)
            self.assertEqual(code, 200)
            files = json.loads(body)["files"]
            self.assertEqual([f["name"] for f in files[:3]],
                             ["export_manifest.json", "dashboard.html", "thesis_measurement_summary.md"])
            self.assertEqual(sum(f["kind"] == "document" for f in files), 60)
            self.assertEqual(next(f for f in files if f["suffix"] == ".html"), files[1])

    async def test_export_source_is_a_catalog_identifier_and_not_a_path(self):
        auth = await self.authorization()
        with patch.object(self.jobs,"action",return_value={"id":"test"}) as action:
            code, _, _ = await self.request("/api/actions","POST",{"action":"export_dashboard","source":"../../private"},auth)
            self.assertEqual(code,409)
            action.assert_not_called()
            _, _, body = await self.request("/api/bootstrap")
            source = json.loads(body)["runs"][0]["id"]
            code, _, _ = await self.request("/api/actions","POST",{"action":"export_dashboard","source":source},auth)
            self.assertEqual(code,202)
            action.assert_called_once_with("export_dashboard",self.root / "logs")

    async def test_root_serves_local_assets_with_no_external_script_permission(self):
        code, headers, body = await self.request("/")
        self.assertEqual(code,200)
        self.assertIn(b'/assets/app.js',body)
        self.assertIn("script-src 'self'",headers["content-security-policy"])

    async def test_identity_matches_the_workspace_being_served(self):
        code, _, body = await self.request("/api/identity")
        identity = json.loads(body)
        self.assertEqual(code,200)
        self.assertEqual(identity["application"],APPLICATION)
        self.assertEqual(identity["workspace_id"],workspace_id(self.root))


class ProcessLifecycleTests(unittest.TestCase):
    def setUp(self):
        self.temporary = workspace_temporary()
        self.jobs = JobManager(Path(self.temporary.name))

    def tearDown(self):
        self.jobs.close()
        cleanup_workspace(self.temporary)

    def await_status(self, identifier, status):
        deadline = time.monotonic() + 8
        while time.monotonic() < deadline:
            if self.jobs.records[identifier]["status"] == status:
                return
            time.sleep(.02)
        self.fail(f"Expected {status}, got {self.jobs.records[identifier]['status']}")

    def test_full_agent_suite_includes_integration_tests_and_keeps_quick_action(self):
        self.jobs.powershell = "pwsh.exe"
        with patch("shutil.which", return_value="dotnet"), patch.object(self.jobs, "launch") as launch:
            self.jobs.action("agent_tests_full")
            full = launch.call_args.args[2]
            self.jobs.action("agent_tests")
            quick = launch.call_args.args[2]
        self.assertEqual(full[:2], ["dotnet", "test"])
        self.assertTrue(full[2].endswith("RansomwareDefense.Agent.Tests.csproj"))
        self.assertNotIn("--filter", full)
        self.assertEqual(quick[:3], full[:3])
        self.assertIn("--filter", quick)

    def test_full_agent_suite_and_measurement_exports_require_pwsh(self):
        self.jobs.powershell = "powershell.exe"
        with patch("shutil.which", return_value="dotnet"), patch.object(self.jobs, "launch") as launch:
            for action in ("agent_tests_full", "export_dashboard", "export_thesis"):
                with self.subTest(action=action), self.assertRaisesRegex(ValueError, "PowerShell 7"):
                    self.jobs.action(action, self.jobs.root / "logs")
            launch.assert_not_called()
            self.jobs.action("export_dashboard", self.jobs.root / "logs/runs/example_silrad_replay")
            self.assertIn("ml-python/src/silrad_replay_report.py", launch.call_args.args[2])

    def test_exit_code_and_unicode_output_are_preserved(self):
        row = self.jobs.launch("test","Test",[sys.executable,"-c","print('ellenőrzés'); raise SystemExit(3)"])
        self.await_status(row["id"],"failed")
        self.assertEqual(self.jobs.records[row["id"]]["exit_code"],3)
        self.assertIn("ellenőrzés",self.jobs.log(row["id"]))

    def test_busy_rejection_cancellation_and_saved_history(self):
        row = self.jobs.launch("test","Test",[sys.executable,"-c","import time; time.sleep(60)"])
        self.await_status(row["id"],"running")
        with self.assertRaises(ValueError):
            self.jobs.launch("other","Other",[sys.executable,"-c","pass"])
        self.jobs.cancel(row["id"])
        self.await_status(row["id"],"cancelled")
        stored = json.loads((self.jobs.directory / f"{row['id']}.json").read_text(encoding="utf-8"))
        self.assertEqual(stored["status"],"cancelled")

    def test_unsafe_agent_profile_is_rejected(self):
        base = self.jobs.root / "agent-csharp/RansomwareDefense.Agent"
        base.mkdir(parents=True)
        (base / "appsettings.json").write_text('{"Profile":"SilradProcessEvents"}')
        (base / "appsettings.SilradProcessEvents.json").write_text('{"DryRun":false}')
        with self.assertRaises(ValueError):
            self.jobs.safe_profile()

    def test_controller_validates_both_profiles_without_editing_defaults(self):
        source = Path(__file__).resolve().parents[2] / "agent-csharp/RansomwareDefense.Agent"
        base = self.jobs.root / "agent-csharp/RansomwareDefense.Agent"
        base.mkdir(parents=True)
        for path in source.glob("appsettings*.json"):
            shutil.copyfile(path, base / path.name)
        self.jobs.safe_profile()
        self.jobs.safe_profile(enforce=True)
        self.assertEqual((base/"appsettings.json").read_bytes(), (source/"appsettings.json").read_bytes())
        path = base / "appsettings.SilradProcessEventsEnforced.json"
        profile = json.loads(path.read_text(encoding="utf-8-sig"))
        for section, key, value in (("MonitoringScope", "LabOnly", False), ("Response", "AllowProcessTermination", True),
                                    ("Model", "RestEndpoint", "http://localhost:9000"),
                                    ("SilradModel", "DecisionMode", "MlAdvisory")):
            path.write_text(json.dumps({**profile, section: {**profile[section], key: value}}))
            with self.assertRaises(ValueError):
                self.jobs.safe_profile(enforce=True)

    @unittest.skipUnless(sys.platform == "win32", "Windows agent")
    def test_confirmed_start_pins_own_model_and_rechecks_after_build_without_launching_an_agent(self):
        metadata = self.jobs.root / "ml-python/models/silrad_process_events_metadata.json"
        metadata.parent.mkdir(parents=True)
        digest, representation = "a"*64, "silrad_process_events_v2"
        metadata.write_text(json.dumps(dict(model_sha256=digest, representation=representation, calibration={"block_threshold": .8})))
        status = dict(healthy=True, owned=True, representation=representation, model_hash=digest, block_threshold=.8)
        with patch.object(self.jobs, "api_status", return_value=status):
            for key, value in (("owned", False), ("model_hash", "b"*64), ("block_threshold", .7)):
                with patch.object(self.jobs, "api_status", return_value={**status, key:value}), self.assertRaises(ValueError):
                    self.jobs._agent_model(True)
            self.assertEqual(self.jobs._agent_model(False), ["observe"])
            self.assertEqual(self.jobs._agent_model(True), ["enforce",digest,"0.8"])
            assembly = self.jobs.root / "agent-csharp/RansomwareDefense.Agent/bin/Debug/net8.0/RansomwareDefense.Agent.dll"
            assembly.parent.mkdir(parents=True)
            assembly.touch()
            with patch.object(self.jobs, "safe_profile"), patch("shutil.which",return_value="dotnet"), \
                    patch("threading.Thread") as thread:
                try:
                    self.jobs.records["api"] = dict(id="api", service="api", status="running", kind="service",
                                                     _process=Mock(**{"poll.return_value": None}))
                    build = self.jobs.start_agent(enforce=True,confirm_enforcement=True)
                    self.assertTrue(build["enforce"])
                    after = thread.call_args.kwargs["args"][3]
                    with patch.object(self.jobs, "api_status",return_value={**status,"owned":False}), self.assertRaises(ValueError):
                        after(None)
                    self.assertIsNone(self.jobs.owned_service("agent"))
                    after(None)
                    agent = self.jobs.owned_service("agent")
                    self.assertTrue(agent["enforce"])
                    command = thread.call_args.kwargs["args"][1]
                    self.assertEqual(command[2:],["--controller-session",agent["_session"],"enforce",digest,"0.8"])
                    self.assertEqual(self.jobs.stop_agent()["id"], agent["id"])
                finally:
                    self.jobs.records.clear()

    def test_cancellation_stops_descendants_and_keeps_unrelated_process_alive(self):
        heartbeat = self.jobs.root / "heartbeat.txt"
        child_code = f"import time; from pathlib import Path; p=Path({str(heartbeat)!r}); exec('while True: p.write_text(str(time.time())); time.sleep(.03)')"
        parent_code = f"import subprocess,sys,time; subprocess.Popen([sys.executable,'-c',{child_code!r}]); time.sleep(60)"
        external = subprocess.Popen([sys._base_executable,"-c","import time; time.sleep(60)"],
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            row = self.jobs.launch("tree","Tree",[sys.executable,"-c",parent_code])
            deadline = time.monotonic() + 8
            while not heartbeat.exists() and time.monotonic() < deadline:
                time.sleep(.02)
            self.assertTrue(heartbeat.exists())
            self.jobs.cancel(row["id"])
            self.await_status(row["id"],"cancelled")
            stamp = heartbeat.stat().st_mtime_ns
            time.sleep(.15)
            self.assertEqual(stamp,heartbeat.stat().st_mtime_ns)
            self.assertIsNone(external.poll())
        finally:
            external.terminate()
            external.wait(timeout=5)

    def test_api_exit_revokes_the_dependent_agents_permission(self):
        # Two idle fixtures exercise the real job lifecycle without loading the agent.
        with self.jobs.lock:
            api = self.jobs.launch("api", "API", [sys.executable, "-c", "pass"], kind="service", service="api")
            agent = self.jobs.launch("agent", "Agent", [sys.executable, "-c", "import time; time.sleep(10)"],
                                     kind="service", service="agent")
            self.jobs.records[agent["id"]].update(enforce=True, _api_job=api["id"])
        self.await_status(api["id"], "succeeded")
        self.await_status(agent["id"], "cancelled")

    def test_failed_training_restores_the_model_metadata_and_report(self):
        paths = ["ml-python/models/silrad_process_events.joblib", "ml-python/models/silrad_process_events_metadata.json",
            "ml-python/reports/silrad_process_events_optimized_metrics.json"]
        for relative in paths:
            path = self.jobs.root / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"original")
        validate, restore = self.jobs.model_backup()
        code = ";".join(f"__import__('pathlib').Path({str(self.jobs.root / relative)!r}).write_bytes(b'partial')" for relative in paths)
        row = self.jobs.launch("training","Training",[sys.executable,"-c",code+";raise SystemExit(2)"], after=validate, rollback=restore)
        self.await_status(row["id"],"failed")
        self.jobs.records[row["id"]]["_thread"].join(timeout=5)
        self.assertTrue(self.jobs.records[row["id"]]["model_restored"])
        for relative in paths:
            self.assertEqual((self.jobs.root / relative).read_bytes(),b"original")


if __name__ == "__main__":
    unittest.main()
