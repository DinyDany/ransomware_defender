"""Owned processes and a fixed action registry; no browser-supplied commands."""
from __future__ import annotations

from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.request
import uuid

from controller_progress import read_progress, write_progress
from process_model_registry import DEFAULT_MODEL, MODEL_ENV, model_files

OBSERVE_PROFILE = "SilradProcessEvents"
ENFORCE_PROFILE = "SilradProcessEventsEnforced"
# Ten detections plus the latest detection and termination can include JSON-escaped Unicode names.
MAX_AGENT_STATUS_BYTES = 24 * 1024


ACTIONS = [
    {"id": "python_tests", "title": "Python-tesztek", "group": "Ellenőrzés", "description": "Modellek és vezérlő."},
    {"id": "agent_tests", "title": "Agenttesztek", "group": "Ellenőrzés", "description": "Folyamatmodell, riasztások és konfiguráció."},
    {"id": "agent_tests_full", "title": "Teljes C#-tesztcsomag", "group": "Ellenőrzés", "description": "Az agent, a szimulátor és a riportok ellenőrzése külön tesztmappákban."},
    {"id": "sysmon_check", "title": "Sysmon ellenőrzése", "group": "Ellenőrzés", "description": "Naplóhozzáférés és eseménytípusok."},
    {"id": "compare_generalization", "title": "Kísérleti jelöltek összevetése", "group": "Modellek", "description": "Tíz jelölt, elkülönített sorozatok. Az aktív modell megmarad."},
    {"id": "train_variants", "title": "Extra Trees és HistGradientBoosting tanítása", "group": "Modellek", "description": "SILRAD v2, az eredeti Random Forest változatlan marad.", "confirm": "A két modell meglévő fájljait az új tanítás eredménye váltja fel."},
    {"id": "verify_study", "title": "Mérés ellenőrzése", "group": "Modellek", "description": "Mentett predikciók ellenőrzése, újratanítás nélkül."},
    {"id": "train_v2", "title": "Random Forest v2 újratanítása", "group": "Modellek", "description": "Leállított API és agent szükséges.", "confirm": "Az újratanítás felülírja a Random Forest v2 modellfájlt a korábbi GUID-felosztás alapján."},
    {"id": "export_dashboard", "title": "Dashboard készítése", "group": "Export", "description": "HTML-riport a kiválasztott mérésből."},
    {"id": "export_thesis", "title": "Jelentés készítése", "group": "Export", "description": "Összefoglaló és mellékletek a kiválasztott mérésből."},
]


def now():
    return datetime.now(timezone.utc).isoformat()


class JobManager:
    def __init__(self, root):
        self.root = Path(root).resolve()
        self.directory = self.root / "logs/controller/jobs"
        self.directory.mkdir(parents=True, exist_ok=True)
        self.lock = threading.RLock()
        self.records = {}
        self.closed = False
        self.python = sys.executable
        self.powershell = shutil.which("pwsh") or shutil.which("powershell")

    def public(self, row):
        with self.lock:
            result = {key: value for key, value in row.items() if not key.startswith("_")}
            identifier = row.get("_measurement_progress_id")
            if identifier and not row.get("finished_at"):
                result["progress"] = read_progress(self.root, identifier) or result.get("progress")
            return result

    def persist(self, row):
        path = self.directory / f"{row['id']}.json"
        temporary = path.with_suffix(".tmp")
        temporary.write_text(json.dumps(self.public(row), ensure_ascii=False, indent=2), encoding="utf-8")
        temporary.replace(path)

    def jobs(self):
        with self.lock:
            live = {key: self.public(row) for key, row in self.records.items()}
            for path in sorted(self.directory.glob("*.json"), reverse=True)[:100]:
                try:
                    row = json.loads(path.read_text(encoding="utf-8"))
                    if not re.fullmatch(r"\d{8}_\d{6}_[a-f0-9]{8}", str(row.get("id", ""))):
                        continue
                    if row["id"] not in live:
                        if row["status"] in {"queued", "running", "stopping"}:
                            row["status"] = "interrupted"
                        live[row["id"]] = row
                except (OSError, ValueError, KeyError):
                    continue
            return sorted(live.values(), key=lambda row: row["created_at"], reverse=True)[:100]

    def busy(self):
        with self.lock:
            return any(row["kind"] == "task" and row["finished_at"] is None for row in self.records.values())

    def owned_service(self, name):
        with self.lock:
            return next((row for row in self.records.values() if row.get("service") == name
                and row["status"] in {"queued", "running", "stopping"}), None)

    def launch(self, action, title, command, *, kind="task", service=None, env=None, after=None, rollback=None, finish=None):
        with self.lock:
            if self.closed:
                raise ValueError("A vezérlő leállítás alatt van.")
            if kind == "task" and self.busy():
                raise ValueError("Már fut egy művelet. Várd meg a végét vagy állítsd le.")
            if service and self.owned_service(service):
                raise ValueError("Ez a szolgáltatás már fut vagy indul.")
            identifier = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S_") + uuid.uuid4().hex[:8]
            row = {"id": identifier, "action": action, "title": title, "kind": kind, "service": service,
                "status": "queued", "created_at": now(), "started_at": None, "finished_at": None,
                "pid": None, "exit_code": None, "error": None,
                "log_path": f"logs/controller/jobs/{identifier}.log", "_process": None, "_cancel": False, "_job": None}
            self.records[identifier] = row
            self.persist(row)
            thread = threading.Thread(target=self._run, args=(row, command, env, after, rollback, finish), daemon=True)
            row["_thread"] = thread
            thread.start()
            return self.public(row)

    def _run(self, row, command, extra_env, after, rollback, finish=None):
        try:
            environment = dict(os.environ, PYTHONUNBUFFERED="1", PYTHONIOENCODING="utf-8")
            environment.update(extra_env or {})
            options = {"creationflags": subprocess.CREATE_NO_WINDOW} if os.name == "nt" else {"start_new_session": True}
            with (self.root / row["log_path"]).open("wb") as output:
                with self.lock:
                    if row["_cancel"] or self.closed:
                        row["status"] = "cancelled"
                        return
                    if os.name == "nt":
                        from controller_windows import WindowsJob
                        row["_job"] = WindowsJob()
                    process = subprocess.Popen(command, cwd=self.root, env=environment,
                        stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT, **options)
                    row["_process"] = process
                    if row["_job"]:
                        try:
                            row["_job"].assign(process)
                        except OSError:
                            process.terminate()
                            process.wait(timeout=5)
                            raise
                    row.update(_process=process, status="running", started_at=now(), pid=process.pid)
                    self.persist(row)
                code = process.wait()
            with self.lock:
                row.update(exit_code=code, status="cancelled" if row["_cancel"] else "succeeded" if code == 0 else "failed")
                if code != 0 and not row["_cancel"]:
                    row["error"] = "A folyamat hibával állt le. A részletek a naplóban olvashatók."
                if code == 0 and not row["_cancel"] and not self.closed and after:
                    after(row)
        except Exception as exc:
            with self.lock:
                row.update(status="failed", error=str(exc))
        finally:
            with self.lock:
                if row["_job"]:
                    row["_job"].close()
                if row["service"] == "api":
                    # A replacement listener must not inherit an active session's permission.
                    agent = self.owned_service("agent")
                    if agent and agent.get("enforce") and agent.get("_api_job") == row["id"]:
                        try:
                            self.cancel(agent["id"])
                        except (OSError, ValueError, subprocess.SubprocessError) as exc:
                            row.update(status="failed", error=f"Az agent leállítása nem sikerült: {exc}")
                if finish:
                    try:
                        finish(row)
                    except Exception as exc:
                        row.update(status="failed", error=f"A mérési eredmény mentése sikertelen: {exc}")
                if rollback and row["status"] != "succeeded":
                    try:
                        rollback(row)
                    except Exception as exc:
                        row.update(status="failed", error=f"A biztonsági másolat visszaállítása nem sikerült: {exc}")
                row["finished_at"] = now()
                if row.get("_measurement_progress_id"):
                    row["progress"] = read_progress(self.root, row["_measurement_progress_id"])
                self.persist(row)

    def start_measurement(self, request, holdout_source=None):
        from controller_measurements import make_plan, publish_measurement, write_json, SILRAD_MODES, COMPARISON_MODES
        with self.lock:
            if self.busy():
                raise ValueError("Már fut egy művelet. Várd meg a végét vagy állítsd le.")
            live = request.mode not in SILRAD_MODES and request.mode != "holdout_evaluation"
            if live and self.owned_service("agent"):
                raise ValueError("Mérés előtt állítsd le az agentet.")
            if request.mode not in SILRAD_MODES and (not self.powershell or Path(self.powershell).stem.lower() != "pwsh"):
                raise ValueError("A méréshez PowerShell 7 (pwsh) szükséges.")
            if live and os.name != "nt":
                raise ValueError("Az agentmérések Windows rendszeren futtathatók.")
            if (live or request.mode == "silrad_replay") and not shutil.which("dotnet"):
                raise ValueError("A méréshez a .NET SDK szükséges.")
            plan = make_plan(self.root, request, holdout_source)
            path = self.root / "logs/controller/measurement_requests" / (plan["id"] + ".json")
            write_json(path, plan)
            write_progress(self.root, plan["id"], "prepare", "Mérés indítása")
            def finish(row):
                publish_measurement(self.root, plan, row)
            title = plan["title"] if request.mode in COMPARISON_MODES else f"{plan['title']} · {request.profile}"
            row = self.launch("run_measurement", title,
                [self.python, "-u", "ml-python/src/controller_measurements.py", "--root", str(self.root), "--plan", str(path)], finish=finish)
            self.records[row["id"]]["measurement_mode"] = request.mode
            self.records[row["id"]]["measurement_profile"] = request.profile
            self.records[row["id"]]["measurement_model"] = (request.model_id if request.mode not in COMPARISON_MODES
                and plan["representation"].startswith("silrad_process_events_") else None)
            self.records[row["id"]]["_measurement_progress_id"] = plan["id"]
            self.persist(self.records[row["id"]])
            return self.public(self.records[row["id"]])

    def cancel(self, identifier):
        with self.lock:
            row = self.records.get(identifier)
            if not row:
                raise ValueError("Csak a vezérlő jelenlegi példánya által indított folyamat állítható le.")
            if row["status"] not in {"queued", "running", "stopping"}:
                return self.public(row)
            row["_cancel"] = True
            row["status"] = "stopping"
            process = row["_process"]
            try:
                self.persist(row)
            except OSError:
                # A logging failure must never prevent stopping an owned service.
                if not row.get("service"):
                    raise
        if process and process.poll() is None:
            if os.name == "nt":
                row["_job"].kill()
            else:
                os.killpg(process.pid, signal.SIGTERM)
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired as exc:
                raise ValueError("A leállítás nem fejeződött be; a folyamat állapotát ellenőrizd a naplóban.") from exc
        return self.public(row)

    def stop_agent(self):
        # A build can finish between rendering the stop button and receiving the click.
        with self.lock:
            row = self.owned_service("agent") or next((r for r in self.records.values()
                if r["action"] == "build_agent" and r["status"] in {"queued", "running", "stopping"}), None)
            if not row:
                raise ValueError("A vezérlőnek nincs futó vagy induló agentje.")
            return self.cancel(row["id"])

    def close(self):
        with self.lock:
            self.closed = True
            identifiers = list(self.records)
        for identifier in identifiers:
            try:
                self.cancel(identifier)
            except (OSError, ValueError, subprocess.SubprocessError):
                pass
        for row in list(self.records.values()):
            thread = row.get("_thread")
            if thread and thread is not threading.current_thread():
                thread.join(timeout=12)

    def log(self, identifier):
        if not re.fullmatch(r"\d{8}_\d{6}_[a-f0-9]{8}", identifier):
            raise ValueError("Ismeretlen művelet.")
        path = self.directory / f"{identifier}.log"
        if not path.is_file():
            return "A folyamat indulására várunk…"
        with path.open("rb") as stream:
            stream.seek(max(0, path.stat().st_size - 100_000))
            return stream.read().decode("utf-8", errors="replace")

    def api_status(self):
        owned = self.owned_service("api")
        status = {"running": False, "owned": bool(owned), "job_id": owned["id"] if owned else None}
        try:
            opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
            with opener.open("http://127.0.0.1:8000/health?representation=silrad_process_events_v2", timeout=0.6) as response:
                health = json.loads(response.read(200_000))
            status.update(running=True, healthy=health.get("model_loaded") is True and health.get("using_mock_model") is False,
                representation=health.get("input_representation"), model_hash=health.get("model_sha256"),
                model_id=health.get("model_id", DEFAULT_MODEL),
                block_threshold=health.get("block_threshold"), error=health.get("load_error"))
        except Exception:
            status["healthy"] = False
        return status

    def port_busy(self):
        try:
            with socket.create_connection(("127.0.0.1", 8000), timeout=0.2):
                return True
        except OSError:
            return False

    def safe_profile(self, base=None, *, enforce=False):
        base = base or self.root / "agent-csharp/RansomwareDefense.Agent"
        name = ENFORCE_PROFILE if enforce else OBSERVE_PROFILE
        try:
            main = json.loads((base / "appsettings.json").read_text(encoding="utf-8-sig"))
            profile = json.loads((base / f"appsettings.{name}.json").read_text(encoding="utf-8-sig"))
        except (OSError, ValueError) as exc:
            raise ValueError(f"A(z) {name} profil nem olvasható.") from exc
        response = profile.get("Response", {})
        silrad = profile.get("SilradModel", {})
        scope = profile.get("MonitoringScope", {})
        model = profile.get("Model", {})
        dry_run = not enforce
        if (main.get("Profile") != OBSERVE_PROFILE or main.get("DryRun") is not True
                or profile.get("Profile") != name or profile.get("DryRun") is not dry_run
                or response.get("DryRun") is not dry_run or response.get("AllowProcessTermination") is not False
                or response.get("AllowControlledTestTermination") is not enforce or response.get("EnableResponseEngine") is not True
                or silrad.get("DecisionMode") != ("MlEnforced" if enforce else "MlAdvisory")
                or silrad.get("Enabled") is not True or silrad.get("Aggregation", {}).get("EnforcementEnabled") is not False
                or scope.get("Mode") != "FullMachineLab" or scope.get("LabOnly") is not True
                or scope.get("RequireExplicitProfile") is not True
                or profile.get("Monitoring", {}).get("EnableSysmonEventMonitor") is not True
                or profile.get("Monitoring", {}).get("EnableFileActivityMonitor") is not False
                or model.get("InputRepresentation") != "silrad_process_events_v2" or model.get("Mode") != "REST"
                or model.get("RestEndpoint") != "http://127.0.0.1:8000/predict-process-events"):
            raise ValueError(f"A(z) {name} profil beállításai eltérnek a kért üzemmódtól.")

    def _agent_model(self, enforce):
        status = self.api_status()
        if not status.get("healthy") or status.get("representation") != "silrad_process_events_v2":
            raise ValueError("Előbb indítsd el a v2 modellt betöltő API-t.")
        if not enforce:
            return ["observe"]
        if status.get("model_id", DEFAULT_MODEL) != DEFAULT_MODEL:
            raise ValueError("A két új modell csak megfigyelő módban használható.")
        if os.name != "nt" or not status.get("owned"):
            raise ValueError("A folyamatleállításhoz Windows és a vezérlőből indított API szükséges.")
        try:
            path = self.root / "ml-python/models/silrad_process_events_metadata.json"
            metadata = json.loads(path.read_text(encoding="utf-8"))
            checksum = metadata["model_sha256"]
            threshold = metadata["calibration"]["block_threshold"]
            if (metadata["representation"] != status["representation"] or not re.fullmatch("[a-f0-9]{64}", checksum)
                    or checksum != status.get("model_hash") or type(threshold) not in (float, int)
                    or not 0 < threshold <= 1 or threshold != status.get("block_threshold")):
                raise ValueError
        except (OSError, KeyError, TypeError, ValueError) as exc:
            raise ValueError("A modell vagy a blokkolási küszöb nem igazolható. Ellenőrizd a helyi modellt és az API-t.") from exc
        return ["enforce", checksum, str(threshold)]

    def agent_state(self):
        with self.lock:
            agent = self.owned_service("agent")
            if not agent:
                return None
            result = self.public(agent)
            session = agent.get("_session")
            if not session or not agent["pid"] or agent["status"] != "running":
                return result
            path = self.directory / f"{session}.status"
            try:
                with path.open("rb") as stream:
                    raw = stream.read(MAX_AGENT_STATUS_BYTES + 1)
                if len(raw) > MAX_AGENT_STATUS_BYTES:
                    raise ValueError
                data = json.loads(raw)
                expected = ENFORCE_PROFILE if agent["enforce"] else OBSERVE_PROFILE
                if (not isinstance(data, dict) or data.get("session") != session or data.get("pid") != agent["pid"]
                        or type(data.get("updated")) is not int
                        or data.get("profile") != expected or not -1000 <= time.time()*1000 - data["updated"] <= 6000
                        or any(type(data.get(k)) is not int or data[k] < 0 for k in
                               ("received", "scored", "warnings", "blocks", "terminated", "unavailable", "unconfirmed"))
                        or any(type(data.get(k)) is not bool for k in ("sysmon", "processing_error", "model_error"))):
                    raise ValueError
                result["live"] = data
            except (OSError, KeyError, ValueError, TypeError):
                result["status_missing"] = time.time() - agent["_launched"] > 6
            return result

    def start_api(self, model_id=DEFAULT_MODEL):
        with self.lock:
            if not all(p.is_file() for p in model_files(self.root, model_id)):
                raise ValueError("A modell vagy az adatlap hiányzik. Indítsd el a tanítást a Műveletek alatt.")
            if self.busy():
                raise ValueError("Várd meg az aktuális művelet végét.")
            if self.port_busy():
                raise ValueError("A 8000-es port már foglalt. A meglévő szolgáltatás állapota a kezdőlapon látható.")
            return self.launch("api", "Modell API", [self.python, "ml-python/run_inference_api.py"], kind="service", service="api",
                env={"RANSOMWARE_DEFENSE_API_HOST": "127.0.0.1", "RANSOMWARE_DEFENSE_API_PORT": "8000", MODEL_ENV: model_id})

    def start_agent(self, *, enforce=False, confirm_enforcement=False):
        with self.lock:
            if type(enforce) is not bool or enforce is not confirm_enforcement:
                raise ValueError("A folyamatleállításhoz külön megerősítés szükséges.")
            self.safe_profile(enforce=enforce)
            if self.owned_service("agent"):
                raise ValueError("Az agent már fut.")
            mode = self._agent_model(enforce)
            api = self.owned_service("api") if enforce else None
            if enforce and (not api or api["status"] != "running" or api["_process"].poll() is not None):
                raise ValueError("A leállításhoz a vezérlő saját, futó API-ja szükséges.")
            dotnet = shutil.which("dotnet")
            if not dotnet:
                raise ValueError("A .NET SDK nem található ezen a gépen.")
            def after(_):
                self.safe_profile(enforce=enforce)
                project = self.root / "agent-csharp/RansomwareDefense.Agent/bin/Debug"
                assembly = project / "net8.0/RansomwareDefense.Agent.dll"
                if not assembly.is_file():
                    raise ValueError("A lefordított agent nem található.")
                self.safe_profile(assembly.parent, enforce=enforce)
                if self._agent_model(enforce) != mode or (enforce and (self.owned_service("api") is not api
                        or api["status"] != "running" or api["_process"].poll() is not None)):
                    raise ValueError("A fordítás közben megváltozott a modell vagy az API. Indítsd újra az agentet.")
                session = uuid.uuid4().hex
                def cleanup(_):
                    for extension in (".status", ".status.tmp"):
                        (self.directory / (session + extension)).unlink(missing_ok=True)
                job = self.launch("agent", "Agent folyamatleállítással" if enforce else "Megfigyelő agent",
                    [dotnet, str(assembly), "--controller-session", session, *mode],
                    kind="service", service="agent", finish=cleanup)
                self.records[job["id"]].update(_session=session, _launched=time.time(), enforce=enforce,
                                               _api_job=api["id"] if api else None)
            build = self.launch("build_agent", "Agent fordítása és indítása",
                [dotnet, "build", "agent-csharp/RansomwareDefense.Agent/RansomwareDefense.Agent.csproj", "--disable-build-servers"], after=after)
            self.records[build["id"]]["enforce"] = enforce
            return self.public(self.records[build["id"]])

    def action(self, action, source=None):
        with self.lock:
            if self.busy():
                raise ValueError("Már fut egy művelet. Várd meg a végét vagy állítsd le.")
            metadata = next((item for item in ACTIONS if item["id"] == action), None)
            if not metadata:
                raise ValueError("Ismeretlen művelet.")
            python, ps = self.python, self.powershell
            if action in ("train_v2", "train_variants") and (self.port_busy() or self.owned_service("api") or self.owned_service("agent")):
                raise ValueError("Újratanítás előtt állítsd le az agentet és az API-t.")
            if action in {"agent_tests", "agent_tests_full"} and not shutil.which("dotnet"):
                raise ValueError("A .NET SDK nem található.")
            replay_export = action in {"export_dashboard", "export_thesis"} and source is not None and source.name.endswith(("_silrad_replay", "_model_comparison"))
            if action in {"agent_tests_full", "export_dashboard", "export_thesis"} and not replay_export and (not ps or Path(ps).stem.lower() != "pwsh"):
                raise ValueError("Ehhez a művelethez PowerShell 7 (pwsh) szükséges.")
            if action == "sysmon_check" and not ps:
                raise ValueError("A PowerShell nem található.")
            agent_tests = ["dotnet", "test", "agent-csharp/RansomwareDefense.Agent.Tests/RansomwareDefense.Agent.Tests.csproj",
                           "--disable-build-servers", "-m:1"]
            commands = {
                "python_tests": [python, "-m", "unittest", "discover", "-s", "ml-python/src", "-p", "test_*.py", "-v"],
                "agent_tests_full": agent_tests,
                "agent_tests": [*agent_tests, "--no-restore", "--filter",
                    "FullyQualifiedName~ControllerSessionTests|FullyQualifiedName~SysmonEventFilterTests|FullyQualifiedName~ProcessEventModelTests|FullyQualifiedName~AlertServiceTests|FullyQualifiedName~UserAlertServiceTests|FullyQualifiedName~ConfigurationTests|FullyQualifiedName~HealthCheckServiceTests|FullyQualifiedName~PipelineReliabilityTests|FullyQualifiedName~JsonEventLoggerTests|FullyQualifiedName~FileActivityMonitorTests|FullyQualifiedName~DetectionReportServiceTests"],
                "sysmon_check": [ps or "", "-NoProfile", "-File", "scripts/check_sysmon_silrad_readiness.ps1"],
                "train_v2": [python, "-u", "ml-python/src/train_process_sequence_model.py"],
                "train_variants": [python, "-u", "ml-python/src/train_process_variants.py"],
                "export_dashboard": [ps or "", "-NoProfile", "-File", "scripts/export_dashboard.ps1"],
                "export_thesis": [ps or "", "-NoProfile", "-File", "scripts/export_thesis_package.ps1"],
            }
            if action in {"export_dashboard", "export_thesis"}:
                if source is None or not source.resolve().is_relative_to(self.root / "logs"):
                    raise ValueError("Az exporthoz válassz mérési forrást a Riportok nézetben.")
                destination = self.root / "logs/controller/exports" / (datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S_") + uuid.uuid4().hex[:8])
                destination.mkdir(parents=True)
                if replay_export:
                    command = [python, "-u", "ml-python/src/silrad_replay_report.py", str(source), str(destination)]
                    if action == "export_dashboard":
                        command.append("--dashboard-only")
                    return self.launch(action, metadata["title"], command)
                commands[action] += ["-InputDirectory", str(source), "-OutputFile" if action == "export_dashboard" else "-OutputDirectory",
                    str(destination / "dashboard.html") if action == "export_dashboard" else str(destination)]
            if action == "compare_generalization":
                destination = "artifacts/controller_runs/" + datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S_") + uuid.uuid4().hex[:8]
                commands[action] = [python, "-u", "ml-python/src/improve_process_event_model.py", "--output-dir", destination]
            if action == "verify_study":
                candidates = [p for p in (self.root / "artifacts").rglob("report.json")
                    if p.resolve().is_relative_to(self.root / "artifacts")
                    and (p.parent / "selected.joblib").is_file()
                    and (p.parent / "selected.joblib").resolve().is_relative_to(self.root / "artifacts")]
                candidates.sort(key=lambda p: p.stat().st_mtime, reverse=True)
                selected = next((p for p in candidates if "promotion_gate_passed" in p.read_text(encoding="utf-8")), None)
                if not selected:
                    raise ValueError("Nincs befejezett mérés és hozzá tartozó helyi modellfájl.")
                commands[action] = [python, "-u", "ml-python/src/verify_process_event_study.py", "--run-dir", str(selected.parent)]
            if action in ("train_v2", "train_variants"):
                after, rollback = self.model_backup(variants=action == "train_variants")
                return self.launch(action, metadata["title"], commands[action], after=after, rollback=rollback)
            return self.launch(action, metadata["title"], commands[action])

    def model_backup(self, *, variants=False):
        backup = self.root / "artifacts/controller_model_backups" / uuid.uuid4().hex
        backup.mkdir(parents=True)
        keys = ("extra_trees", "hist_gradient") if variants else (DEFAULT_MODEL,)
        paths = [p.relative_to(self.root).as_posix() for key in keys for p in model_files(self.root, key)]
        if not variants:
            paths.append("ml-python/reports/silrad_process_events_optimized_metrics.json")
        previous = {}
        for relative in paths:
            path = self.root / relative
            previous[relative] = path.read_bytes() if path.exists() else None
            if previous[relative] is not None:
                (backup / path.name).write_bytes(previous[relative])

        def validate(row):
            from process_event_inference import ProcessEventModelState
            from process_event_sequence import REPRESENTATION
            model = ProcessEventModelState(REPRESENTATION)
            for key in keys:
                model.load_selected(self.root, key)
                if not model.model_loaded:
                    raise ValueError(f"Az új modell ellenőrzése sikertelen: {model.load_error}")
            row["model_backup"] = backup.relative_to(self.root).as_posix()

        def restore(row):
            for relative, content in previous.items():
                path = (self.root / relative).resolve()
                if not path.is_relative_to(self.root):
                    raise ValueError("A modell útvonala a projekten kívülre mutat.")
                if content is None:
                    path.unlink(missing_ok=True)
                else:
                    path.parent.mkdir(parents=True, exist_ok=True)
                    temporary = path.with_suffix(path.suffix + ".controller-restore")
                    temporary.write_bytes(content)
                    temporary.replace(path)
            row["model_backup"] = backup.relative_to(self.root).as_posix()
            row["model_restored"] = True

        return validate, restore
