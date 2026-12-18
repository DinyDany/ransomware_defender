"""Typed measurement plans for isolated live measurements and SILRAD replay.

Only the separate cluster experiment fits temporary models. Simulator
observations and the active agent configuration remain isolated.
"""
from __future__ import annotations

from contextlib import contextmanager, ExitStack
from datetime import datetime, timezone
import copy
import csv
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time
from typing import Literal
import urllib.request
import uuid

from controller_progress import progress_path, write_progress

from pydantic import BaseModel, ConfigDict, Field, model_validator
from process_model_registry import DEFAULT_MODEL, MODEL_ENV, MODELS, model_files, model_options

COMPARISON_MODES = ("model_comparison", "cluster_model_comparison")
SILRAD_MODES = ("silrad_replay", *COMPARISON_MODES)
CLUSTER_INPUTS = {"source": "SILRAD-dataset-SILRAD-1.0/fasttext-all-nofamily.csv",
                  "study": "config/silrad_sequence_study_v3.json"}

PROFILE_NAMES = ("DemoSafe", "QuietMonitoring", "Research", "ControlledTerminationDemo",
                 "ControlledEncryptionDemo", "IsolatedLabObserveOnly", "IsolatedLabEnforced",
                 "SilradProcessEvents", "SilradProcessEventsEnforced")
OBSERVE = ("DemoSafe", "QuietMonitoring", "Research", "IsolatedLabObserveOnly", "SilradProcessEvents")
MODES = [
    {"id": "safe_suite", "title": "Biztonságos tesztcsomag", "profiles": OBSERVE,
     "flags": ["RunSafeTests"], "fields": ["repetitions"]},
    {"id": "silrad_replay", "title": "SILRAD esemény-visszajátszás", "profiles": ("SilradProcessEvents",),
     "flags": [], "fields": ["replay_group"]},
    {"id": "model_comparison", "title": "SILRAD modellek összehasonlítása", "profiles": ("SilradProcessEvents",),
     "flags": [], "fields": []},
    {"id": "cluster_model_comparison", "title": "SILRAD modellek – sorozatklaszteres összehasonlítás",
     "profiles": ("SilradProcessEvents",), "flags": [], "fields": []},
    {"id": "holdout_collection", "title": "Holdout-adatok gyűjtése", "profiles": ("DemoSafe",),
     "flags": ["RunHoldoutCollection"], "fields": ["repetitions"]},
    {"id": "holdout_evaluation", "title": "Mentett holdout értékelése", "profiles": ("DemoSafe",),
     "flags": ["RunHoldoutEvaluation"], "fields": ["holdout_source"]},
    {"id": "holdout_full", "title": "Holdout gyűjtése és értékelése", "profiles": ("DemoSafe",),
     "flags": ["RunHoldoutCollection", "RunHoldoutEvaluation"], "fields": ["repetitions"]},
    {"id": "controlled_termination", "title": "Tesztfolyamat leállítása", "profiles": ("ControlledTerminationDemo",),
     "flags": ["RunControlledTerminationDemo"], "fields": []},
    {"id": "encryption_prevention", "title": "Kontrollált titkosítás megállítása", "profiles": ("ControlledEncryptionDemo",),
     "flags": ["RunControlledEncryptionPrevention"], "fields": ["worker_delay_ms"]},
    {"id": "advanced_simulation", "title": "Haladó szimuláció",
     "profiles": ("ControlledEncryptionDemo", "IsolatedLabObserveOnly", "IsolatedLabEnforced",
                  "SilradProcessEvents", "SilradProcessEventsEnforced"),
     "flags": ["RunAdvancedRansomwareLikeSimulation"], "fields": ["worker_delay_ms", "file_count"]},
    {"id": "observation", "title": "Időzített megfigyelés", "profiles": PROFILE_NAMES,
     "flags": [], "fields": ["observation_seconds"]},
]
FLAGS = ("RunSafeTests", "RunHoldoutCollection", "RunHoldoutEvaluation", "RunControlledTerminationDemo",
         "RunControlledEncryptionPrevention", "RunAdvancedRansomwareLikeSimulation")


class MeasurementRequest(BaseModel):
    model_config = ConfigDict(extra="forbid", strict=True)
    mode: Literal["safe_suite", "silrad_replay", "model_comparison", "cluster_model_comparison",
                  "holdout_collection", "holdout_evaluation", "holdout_full",
                  "controlled_termination", "encryption_prevention", "advanced_simulation", "observation"]
    profile: Literal["DemoSafe", "QuietMonitoring", "Research", "ControlledTerminationDemo",
                     "ControlledEncryptionDemo", "IsolatedLabObserveOnly", "IsolatedLabEnforced",
                     "SilradProcessEvents", "SilradProcessEventsEnforced"]
    name: str = Field(default="", max_length=100, pattern=r"^[^\r\n\x00]*$")
    repetitions: int = Field(default=1, ge=1, le=20)
    worker_delay_ms: int = Field(default=50, ge=0, le=1000)
    file_count: int = Field(default=100, ge=10, le=1000)
    observation_seconds: int = Field(default=60, ge=1, le=3600)
    agent_timeout_seconds: int = Field(default=120, ge=10, le=300)
    sysmon_check: bool = True
    export_package: bool = True
    holdout_source: str | None = Field(default=None, pattern=r"^[a-f0-9]{24}$")
    confirm_enforcement: bool = False
    replay_group: str | None = Field(default=None, pattern=r"^T[0-9]{3,6}$")
    model_id: str = DEFAULT_MODEL

    @model_validator(mode="after")
    def compatible(self):
        mode = next(m for m in MODES if m["id"] == self.mode)
        if self.profile not in mode["profiles"]:
            raise ValueError("A kiválasztott profil nem használható ehhez a mérési módhoz.")
        if self.mode == "holdout_evaluation" and not self.holdout_source:
            raise ValueError("Válassz korábbi holdout-mérést.")
        if self.mode != "holdout_evaluation" and self.holdout_source:
            raise ValueError("Mentett holdout csak a holdout-értékeléshez választható.")
        if self.model_id not in MODELS or (self.model_id != DEFAULT_MODEL and
                (self.profile != "SilradProcessEvents" or self.mode in COMPARISON_MODES)):
            raise ValueError("Az új modellek egyenként csak a SilradProcessEvents megfigyelőprofillal választhatók.")
        if self.mode in SILRAD_MODES or self.mode == "holdout_evaluation":
            if self.confirm_enforcement or self.repetitions != 1:
                raise ValueError("Az offline értékelés egyszer, kizárólag beavatkozás nélkül fut.")
            self.sysmon_check = False
            self.export_package = True
        if self.mode != "silrad_replay" and self.replay_group is not None:
            raise ValueError("Tesztcsoport csak a SILRAD visszajátszásához választható.")
        return self


def read_json(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def write_json(path, value):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(path)


def merge(base, overlay):
    result = copy.deepcopy(base)
    for key, value in overlay.items():
        result[key] = merge(result.get(key, {}), value) if isinstance(value, dict) else copy.deepcopy(value)
    return result


def profile_config(root, profile):
    if profile not in PROFILE_NAMES:
        raise ValueError("Ismeretlen mérési profil.")
    base = Path(root) / "agent-csharp/RansomwareDefense.Agent"
    result = merge(read_json(base / "appsettings.json"), read_json(base / f"appsettings.{profile}.json"))
    result["Profile"] = profile
    # Legacy profiles must never inherit the currently active v2 input contract.
    if not profile.startswith("SilradProcessEvents"):
        result["Model"]["InputRepresentation"] = "legacy_event_features"
        result["Model"]["RestEndpoint"] = "http://127.0.0.1:8000/predict"
    paths = {"JsonLogPath": "events.jsonl", "CsvFeaturePath": "features.csv",
             "DetectionReportPath": "detection_report.json", "TestEvaluationReportPath": "test_evaluation_report.json",
             "AlertsLogPath": "alerts.jsonl", "AlertReportPath": "alert_report.json",
             "LoggerDiagnosticsPath": "logger_diagnostics.json", "ResponseActionsLogPath": "response_actions.jsonl",
             "ResponseReportPath": "response_report.json", "HealthStatusPath": "health_status.json",
             "FileActivityModelComparisonReportPath": "file_activity_model_comparison_report.json",
             "SilradMlDecisionReportPath": "silrad_ml_decision_report.json", "SysmonEventCoverageReportPath": "sysmon_event_coverage_report.json",
             "ScenarioContextPath": "current_scenario_context.json", "ControlledWorkerStatePath": "controlled_worker_state.json",
             "ControlledEncryptionWorkerStatePath": "controlled_encryption_worker_state.json"}
    result.update({key: "logs\\" + filename for key, filename in paths.items()})
    result["TrainingData"] = {"Mode": "Disabled", "TrainingCsvPath": "logs\\training\\file_activity_training_windows.csv",
                              "HoldoutCsvPath": "logs\\holdout\\file_activity_holdout.csv"}
    return result


def catalog(root):
    root = Path(root)
    profiles = []
    for name in PROFILE_NAMES:
        try:
            config = profile_config(root, name)
            representation = config["Model"].get("InputRepresentation", "legacy_event_features")
            profiles.append({"id": name, "dry_run": config.get("DryRun") is True,
                             "representation": representation, "scope": config.get("MonitoringScope", {}).get("Mode"), "available": True})
        except (OSError, ValueError, KeyError) as exc:
            profiles.append({"id": name, "available": False, "error": f"Hibás vagy hiányzó profil: {exc}"})
    holdout_models = all((root / "ml-python/models" / name).is_file() for name in
                         ("file_activity_window_model.joblib", "file_activity_window_preprocessor.joblib", "file_activity_window_feature_columns.json"))
    modes = [dict(mode, available=holdout_models or "RunHoldoutEvaluation" not in mode["flags"],
                  error="" if holdout_models or "RunHoldoutEvaluation" not in mode["flags"] else "A korábbi File Activity modellfájljai hiányoznak.") for mode in MODES]
    if not all((root / path).is_file() for path in ("ml-python/models/silrad_process_events.joblib",
            "ml-python/models/silrad_process_events_metadata.json", "SILRAD-dataset-SILRAD-1.0/fasttext-all-nofamily.csv")):
        next(m for m in modes if m["id"] == "silrad_replay").update(
            available=False, error="A visszajátszáshoz szükséges SILRAD-adatfájl, v2 modell vagy modelladatlap hiányzik.")
    models = model_options(root)
    if not all((root / path).is_file() for path in CLUSTER_INPUTS.values()):
        next(m for m in modes if m["id"] == "cluster_model_comparison").update(
            available=False, error="A sorozatklaszteres méréshez hiányzik a SILRAD-adatfájl vagy a kísérleti terv.")
    if not all(m["available"] for m in models) or not next(m for m in modes if m["id"] == "silrad_replay")["available"]:
        next(m for m in modes if m["id"] == "model_comparison").update(
            available=False, error="Az összehasonlításhoz a SILRAD-adatok és mindhárom modell szükséges. A tanítás a Műveletek alatt indítható.")
    return {"profiles": profiles, "modes": modes, "models": models, "target_directory": "mérésenként külön tesztkönyvtár"}


def make_plan(root, request, holdout_source=None):
    root = Path(root).resolve()
    mode = next(m for m in MODES if m["id"] == request.mode)
    config = profile_config(root, request.profile)
    if config.get("DryRun") is not True and not request.confirm_enforcement:
        raise ValueError("A kiválasztott profil folyamatot állíthat le. Erősítsd meg ezt az indításkor.")
    selected = next(m for m in catalog(root)["modes"] if m["id"] == request.mode)
    if not selected["available"]:
        raise ValueError(selected["error"])
    if (request.mode in SILRAD_MODES or request.model_id != DEFAULT_MODEL) and (config.get("DryRun") is not True
            or config["Model"].get("InputRepresentation") != "silrad_process_events_v2"):
        raise ValueError("A visszajátszás csak a v2 modell DryRun profiljával használható.")
    holdout_hash = None
    if request.mode == "holdout_evaluation":
        source = Path(holdout_source).resolve() if holdout_source else None
        if not source or not source.is_relative_to(root / "logs") or not (source / "holdout/file_activity_holdout.csv").is_file():
            raise ValueError("A kiválasztott mérésben nincs holdout CSV.")
        holdout_hash = hashlib.sha256(validated_holdout(source)).hexdigest()
    identifier = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S_") + uuid.uuid4().hex[:8]
    model_path = (model_files(root, request.model_id)[0] if request.profile.startswith("SilradProcessEvents")
                  else root / "ml-python/models/silrad_random_forest.joblib")
    if request.mode == "holdout_evaluation":
        model_path = root / "ml-python/models/file_activity_window_model.joblib"
    if request.model_id != DEFAULT_MODEL and not all(p.is_file() for p in model_files(root, request.model_id)):
        raise ValueError("A kiválasztott modell hiányzik. Indítsd el a tanítást a Műveletek alatt.")
    model_hash = None
    hashes = None
    inputs = None
    if request.mode == "model_comparison":
        hashes = {key: hashlib.sha256(model_files(root, key)[0].read_bytes()).hexdigest() for key in MODELS}
    elif request.mode == "cluster_model_comparison":
        inputs = {key: hashlib.sha256((root / path).read_bytes()).hexdigest() for key, path in CLUSTER_INPUTS.items()}
    elif model_path.is_file():
        model_hash = hashlib.sha256(model_path.read_bytes()).hexdigest()
    return {"id": identifier, "request": request.model_dump(), "title": mode["title"], "model_sha256": model_hash,
            "holdout_sha256": holdout_hash, "model_hashes": hashes, "input_hashes": inputs,
            "representation": ("file_activity_window" if request.mode == "holdout_evaluation"
                               else config["Model"].get("InputRepresentation", "legacy_event_features")),
            "runtime": f"artifacts/controller_measurements/{identifier}",
            "holdout_source": str(Path(holdout_source).resolve()) if holdout_source else None}


def validated_holdout(source):
    source = Path(source)
    metadata = read_json(source / "run_metadata.json")
    try:
        start = datetime.fromisoformat(metadata["started_at"].replace("Z", "+00:00"))
        finish = datetime.fromisoformat(metadata["finished_at"].replace("Z", "+00:00"))
        scenario_ids = set(metadata["scenario_run_ids"])
        if metadata["status"] != "completed" or not scenario_ids or not start.tzinfo or not finish.tzinfo:
            raise ValueError()
        path = source / "holdout/file_activity_holdout.csv"
        if not path.resolve().is_relative_to(source.resolve()) or path.stat().st_size > 100_000_000:
            raise ValueError()
        raw = path.read_bytes()
        summary_path = path.with_name("holdout_collection_summary.json")
        summary = read_json(summary_path) if summary_path.is_file() else {}
        if (summary.get("measurement_id") and summary["measurement_id"] != metadata["measurement_id"]
                or summary.get("holdout_sha256") and hashlib.sha256(raw).hexdigest() != summary["holdout_sha256"]):
            raise ValueError()
        count = 0
        for row in csv.DictReader(io.StringIO(raw.decode("utf-8-sig"))):
            timestamp = datetime.fromisoformat(row["timestamp"].replace("Z", "+00:00"))
            if row["run_id"] not in scenario_ids or not timestamp.tzinfo or not start <= timestamp <= finish:
                raise ValueError()
            count += 1
        if not count or (summary.get("holdout_sha256") and count != summary.get("rows_after")):
            raise ValueError()
        return raw
    except (KeyError, TypeError, ValueError):
        raise ValueError("A holdout CSV nem köthető a kiválasztott befejezett méréshez: ellenőrizd a forgatókönyv-azonosítókat és időbélyegeket.") from None


def prepare_runtime(root, plan):
    root = Path(root).resolve()
    runtime = (root / plan["runtime"]).resolve()
    if not runtime.is_relative_to(root / "artifacts/controller_measurements") or runtime.exists():
        raise ValueError("A mérési munkakönyvtár nem új vagy a projekten kívülre mutat.")
    runtime.mkdir(parents=True)
    if plan["request"]["mode"] in COMPARISON_MODES:
        write_json(runtime / "measurement_request.json", plan)
        return runtime
    if plan["request"]["mode"] == "silrad_replay":
        shutil.copytree(root / "agent-csharp/RansomwareDefense.Agent", runtime / "agent-csharp/RansomwareDefense.Agent",
                        ignore=shutil.ignore_patterns("bin", "obj", "artifacts"))
        shutil.copytree(root / "config", runtime / "config")
        write_json(runtime / "measurement_request.json", plan)
        return runtime
    (runtime / "scripts").mkdir()
    for path in (root / "scripts").glob("*.ps1"):
        shutil.copyfile(path, runtime / "scripts" / path.name)
    (runtime / "logs").mkdir()
    if plan["request"]["mode"] in {"holdout_evaluation", "holdout_full"}:
        prepare_holdout(root, runtime, plan)
    if plan["request"]["mode"] == "holdout_evaluation":
        models = runtime / "ml-python/models"
        models.mkdir(parents=True)
        for path in (root / "ml-python/models").glob("file_activity_*"):
            if path.is_file():
                shutil.copyfile(path, models / path.name)
        write_json(runtime / "measurement_request.json", plan)
        return runtime
    test_directory = runtime / "test-files"
    try:
        test_directory.mkdir()
    except OSError as exc:
        raise ValueError(f"A mérési tesztkönyvtár nem hozható létre: {test_directory}") from exc
    ignore = shutil.ignore_patterns("bin", "obj", "__pycache__", ".venv", "*.pyc")
    for relative in ("agent-csharp/RansomwareDefense.Agent", "simulator/RansomwareDefense.SafeSimulator",
                     "simulator/RansomwareDefense.SafeWorker", "config", "ml-python/src", "ml-python/models"):
        shutil.copytree(root / relative, runtime / relative, ignore=ignore)
    config = profile_config(root, plan["request"]["profile"])
    config["TargetDirectory"] = str(test_directory)
    config["WatchDirectories"] = [str(test_directory)]
    if config["MonitoringScope"]["Mode"] == "ProtectedPaths":
        config["MonitoringScope"]["ProtectedPaths"] = [str(test_directory)]
    config["MeasurementStopRequestPath"] = "logs/measurement_stop.request"
    config["MeasurementDrainTimeoutSeconds"] = 120
    if plan["request"]["mode"] in {"holdout_collection", "holdout_full"}:
        config["TrainingData"]["Mode"] = "Holdout"
    settings = runtime / "agent-csharp/RansomwareDefense.Agent"
    write_json(settings / "appsettings.json", config)
    # The profile is loaded after appsettings.json by the .NET host. Write the
    # same normalized configuration to both files to keep paths isolated.
    write_json(settings / f"appsettings.{config['Profile']}.json", config)
    write_json(runtime / "measurement_request.json", plan)
    return runtime


def prepare_holdout(root, runtime, plan):
    # This reference is used only for the run-ID overlap check. It is never a training input.
    reference = root / "logs/training/file_activity_training_windows.csv"
    if reference.is_file() and reference.resolve().is_relative_to(root / "logs/training"):
        target = runtime / "logs/training" / reference.name
        target.parent.mkdir()
        with reference.open(encoding="utf-8-sig", newline="") as src, target.open("w", encoding="utf-8", newline="") as dst:
            writer = csv.writer(dst)
            writer.writerow(["run_id"])
            writer.writerows([row["run_id"]] for row in csv.DictReader(src) if row.get("run_id"))
    if plan["holdout_source"]:
        raw = validated_holdout(plan["holdout_source"])
        if hashlib.sha256(raw).hexdigest() != plan["holdout_sha256"]:
            raise ValueError("A kiválasztott holdout az indítás óta megváltozott.")
        (runtime / "logs/holdout").mkdir()
        (runtime / "logs/holdout/file_activity_holdout.csv").write_bytes(raw)


def run_saved_holdout(root, runtime, plan):
    from evaluate_file_activity_holdout import evaluate_holdout

    start = datetime.now(timezone.utc)
    logs = runtime / "logs"
    models = runtime / "ml-python/models"
    model = models / "file_activity_window_model.joblib"
    if hashlib.sha256(model.read_bytes()).hexdigest() != plan["model_sha256"]:
        raise ValueError("A File Activity modell az indítás óta megváltozott.")
    write_progress(root, plan["id"], "measurement", "Mentett ablakok értékelése a File Activity modellel")
    path = logs / "file_activity_model_holdout_report.json"
    report = evaluate_holdout(logs / "holdout/file_activity_holdout.csv",
                              training_csv=logs / "training/file_activity_training_windows.csv",
                              model_path=model, preprocessor_path=models / "file_activity_window_preprocessor.joblib",
                              feature_columns_path=models / "file_activity_window_feature_columns.json",
                              metadata_path=models / "file_activity_model_metadata.json", output_path=path)
    identity = dict(measurement_id=plan["id"] + "_holdout_evaluation", active_profile="DemoSafe",
                    holdout_sha256=plan["holdout_sha256"], model_sha256=plan["model_sha256"],
                    holdout_source=Path(plan["holdout_source"]).name)
    write_json(path, {**report, **identity})
    end = datetime.now(timezone.utc)
    write_json(logs / "run_metadata.json", dict(**identity,
               measurement_name=plan["request"]["name"].strip() or plan["title"], measurement_type=plan["title"],
               mode="holdout_evaluation", status="completed", dry_run=True, data_quality="complete",
               scenario_run_ids=[], scenario_run_count=0, run_holdout_evaluation=True, run_holdout_collection=False,
               started_at=start.isoformat(), created_at=start.isoformat(), finished_at=end.isoformat(),
               duration_seconds=(end - start).total_seconds()))
    write_progress(root, plan["id"], "export", "Holdout-eredmények mentése")
    script = "export_thesis_package.ps1"
    subprocess.run(["pwsh", "-NoProfile", "-File", str(runtime / "scripts" / script),
                    "-InputDirectory", str(logs), "-Quiet"], cwd=runtime, check=True)


def runner_parameters(plan):
    request = plan["request"]
    if request["mode"] in SILRAD_MODES or request["mode"] == "holdout_evaluation":
        raise ValueError("Az offline értékelés nem használja az élő mérésfuttatót.")
    mode = next(m for m in MODES if m["id"] == request["mode"])
    values = {flag: flag in mode["flags"] for flag in FLAGS}
    values.update(MeasurementName=(request["name"].strip() or mode["title"]) + " " + plan["id"][-8:],
                  MeasurementType=mode["title"], Profile=request["profile"], Repetitions=request["repetitions"],
                  RunSysmonReadinessCheck=request["sysmon_check"],
                  ControlledEncryptionWorkerDelayMs=request["worker_delay_ms"], AdvancedSimulationWorkerDelayMs=request["worker_delay_ms"],
                  AdvancedSimulationFileCount=request["file_count"],
                  ObservationSeconds=request["observation_seconds"] if request["mode"] == "observation" else 0,
                  StartAgent=True, StartPythonApi=False, AgentReadyTimeoutSeconds=request["agent_timeout_seconds"],
                  RequireNewAgent=True, OpenDashboard=False, ExportRootReports=False, ExportDashboard=True,
                  ExportThesisPackage=request["export_package"], CreateSeparateThesisExport=False, CleanLogs=False)
    return values


@contextmanager
def measurement_lock(root):
    path = Path(root) / "logs/controller/measurement.lock"
    path.parent.mkdir(parents=True, exist_ok=True)
    stream = path.open("a+b")
    try:
        if os.fstat(stream.fileno()).st_size == 0:
            stream.write(b"0"); stream.flush()
        stream.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        stream.close()
        raise ValueError("Ebből a projektből már fut egy másik mérés.")
    try:
        yield
    finally:
        stream.close()


def api_health(representation):
    try:
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        with opener.open("http://127.0.0.1:8000/health?representation=" + representation, timeout=1) as response:
            result = json.loads(response.read(200_000))
        if representation.startswith("silrad_process_events_") and result.get("input_representation") != representation:
            return None
        return result if result.get("model_loaded") else None
    except Exception:
        return None


def execute_plan(root, plan):
    root = Path(root).resolve()
    runtime = None
    api = None
    try:
        with measurement_lock(root), ExitStack() as resources:
            write_progress(root, plan["id"], "prepare", "Mérési munkakönyvtár előkészítése")
            runtime = prepare_runtime(root, plan)
            if plan["request"]["mode"] == "holdout_evaluation":
                run_saved_holdout(root, runtime, plan)
                return
            if plan["request"]["mode"] in COMPARISON_MODES:
                from process_model_comparison import run_comparison
                run_comparison(root, runtime, plan)
                return
            environment = dict(os.environ, PATH=str(Path(sys.executable).parent) + os.pathsep + os.environ.get("PATH", ""),
                               PYTHONUTF8="1", PYTHONIOENCODING="utf-8", PYTHONUNBUFFERED="1",
                               DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER="1", MSBUILDDISABLENODEREUSE="1",
                               RANSOMWARE_DEFENSE_PROGRESS_PATH=str(progress_path(root, plan["id"])),
                               RANSOMWARE_DEFENSE_PROGRESS_ID=plan["id"])
            environment[MODEL_ENV] = plan["request"].get("model_id", DEFAULT_MODEL)
            write_progress(root, plan["id"], "prepare", "Modell API ellenőrzése és betöltése")
            if not api_health(plan["representation"]):
                import socket
                with socket.socket() as probe:
                    if probe.connect_ex(("127.0.0.1", 8000)) == 0:
                        raise ValueError("A 8000-es port foglalt, de a kiválasztott modell nem érhető el rajta.")
                api = subprocess.Popen([sys.executable, str(root / "ml-python/run_inference_api.py")], cwd=root,
                                       env=dict(environment, RANSOMWARE_DEFENSE_API_HOST="127.0.0.1", RANSOMWARE_DEFENSE_API_PORT="8000"))
                resources.callback(stop_owned_api, api)
                for _ in range(60):
                    if api.poll() is not None:
                        raise ValueError("A modell API nem indult el.")
                    if api_health(plan["representation"]):
                        break
                    time.sleep(.5)
                else:
                    raise ValueError("Az API nem töltötte be a méréshez szükséges modellt.")
            health = api_health(plan["representation"])
            if plan["representation"].startswith("silrad_process_events_") and (not health or health.get("model_sha256") != plan["model_sha256"]):
                raise ValueError("Az API más modellváltozatot töltött be. Indítsd újra az API-t a mérés előtt.")
            if plan["request"]["mode"] == "silrad_replay":
                from silrad_replay import run_replay
                run_replay(root, runtime, plan, environment)
                return
            write_json(runtime / "runner_parameters.json", runner_parameters(plan))
            command = [shutil.which("pwsh") or "pwsh", "-NoProfile", "-File", str(runtime / "scripts/run_controller_measurement.ps1"),
                       "-ParametersFile", str(runtime / "runner_parameters.json")]
            code = subprocess.call(command, cwd=runtime, env=environment)
            if code:
                metadata = read_json(runtime / "logs/run_metadata.json") if (runtime / "logs/run_metadata.json").is_file() else {}
                raise ValueError(metadata.get("error_message") or "A mérés nem fejeződött be. Az elkészült részadatok a mérési archívumban maradnak.")
            write_progress(root, plan["id"], "export", "Mérési eredmények mentése")
    except Exception as exc:
        write_json(root / "logs/controller/measurement_requests" / (plan["id"] + ".result.json"), {"error": str(exc)})
        raise


def stop_owned_api(api):
    if api.poll() is None:
        api.terminate()
        try:
            api.wait(timeout=10)
        except subprocess.TimeoutExpired:
            api.kill(); api.wait(timeout=5)


def publish_measurement(root, plan, row):
    """Called after the owned process tree has exited, including cancellation."""
    root = Path(root).resolve()
    runtime = (root / plan["runtime"]).resolve()
    if not runtime.is_relative_to(root / "artifacts/controller_measurements"):
        raise ValueError("Érvénytelen mérési munkakönyvtár.")
    sources = sorted((runtime / "logs/runs").glob("*/run_metadata.json"))
    source = sources[-1].parent if sources else runtime / "logs"
    metadata_path = source / "run_metadata.json"
    if metadata_path.is_file():
        metadata = read_json(metadata_path)
        identifier = metadata.get("measurement_id", "")
        if not identifier or any(c not in "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.-" for c in identifier):
            raise ValueError("Hibás mérésazonosító a futtató eredményében.")
        destination = root / "logs/runs" / identifier
        if destination.exists():
            raise ValueError("Az új mérés nem írhat felül korábbi archívumot.")
        saved = plan["request"]["mode"] == "holdout_evaluation"
        shutil.copytree(source, destination, ignore=shutil.ignore_patterns("training", "holdout") if saved else None)
        holdout = runtime / "logs/holdout"
        if holdout.is_dir() and not saved:
            shutil.copytree(holdout, destination / "holdout", dirs_exist_ok=True)
        if row["status"] != "succeeded":
            metadata.update(status="cancelled" if row["status"] == "cancelled" else "failed",
                            finished_at=datetime.now(timezone.utc).isoformat())
            write_json(destination / "run_metadata.json", metadata)
            # A pre-failure HTML must not keep showing a successful measurement.
            for name in ("dashboard.html", "measurement_summary.md", "thesis_measurement_summary.md", "export_manifest.json"):
                (destination / name).unlink(missing_ok=True)
        replay = plan["request"]["mode"] == "silrad_replay"
        comparison = plan["request"]["mode"] in COMPARISON_MODES
        clustered = plan["request"]["mode"] == "cluster_model_comparison"
        request = ({k: plan["request"][k] for k in ("mode", "profile", "name", "replay_group", "model_id") if k in plan["request"]}
                   if replay or comparison else dict(plan["request"]))
        if not plan["representation"].startswith("silrad_process_events_"):
            request.pop("model_id", None)
        if comparison:
            request.pop("model_id", None)
            request.pop("replay_group", None)
            if clustered:
                request["input_hashes"] = plan["input_hashes"]
            else:
                request["model_hashes"] = plan["model_hashes"]
        write_json(destination / "controller_measurement.json", {"measurement_id": identifier, "mode": plan["request"]["mode"],
                   "profile": plan["request"]["profile"], "representation": plan["representation"],
                   "request": request, "input_origin": ("silrad_sequence_clusters" if clustered else
                                                        "silrad_test_partition" if replay or comparison
                                                        else "saved_holdout" if saved else "safe_simulator_or_local_observation"),
                   "model_training_performed": clustered, "model_sha256": plan["model_sha256"],
                   "holdout_source": plan["holdout_source"], "holdout_sha256": plan["holdout_sha256"]})
        row["measurement_source"] = destination.relative_to(root).as_posix()
        row["measurement_data_quality"] = metadata.get("data_quality", "unknown")
        if replay and row["status"] == "succeeded":
            report = read_json(destination / "silrad_replay_report.json")
            row["replay"] = {key: report[key] for key in ("selected_group", "groups", "signal_matrix", "block_matrix")}
            if report["selected_group"]:
                row["replay"].update({key: report["results"][0][key] for key in ("first_signal", "first_block", "label")})
        if (destination / "dashboard.html").is_file():
            relative = (destination / "dashboard.html").relative_to(root).as_posix()
            row["dashboard_id"] = hashlib.sha256(relative.encode()).hexdigest()[:24]
    error_path = root / "logs/controller/measurement_requests" / (plan["id"] + ".result.json")
    if row["status"] == "failed" and error_path.is_file():
        row["error"] = read_json(error_path).get("error", row.get("error"))


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True)
    parser.add_argument("--plan", required=True)
    args = parser.parse_args()
    execute_plan(args.root, read_json(args.plan))
