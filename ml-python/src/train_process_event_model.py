"""Train and evaluate using only the two published SILRAD CSV partitions."""
from __future__ import annotations

import argparse
import hashlib
import json
import platform
import math
from importlib.metadata import version
from datetime import datetime, timezone
from pathlib import Path

import joblib
import numpy as np
import sklearn
from sklearn.dummy import DummyClassifier
from sklearn.ensemble import RandomForestClassifier
from sklearn.metrics import confusion_matrix, precision_score, recall_score, f1_score, roc_auc_score, average_precision_score
from sklearn.model_selection import train_test_split

from features import DEFAULT_TRAIN_FILE, DEFAULT_TEST_FILE
from process_event_features import (FEATURE_COLUMNS, MODEL_PATH, METADATA_PATH, REPO_ROOT, REPRESENTATION,
                                    SCHEMA, SCHEMA_HASH, read_processes, make_windows)


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def wilson(successes, total):
    if not total:
        return None
    proportion, z = successes / total, 1.959963984540054
    center = (proportion + z * z / (2 * total)) / (1 + z * z / total)
    radius = z * math.sqrt(proportion * (1 - proportion) / total + z * z / (4 * total * total)) / (1 + z * z / total)
    return [max(0.0, center - radius), min(1.0, center + radius)]


def metrics(labels, probabilities, threshold):
    predicted = np.asarray(probabilities) >= threshold
    matrix = confusion_matrix(labels, predicted, labels=[0, 1])
    tn, fp, fn, tp = matrix.ravel()
    return {"samples": len(labels), "threshold": threshold, "confusion_matrix": matrix.tolist(),
            "precision": float(precision_score(labels, predicted, zero_division=0)),
            "recall": float(recall_score(labels, predicted, zero_division=0)),
            "f1": float(f1_score(labels, predicted, zero_division=0)),
            "false_positive_rate": float(fp / (tn + fp)) if tn + fp else None,
            "roc_auc": float(roc_auc_score(labels, probabilities)) if len(set(labels)) == 2 else None,
            "average_precision": float(average_precision_score(labels, probabilities)),
            "false_negatives": int(fn), "true_positives": int(tp),
            "recall_wilson_95": wilson(int(tp), int(tp + fn)),
            "false_positive_rate_wilson_95": wilson(int(fp), int(fp + tn))}


def process_scores(labels, groups, probabilities):
    import pandas as pd
    grouped = pd.DataFrame({"label": np.asarray(labels), "group": np.asarray(groups),
                            "probability": probabilities}).groupby("group").agg(
                                label=("label", "first"), probability=("probability", "max"))
    return grouped.label.to_numpy(), grouped.probability.to_numpy()


def select_threshold(labels, probabilities, max_fpr):
    # Selection sees validation processes only. 1.0 is a valid no-alert candidate.
    candidates = sorted(set([0.5, 1.0, *map(float, probabilities)]))
    feasible = []
    for threshold in candidates:
        result = metrics(labels, probabilities, threshold)
        if result["false_positive_rate"] is not None and result["false_positive_rate"] <= max_fpr:
            feasible.append(result)
    if not feasible:
        raise ValueError("No threshold satisfies the validation false-positive constraint; enforcement cannot be calibrated")
    best = max(feasible, key=lambda row: (row["recall"], row["precision"], row["threshold"]))
    return best["threshold"]


def train(train_path=DEFAULT_TRAIN_FILE, test_path=DEFAULT_TEST_FILE,
          output_dir=MODEL_PATH.parent, report_path=REPO_ROOT / "ml-python/reports/silrad_process_events_metrics.json"):
    train_path, test_path, output_dir = Path(train_path), Path(test_path), Path(output_dir)
    training, train_audit, train_guids = read_processes(train_path)
    testing, test_audit, _ = read_processes(test_path, excluded_guids=train_guids)
    train_indices, validation_indices = train_test_split(
        np.arange(len(training)), test_size=0.25, random_state=42, stratify=[p[1] for p in training])
    fitting = [training[i] for i in train_indices]
    validation = [training[i] for i in validation_indices]
    x_train, y_train, g_train = make_windows(fitting)
    x_val, y_val, g_val = make_windows(validation)
    x_test, y_test, g_test = make_windows(testing)
    assert set(g_train).isdisjoint(g_val) and set(g_train).isdisjoint(g_test) and set(g_val).isdisjoint(g_test)
    if any(labels.nunique() != 2 for labels in [y_train, y_val, y_test]):
        raise ValueError("Each partition must contain both classes")
    # Equal total sample weight per training process reduces domination by long traces.
    counts = g_train.value_counts()
    weights = g_train.map(lambda guid: 1.0 / counts[guid]).to_numpy(copy=True)
    weights *= len(weights) / weights.sum()
    model = RandomForestClassifier(n_estimators=200, max_depth=10, min_samples_leaf=3,
                                   class_weight="balanced", n_jobs=1, random_state=42)
    model.fit(x_train, y_train, sample_weight=weights)
    validation_probability = model.predict_proba(x_val)[:, list(model.classes_).index(1)]
    val_labels, val_probability = process_scores(y_val, g_val, validation_probability)
    warn = select_threshold(val_labels, val_probability, max_fpr=0.10)
    block = max(warn, select_threshold(val_labels, val_probability, max_fpr=0.01))
    test_probability = model.predict_proba(x_test)[:, list(model.classes_).index(1)]
    test_labels, test_process_probability = process_scores(y_test, g_test, test_probability)
    dummy = DummyClassifier(strategy="prior").fit(x_train, y_train)
    dummy_probability = dummy.predict_proba(x_test)[:, list(dummy.classes_).index(1)]
    report = {
        "representation": REPRESENTATION, "schema_hash": SCHEMA_HASH, "schema": SCHEMA,
        "trained_at": datetime.now(timezone.utc).isoformat(),
        "data_sources": [{"file": p.name, "sha256": sha256(p)} for p in [train_path, test_path]],
        "data_policy": "Only published SILRAD CSV data; no simulator or live malware training data",
        "training_data_audit": train_audit, "test_data_audit": test_audit,
        "split": {"seed": 42, "validation_fraction": 0.25, "train_processes": len(fitting),
                  "validation_processes": len(validation), "test_processes": len(testing),
                  "train_windows": len(x_train), "validation_windows": len(x_val), "test_windows": len(x_test),
                  "overlapping_guids": 0, "group_key": "encoded ProcessGuid as an opaque token",
                  "test_policy": "Official test CSV after removal of all GUIDs present in the official training CSV"},
        "threshold_selection": {"partition": "validation only", "unit": "process maximum window probability",
                                "warn_max_fpr": 0.10, "block_max_fpr": 0.01,
                                "warn_threshold": warn, "block_threshold": block},
        "validation_process_block": metrics(val_labels, val_probability, block),
        "test_window_block": metrics(y_test, test_probability, block),
        "test_process_block": metrics(test_labels, test_process_probability, block),
        "test_process_warn": metrics(test_labels, test_process_probability, warn),
        "test_process_fixed_0_5": metrics(test_labels, test_process_probability, 0.5),
        "dummy_test_window": metrics(y_test, dummy_probability, 0.5),
        "model_parameters": model.get_params(),
        "feature_importance": dict(sorted(zip(FEATURE_COLUMNS, model.feature_importances_.tolist()), key=lambda pair: -pair[1])),
        "environment": {"python": platform.python_version(), **{name: version(name) for name in
            ["pandas", "numpy", "scikit-learn", "joblib", "fastapi", "uvicorn", "pydantic"]}},
        "limitations": ["Encoded GUIDs are surrogate groups; original execution and family identifiers are unavailable",
                        "CSV row order is used within a group; real event timestamps are unavailable",
                        "Excluded ambiguous and short groups limit population coverage",
                        "Process scores describe the retained dataset and are not an endpoint-day false alarm rate",
                        "No encryption prevention, real-time latency, or AvosLocker-specific protection claim is established"]}
    output_dir.mkdir(parents=True, exist_ok=True)
    bundle = {"representation": REPRESENTATION, "schema_hash": SCHEMA_HASH, "feature_columns": FEATURE_COLUMNS,
              "warn_threshold": warn, "block_threshold": block, "model": model}
    joblib.dump(bundle, output_dir / MODEL_PATH.name)
    report["model_sha256"] = sha256(output_dir / MODEL_PATH.name)
    (output_dir / METADATA_PATH.name).write_text(json.dumps(report, indent=2), encoding="utf-8")
    report_path = Path(report_path)
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({key: report[key] for key in ["split", "threshold_selection", "test_process_block", "test_process_warn"]}, indent=2))
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--train", type=Path, default=DEFAULT_TRAIN_FILE)
    parser.add_argument("--test", type=Path, default=DEFAULT_TEST_FILE)
    parser.add_argument("--output-dir", type=Path, default=MODEL_PATH.parent)
    parser.add_argument("--report", type=Path, default=REPO_ROOT / "ml-python/reports/silrad_process_events_metrics.json")
    args = parser.parse_args()
    train(args.train, args.test, args.output_dir, args.report)
