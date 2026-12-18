"""Read-only catalog and normalized views for the local research controller."""
from __future__ import annotations

import hashlib
from itertools import chain
import json
from pathlib import Path
import threading
import time

import pandas as pd

from process_model_registry import MODELS


class ResearchData:
    def __init__(self, root):
        self.root = Path(root).resolve()
        self._catalog = {}
        self._updated = 0.0
        self._tables = {}
        self._lock = threading.RLock()

    def allowed(self, path):
        resolved = Path(path).resolve()
        roots = [self.root / p for p in ("logs", "artifacts", "ml-python/reports", "docs", "SILRAD-dataset-SILRAD-1.0")]
        return any(resolved.is_relative_to(base.resolve()) for base in roots) and resolved.is_relative_to(self.root)

    def catalog(self, refresh=False):
        with self._lock:
            if not refresh and time.monotonic() - self._updated < 10:
                return list(self._catalog.values())
            found = []
            for name in ("ml-python/reports", "logs", "artifacts", "docs", "SILRAD-dataset-SILRAD-1.0"):
                base = self.root / name
                if not base.exists():
                    continue
                paths = base.rglob("*")
                if name == "artifacts":
                    experiment_dirs = [p for p in base.iterdir() if p.is_dir()
                        and (p.name.startswith("silrad_") or p.name == "controller_runs")]
                    paths = chain(base.glob("*.*"), *(p.rglob("*") for p in experiment_dirs))
                for path in paths:
                    if not path.is_file() or path.suffix.lower() not in {".json", ".csv", ".html", ".md", ".jsonl"}:
                        continue
                    if not self.allowed(path):
                        continue
                    try:
                        stat = path.stat()
                        relative = path.relative_to(self.root).as_posix()
                        if relative.startswith(("logs/controller/jobs/", "logs/controller/measurement_requests/")):
                            continue
                        found.append({"id": hashlib.sha256(relative.encode()).hexdigest()[:24],
                            "name": path.name, "path": relative, "suffix": path.suffix.lower(),
                            "size": stat.st_size, "modified": stat.st_mtime,
                            "kind": "dataset" if name.startswith("SILRAD") else "document" if name == "docs" else "report"})
                    except OSError:
                        continue
            found.sort(key=lambda item: (-item["modified"], item["path"]))
            # Only archived reports count towards the cap. Retain the global date order.
            selected = []
            archived = 0
            for item in found:
                if item["kind"] == "report" and not item["path"].startswith("ml-python/reports/"):
                    if archived >= 3000:
                        continue
                    archived += 1
                selected.append(item)
            self._catalog = {item["id"]: item for item in selected}
            self._updated = time.monotonic()
            return selected

    def file(self, file_id):
        self.catalog()
        item = self._catalog.get(file_id)
        if not item:
            raise ValueError("A fájl nem található a riportkatalógusban.")
        path = self.root / item["path"]
        if not self.allowed(path) or not path.is_file():
            raise ValueError("A fájl már nem érhető el.")
        return path, item

    def read_json(self, path):
        path = Path(path)
        if not self.allowed(path) or not path.is_file():
            return None
        try:
            if path.stat().st_size > 20_000_000:
                return None
            return json.loads(path.read_text(encoding="utf-8-sig"))
        except (OSError, ValueError):
            return None

    def runs(self):
        candidates = []
        for base in [self.root / "logs/runs", self.root / "logs/final_measurements"]:
            if base.exists():
                candidates.extend(p for p in base.iterdir() if p.is_dir())
        candidates.sort(key=lambda p: p.name, reverse=True)
        result = []
        for path in [*candidates, self.root / "logs"]:
            if not self.allowed(path) or not any((path / name).is_file() for name in
                    ["run_metadata.json", "detection_report.json", "dashboard.html"]):
                continue
            relative = path.relative_to(self.root).as_posix()
            holdout = (path / "holdout/file_activity_holdout.csv").is_file()
            metadata = self.read_json(path / "run_metadata.json") if holdout else None
            result.append({"id": hashlib.sha256(relative.encode()).hexdigest()[:24],
                "name": "Aktuális naplókönyvtár" if relative == "logs" else path.name,
                "path": relative, "has_holdout": isinstance(metadata, dict) and metadata.get("status") == "completed"
                    and bool(metadata.get("scenario_run_ids")),
                "event_bytes": (path / "events.jsonl").stat().st_size if (path / "events.jsonl").is_file() else 0})
        return result[:200]

    def run_directory(self, identifier):
        source = next((item for item in self.runs() if item["id"] == identifier), None)
        if not source:
            raise ValueError("Válassz egy létező mérési forrást az exporthoz.")
        return self.root / source["path"]

    def comparison_experiment(self, item):
        path = self.root / item["path"]
        meta = self.read_json(path.parent / "run_metadata.json")
        manifest = self.read_json(path.parent / "export_manifest.json")
        if not isinstance(meta, dict) or not isinstance(manifest, dict) or meta.get("status") != "completed":
            return None
        try:
            expected = manifest["files"][path.name]["sha256"]
            if path.stat().st_size > 1_000_000 or not self.allowed(path):
                return None
            data = path.read_bytes()
            if hashlib.sha256(data).hexdigest() != expected:
                return None
            report = json.loads(data)
            mode = meta["mode"]
            clustered = mode == "cluster_model_comparison"
            if (mode not in ("model_comparison", "cluster_model_comparison") or report["mode"] != mode
                    or report["protocol"] != ("sequence_cluster" if clustered else "pooled")
                    or not path.parent.name.endswith("_" + mode) or not report["offline_verified"]
                    or any(r["measurement_id"] != path.parent.name for r in (report, meta, manifest))
                    or [m["model_id"] for m in report["models"]] != list(MODELS)):
                return None
            models = [{"id": m["model_id"], "name": MODELS[m["model_id"]][0],
                       "block": m["block"], "warn": m["warn"]} for m in report["models"]]
            split = "Sorozatklaszteres" if clustered else "GUID-alapú"
            return {"id": item["id"], "source": item["path"], "modified": item["modified"], "mode": mode,
                    "title": f"{split} összehasonlítás · 3 modell", "models": models,
                    "protocol": (f"{report['groups']} tesztcsoport · {report['windows']} közös ablak · "
                                 + ("0% téves blokkolás a kalibrációban" if clustered else "GUID szerinti felosztás")),
                    "notes": ("Az azonos teljes eseménysorok ugyanabba a részhalmazba kerültek. "
                              "A három modell külön tanult, az API modelljei változatlanok." if clustered else
                              "Azonos teljes eseménysorok több részhalmazban is előfordulhatnak."),
                    "audit": report.get("data_audit", {})}
        except (ValueError, KeyError, TypeError, OSError):
            return None

    def experiments(self):
        items = self.catalog()
        experiments = []
        for item in items:
            if item["name"] == "model_comparison_report.json" and item["path"].startswith("logs/runs/"):
                comparison = self.comparison_experiment(item)
                if comparison:
                    experiments.append(comparison)
                continue
            if item["suffix"] != ".json" or not (item["path"].startswith("ml-python/reports/silrad_process_events")
                    or item["path"].startswith("artifacts/controller_runs/")):
                continue
            report = self.read_json(self.root / item["path"])
            if not isinstance(report, dict):
                continue
            if "selected_evaluation" in report:
                current = report["selected_evaluation"]["test_block"]
                baseline = report["reference_evaluation"]["test_block"]
                title, protocol = "Sorozatklaszteres felosztás", "Elkülönített sorozatok; 0 validációs téves jelzés"
                notes = "Belső mérés. Ismeretlen víruscsaládra általánosítást nem igazol."
                audit = report.get("data_audit", {})
                approved = report.get("promotion_gate_passed", False)
                counts = report.get("partitions", {})
            elif "test_process_block" in report:
                current, baseline = report["test_process_block"], None
                title, protocol = "V1 – publikált felosztás", "Publikált tanító- és tesztfájl; GUID-csoportok"
                notes, approved = "Korábbi referenciamodell.", None
                audit, counts = report.get("test_data_audit", {}), report.get("split", {})
            elif "test_block" in report:
                current, baseline = report["test_block"], report.get("same_partition_baseline_block")
                pooled = report.get("protocol") == "pooled"
                title = "V2 – GUID-felosztás" if pooled else "Publikált felosztás"
                protocol = "60/20/20; GUID-csoportok" if pooled else "Publikált felosztás; GUID-csoportok"
                notes = "Azonos teljes sorozatok több részhalmazban is előfordulhatnak. Más protokollal közvetlenül nem összehasonlítható."
                approved = None
                audit, counts = report.get("training_data_audit", {}), report.get("partition_group_counts", {})
            else:
                continue
            experiments.append({"id": item["id"], "title": title, "protocol": protocol, "notes": notes,
                "metrics": current, "baseline": baseline, "approved": approved, "audit": audit, "partitions": counts,
                "source": item["path"], "modified": item["modified"]})
        return experiments

    def table(self, file_id, offset=0, limit=50, label="", event="", outcome="", search="", partition="", method=""):
        path, item = self.file(file_id)
        if path.suffix.lower() != ".csv":
            raise ValueError("Táblázatként csak CSV-fájl nyitható meg.")
        if path.stat().st_size > 30_000_000 and item["kind"] != "dataset":
            raise ValueError("Ez a CSV túl nagy a táblázatnézethez. Letöltéssel vizsgálható.")
        key = (str(path), path.stat().st_mtime_ns)
        with self._lock:
            if key not in self._tables:
                if item["kind"] == "dataset":
                    frame = pd.read_csv(path, usecols=["event.code", "ProcessGuid", "ProcessId", "class"], dtype=str).fillna("")
                else:
                    frame = pd.read_csv(path, dtype=str).fillna("")
                frame.insert(0, "csv_row", range(2, len(frame) + 2))
                self._tables = {key: frame}  # At most one CSV is retained in memory.
            frame = self._tables[key]
            total = len(frame)
            for column, value in [("class" if "class" in frame.columns else "label", label),
                    ("event.code", event), ("partition", partition), ("method", method)]:
                if value and column in frame.columns:
                    frame = frame.loc[frame[column] == value]
            if outcome and {"label", "predicted"}.issubset(frame.columns):
                mapping = {"tp": ("1", "1"), "fn": ("1", "0"), "fp": ("0", "1"), "tn": ("0", "0")}
                if outcome not in mapping:
                    raise ValueError("Ismeretlen találattípus.")
                actual, predicted = mapping[outcome]
                frame = frame.loc[(frame.label == actual) & (frame.predicted == predicted)]
            if search:
                mask = pd.Series(False, index=frame.index)
                for column in frame.columns:
                    mask |= frame[column].astype(str).str.contains(search, case=False, regex=False)
                frame = frame.loc[mask]
            return {"columns": list(frame.columns), "rows": frame.iloc[offset:offset + limit].to_dict(orient="records"),
                "total": total, "filtered": len(frame), "offset": offset, "limit": limit, "file": item,
                "note": "Egy sor egy esemény. class: 0 = jóindulatú, 1 = rosszindulatú. Az azonosítók kódoltak." if item["kind"] == "dataset" else "csv_row: eredeti sorszám, a fejlécet is számítva."}
