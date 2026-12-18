"""Recalculate archived study decisions with the saved model; no retraining."""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import pandas as pd
from sklearn.metrics import confusion_matrix

from features import DEFAULT_ALL_FILE
from improve_process_event_model import PLAN_PATH, count_partition, study_partitions
from process_event_features import read_processes
from process_event_inference import ProcessEventModelState
from train_process_event_model import sha256


def verify(run_dir):
    run_dir = Path(run_dir)
    report = json.loads((run_dir / "report.json").read_text(encoding="utf-8"))
    if report["source_sha256"] != sha256(DEFAULT_ALL_FILE) or report["plan_sha256"] != sha256(PLAN_PATH):
        raise ValueError("Source dataset or frozen experiment plan has changed")
    predictions = pd.read_csv(run_dir / "predictions.csv", dtype={"guid": str}, float_precision="round_trip")
    matrices = {}
    for partition, method, result in [
        ("nested", "selected", report["nested_selected_block"]),
        ("nested", "reference", report["nested_reference_block"]),
        ("test", "selected", report["selected_evaluation"]["test_block"]),
        ("test", "reference", report["reference_evaluation"]["test_block"]),
    ]:
        rows = predictions[(predictions["partition"] == partition) & (predictions["method"] == method)]
        if rows.guid.nunique() != len(rows) or len(rows) != result["samples"]:
            raise ValueError("Missing or repeated group predictions")
        if not ((rows.probability >= rows.threshold).astype(int) == rows.predicted).all():
            raise ValueError("CSV binary decisions do not agree with the recorded thresholds")
        matrix = confusion_matrix(rows.label, rows.predicted, labels=[0, 1]).tolist()
        if matrix != result["confusion_matrix"]:
            raise ValueError("CSV decisions do not reproduce the reported confusion matrix")
        matrices[f"{partition}_{method}"] = matrix
    processes, _, _ = read_processes(DEFAULT_ALL_FILE)
    fitting, calibration, testing = study_partitions(processes, report["plan"]["split_seed"])
    for name, part in [("fitting", fitting), ("calibration", calibration), ("test", testing)]:
        if count_partition(part) != report["partitions"][name]:
            raise ValueError("Partition reconstruction differs from the frozen report")
    if report["representation"] != "silrad_process_events_v2":
        raise ValueError("The archived study selected a schema not currently supported by the inference API")
    state = ProcessEventModelState(report["representation"])
    state.load(run_dir / "selected.joblib", run_dir / "report.json")
    if not state.model_loaded:
        raise ValueError(state.load_error)
    saved = predictions[(predictions["partition"] == "test") & (predictions["method"] == "selected")].set_index("guid")
    if set(saved.index) != {p[0] for p in testing}:
        raise ValueError("Saved test identities do not match the reconstructed partition")
    checked = 0
    for guid, label, codes in testing:
        scores = []
        for observed in range(8, len(codes) + 1, 8):
            events = codes[max(0, observed - 128):observed]
            scores.append(state.predict(None, state.schema_hash, events)["ransomware_probability"])
            checked += 1
        if int(saved.loc[guid, "label"]) != label or abs(max(scores) - saved.loc[guid, "probability"]) > 1e-12:
            raise ValueError("Saved predictions do not match inference on the original event windows")
    return {"verified": True, "matrices": matrices, "test_groups": len(testing), "test_windows": checked,
        "model_sha256": state.model_sha256, "verification_modifies_active_model": False}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run-dir", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(verify(args.run_dir), indent=2))
