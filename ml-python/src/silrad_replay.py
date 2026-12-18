"""Replay held-out SILRAD event codes through the C# agent's v2 scoring path."""
from __future__ import annotations

from collections import Counter
from datetime import datetime, timezone
import csv
import hashlib
import io
import json
import math
from pathlib import Path
import subprocess
import time

from compare_process_event_models import pooled_indices, windows
from controller_progress import write_progress
from features import DEFAULT_ALL_FILE
from process_event_features import read_processes, METADATA_PATH
from process_model_registry import DEFAULT_MODEL, model_files, MODELS
from process_event_inference import ProcessEventModelState
from process_event_sequence import REPRESENTATION, SCHEMA, SCHEMA_HASH


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def load_partitions(root, model_id=DEFAULT_MODEL):
    """Use exactly the pooled split used for training, never the published test file alone."""
    source = root / DEFAULT_ALL_FILE.parent.name / DEFAULT_ALL_FILE.name
    _, metadata_file = model_files(root, model_id)
    try:
        metadata = json.loads(metadata_file.read_text(encoding="utf-8-sig"))
        raw = source.read_bytes()
    except (OSError, ValueError) as exc:
        raise ValueError("A SILRAD-adatfájl vagy a modelladatlap nem olvasható.") from exc
    checksum = hashlib.sha256(raw).hexdigest()
    if (metadata.get("protocol") != "pooled" or metadata.get("representation") != REPRESENTATION
            or metadata.get("schema_hash") != SCHEMA_HASH or metadata.get("source_sha256") != checksum
            or metadata.get("test_sha256") != checksum or metadata.get("source_file") != source.name):
        raise ValueError("A SILRAD-adatok, a felosztás vagy az eseményséma eltér a v2 modell adataitól.")
    processes, _, _ = read_processes(io.BytesIO(raw))
    fit, cal, test = pooled_indices(processes)
    parts = {"fitting": fit, "calibration": cal, "test": test}
    counts = {name: dict(Counter(str(processes[i][1]) for i in indices)) for name, indices in parts.items()}
    if (counts != metadata.get("partition_group_counts")
            or len({p[0] for p in processes}) != len(processes)
            or sorted([*fit, *cal, *test]) != list(range(len(processes)))
            or sum(len(processes[i][2]) for i in test) != metadata.get("test_data_audit", {}).get("rows")):
        raise ValueError("A mentett v2 tesztfelosztás nem állítható elő egyértelműen.")
    groups = {f"T{n:03}": processes[i] for n, i in enumerate(test, 1)}
    return metadata, [processes[i] for i in fit], [processes[i] for i in cal], groups


def load_test_partition(root, model_id=DEFAULT_MODEL):
    metadata, _, _, groups = load_partitions(root, model_id)
    return metadata, groups


def replay_groups(root):
    _, groups = load_test_partition(root)
    return [{"id": key, "label": label, "events": len(codes)} for key, (_, label, codes) in groups.items()]


def select_groups(groups, key):
    if key is None:
        return groups
    if key not in groups:
        raise ValueError("A kiválasztott csoport nincs a v2 teszthalmazában.")
    return {key: groups[key]}


def agent_input(groups, model_hash):
    # Neither the original GUID/PID nor the ground truth is sent to the agent.
    return {"schema_hash": SCHEMA_HASH, "model_sha256": model_hash,
            "groups": [{"id": key, "events": codes} for key, (_, _, codes) in groups.items()]}


def run_agent(runtime, groups, model_hash, env, progress):
    project = runtime / "agent-csharp/RansomwareDefense.Agent"
    payload = runtime / "replay_input.json"
    payload.write_text(json.dumps(agent_input(groups, model_hash)), encoding="utf-8")
    progress("agent", "A visszajátszó agent fordítása")
    build = subprocess.run(["dotnet", "build", str(project / "RansomwareDefense.Agent.csproj"),
                            "--disable-build-servers", "--nologo"], cwd=runtime, env=env)
    if build.returncode:
        raise ValueError("A visszajátszó agent fordítása sikertelen. Ellenőrizd a .NET SDK-t és a mérés naplóját.")
    command = ["dotnet", str(project / "bin/Debug/net8.0/RansomwareDefense.Agent.dll"), "--silrad-replay", str(payload)]
    total = sum(len(range(SCHEMA["min_events"], len(codes)+1, SCHEMA["stride_events"])) for _, _, codes in groups.values())
    progress("measurement", "SILRAD-események visszajátszása", current=0, total=total, unit="ablak")
    decisions = []
    updated = 0
    with subprocess.Popen(command, cwd=runtime, env=env, stdout=subprocess.PIPE, text=True, encoding="utf-8") as process:
        try:
            for line in process.stdout:
                row = json.loads(line)
                decisions.append(row)
                if time.monotonic() - updated > .5 or len(decisions) == total:
                    progress("measurement", f"{row['id']} csoport · {row['position']}. esemény",
                             current=len(decisions), total=total, unit="ablak")
                    updated = time.monotonic()
        except Exception:
            process.terminate()
            raise
        if process.wait():
            raise ValueError("Az agent visszajátszása megszakadt. Ellenőrizd a v2 API-t és a mérési naplót.")
    return decisions


def evaluate(groups, decisions, state):
    """Cross-check every position and score against the saved offline model."""
    warn, block = state.bundle["warn_threshold"], state.bundle["block_threshold"]
    x, _, _ = windows(list(groups.values()), "sequence128")
    offline = state.bundle["model"].predict_proba(x)[:, 1]
    if len(offline) != len(decisions):
        raise ValueError("A visszajátszás ablakszáma eltér az offline értékelésétől.")
    results = []
    index = 0
    for key, (guid, label, events) in groups.items():
        start = index
        for position in range(SCHEMA["min_events"], len(events)+1, SCHEMA["stride_events"]):
            row = decisions[index]
            score = float(offline[index])
            expected = "block" if score >= block else "warn" if score >= warn else "allow"
            if (row["id"] != key or row["position"] != position or row["decision"] != expected
                    or not math.isclose(score, row["probability"], rel_tol=0, abs_tol=1e-10)
                    or row["warn"] != warn or row["block"] != block):
                raise ValueError(f"Eltérés az agent és az offline mérés között ({key}, {position}. esemény).")
            index += 1
        subset = decisions[start:index]
        peak = max(subset, key=lambda r: r["probability"])
        first_signal = next((r["position"] for r in subset if r["decision"] != "allow"), None)
        first_block = next((r["position"] for r in subset if r["decision"] == "block"), None)
        results.append({"group": key, "label": label, "predicted": int(first_block is not None),
                        "events": len(events), "windows": len(subset), "first_signal": first_signal,
                        "first_block": first_block, "max_score": peak["probability"], "decision": peak["decision"],
                        "guid_sha256": hashlib.sha256(guid.encode()).hexdigest()})
    return results


def matrix(results, field):
    counts = [[0, 0], [0, 0]]
    for row in results:
        counts[row["label"]][int(row[field] is not None)] += 1
    return counts


def save_csv(path, records):
    with path.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=list(records[0]))
        writer.writeheader()
        writer.writerows(records)


def run_replay(root, runtime, plan, env):
    from silrad_replay_report import write_reports
    from controller_measurements import write_json

    def progress(phase, detail, **kwargs):
        write_progress(root, plan["id"], phase, detail, **kwargs)

    request = plan["request"]
    started = datetime.now(timezone.utc)
    progress("prepare", "A SILRAD tesztfelosztás és a modell ellenőrzése")
    model_id = request.get("model_id", DEFAULT_MODEL)
    meta, test = load_test_partition(root, model_id)
    groups = select_groups(test, request["replay_group"])
    if meta["model_sha256"] != plan["model_sha256"] or plan["representation"] != REPRESENTATION:
        raise ValueError("A kiválasztott modell eltér a SILRAD v2 modelladatlaptól.")
    decisions = run_agent(runtime, groups, plan["model_sha256"], env, progress)
    progress("drain", "A visszajátszott ablakok és a modell ellenőrzése")
    state = ProcessEventModelState(REPRESENTATION)
    state.load_selected(root, model_id)
    if not state.model_loaded or state.model_sha256 != plan["model_sha256"]:
        raise ValueError("A mentett v2 modell megváltozott vagy nem tölthető be.")
    progress("reports", "Az agent és az offline modell döntéseinek összevetése")
    results = evaluate(groups, decisions, state)
    signal_matrix, block_matrix = matrix(results, "first_signal"), matrix(results, "first_block")
    if request["replay_group"] is None and (block_matrix != meta["test_block"]["confusion_matrix"]
            or signal_matrix != meta["test_warn"]["confusion_matrix"]):
        raise ValueError("A teljes visszajátszás eredménye eltér a modell mentett teszteredményétől.")
    identifier = plan["id"] + "_silrad_replay"
    report = {"measurement_id": identifier, "measurement_name": request["name"].strip() or plan["title"],
              "mode": "silrad_replay", "profile": request["profile"], "dry_run": True,
              "model_id": model_id, "model_name": MODELS[model_id][0],
              "model_sha256": state.model_sha256, "source_file": meta["source_file"], "source_sha256": meta["source_sha256"],
              "schema_hash": SCHEMA_HASH, "representation": REPRESENTATION, "partition": "test", "split_seed": 42,
              "selected_group": request["replay_group"], "groups": len(groups), "events": sum(r["events"] for r in results),
              "windows": len(decisions), "warn_threshold": state.bundle["warn_threshold"],
              "block_threshold": state.bundle["block_threshold"], "signal_matrix": signal_matrix,
              "block_matrix": block_matrix, "offline_verified": True, "results": results}
    if request["replay_group"] is not None:
        report["timeline"] = decisions
    progress("export", "A visszajátszási riport és a döntések mentése")
    out = runtime / "logs"
    out.mkdir()
    save_csv(out / "predictions.csv", results)
    save_csv(out / "replay_windows.csv", decisions)
    write_json(out / "silrad_replay_report.json", report)
    write_reports(out, report)
    finished = datetime.now(timezone.utc)
    metadata = {"measurement_id": identifier, "measurement_name": report["measurement_name"],
                "measurement_type": plan["title"], "mode": report["mode"], "status": "completed",
                "active_profile": request["profile"], "dry_run": True, "started_at": started.isoformat(),
                "finished_at": finished.isoformat(), "duration_seconds": (finished-started).total_seconds(),
                "data_quality": "complete", "scenario_run_ids": []}
    write_json(out / "export_manifest.json", {"measurement_id": identifier,
               "files": {p.name: {"status": "included", "sha256": digest(p)} for p in out.iterdir() if p.is_file()}})
    write_json(out / "run_metadata.json", metadata)
