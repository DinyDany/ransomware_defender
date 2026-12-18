"""Frozen, sequence-cluster-separated SILRAD study with nested model selection.

No family signatures, simulator data, malware execution or test-driven search.
Run once with the versioned plan; retain unsuccessful experiments as well.
"""
from __future__ import annotations

import argparse
from collections import Counter, deque
from datetime import datetime, timezone
import hashlib
from importlib.metadata import version
import json
from pathlib import Path
import time

import joblib
import numpy as np
import pandas as pd
from sklearn.ensemble import ExtraTreesClassifier, HistGradientBoostingClassifier, RandomForestClassifier
from sklearn.model_selection import StratifiedGroupKFold
from threadpoolctl import threadpool_limits

from features import DEFAULT_ALL_FILE
from process_event_features import MIN_EVENTS, STRIDE_EVENTS, REPO_ROOT, read_processes
import process_event_sequence as v2
import process_event_ngrams as v3
from train_process_event_model import metrics, sha256

PLAN_PATH = REPO_ROOT / "config/silrad_sequence_study_v3.json"


def signature(codes):
    return hashlib.sha256(bytes(codes)).hexdigest()


def split_clusters(processes, folds, seed):
    labels = np.asarray([p[1] for p in processes])
    clusters = np.asarray([signature(p[2]) for p in processes])
    splitter = StratifiedGroupKFold(folds, shuffle=True, random_state=seed)
    return list(splitter.split(np.zeros(len(labels)), labels, clusters))


def assert_separate(*partitions):
    for i, first in enumerate(partitions):
        for second in partitions[i + 1:]:
            if not {p[0] for p in first}.isdisjoint(p[0] for p in second):
                raise AssertionError("Overlapping process groups")
            if not {signature(p[2]) for p in first}.isdisjoint(signature(p[2]) for p in second):
                raise AssertionError("Overlapping event sequences")


def study_partitions(processes, seed):
    """Keep fold membership and training row order identical across both studies."""
    folds = split_clusters(processes, 5, seed)
    test_indices, cal_indices = folds[0][1], folds[1][1]
    reserved = set(test_indices) | set(cal_indices)
    fitting = [p for i, p in enumerate(processes) if i not in reserved]
    calibration, testing = [processes[i] for i in cal_indices], [processes[i] for i in test_indices]
    assert_separate(fitting, calibration, testing)
    return fitting, calibration, testing


def threshold_for_fpr(labels, probability, max_fpr):
    """Same recall/precision/highest-threshold objective without repeated metrics."""
    labels, probability = np.asarray(labels), np.asarray(probability)
    good, bad = np.sort(probability[labels == 0]), np.sort(probability[labels == 1])
    if not len(good) or not len(bad):
        raise ValueError("Threshold calibration requires both labels")
    candidates = np.unique(np.r_[0.5, 1.0, probability])
    fp = len(good) - np.searchsorted(good, candidates, side="left")
    tp = len(bad) - np.searchsorted(bad, candidates, side="left")
    feasible = np.flatnonzero(fp <= max_fpr * len(good) + 1e-12)
    if not len(feasible):
        raise ValueError("No threshold within [0,1] satisfies the empirical FPR budget")
    best = max(feasible, key=lambda i: (int(tp[i]), float(tp[i] / max(1, tp[i] + fp[i])), candidates[i]))
    return float(candidates[best])


class WindowCache:
    def __init__(self, processes):
        count = sum((len(p[2]) - MIN_EVENTS) // STRIDE_EVENTS + 1 for p in processes)
        values = np.empty((count, len(v3.FEATURE_COLUMNS)), dtype=np.float32)
        labels, guids, row = [], [], 0
        for guid, label, codes in processes:
            history = deque(maxlen=128)
            for observed, code in enumerate(codes, 1):
                history.append(code)
                if observed >= MIN_EVENTS and (observed - MIN_EVENTS) % STRIDE_EVENTS == 0:
                    values[row] = list(v3.build_ngram_features(history).values())
                    labels.append(label)
                    guids.append(guid)
                    row += 1
        self.frames = {
            "v3": pd.DataFrame(values, columns=v3.FEATURE_COLUMNS),
            "v2": pd.DataFrame(values[:, :len(v2.FEATURE_COLUMNS)], columns=v2.FEATURE_COLUMNS),
        }
        self.labels, self.guids = np.asarray(labels), np.asarray(guids)

    def subset(self, processes, representation):
        mask = np.isin(self.guids, [p[0] for p in processes])
        return self.frames[representation].loc[mask], self.labels[mask], self.guids[mask]


def study_weights(processes, y, guids, weighting):
    counts = Counter(guids)
    guid_labels = {p[0]: p[1] for p in processes}
    group_mass = {p[0]: 1.0 for p in processes}
    if weighting == "cluster":
        cluster_counts = Counter(signature(p[2]) for p in processes)
        group_mass = {p[0]: 1.0 / cluster_counts[signature(p[2])] for p in processes}
    class_mass = {label: sum(group_mass[g] for g in guid_labels if guid_labels[g] == label) for label in (0, 1)}
    weights = np.asarray([group_mass[g] / counts[g] / class_mass[int(label)] for g, label in zip(guids, y)])
    weights *= len(weights) / weights.sum()
    return weights


def fit(candidate, cache, processes):
    x, y, guids = cache.subset(processes, candidate["representation"])
    weights = study_weights(processes, y, guids, candidate["weighting"])
    if candidate["estimator"] == "gradient":
        model = HistGradientBoostingClassifier(max_iter=160, max_leaf_nodes=7,
            l2_regularization=2.0, learning_rate=0.05, random_state=42)
    else:
        estimator = RandomForestClassifier if candidate["estimator"] == "rf" else ExtraTreesClassifier
        model = estimator(n_estimators=200, max_depth=candidate["max_depth"],
            min_samples_leaf=candidate["min_samples_leaf"], max_features=candidate["max_features"],
            n_jobs=1, random_state=42)
    model.fit(x, y, sample_weight=weights)
    return model


def predict(model, candidate, cache, processes):
    x, _, guids = cache.subset(processes, candidate["representation"])
    probability = model.predict_proba(x)[:, 1]
    grouped = pd.Series(probability).groupby(guids, sort=False).max().to_dict()
    return np.asarray([grouped[p[0]] for p in processes])


def select(processes, cache, candidates, seed, label):
    folds = split_clusters(processes, 3, seed)
    labels = np.asarray([p[1] for p in processes])
    comparisons = []
    for candidate in candidates:
        started = time.monotonic()
        oof = np.full(len(processes), np.nan)
        for train_indices, val_indices in folds:
            training = [processes[i] for i in train_indices]
            validation = [processes[i] for i in val_indices]
            assert_separate(training, validation)
            model = fit(candidate, cache, training)
            oof[val_indices] = predict(model, candidate, cache, validation)
        assert np.isfinite(oof).all()
        try:
            threshold = threshold_for_fpr(labels, oof, 0.0)
            result = metrics(labels, oof, threshold)
            result["feature_count"] = len(cache.frames[candidate["representation"]].columns)
            result["eligible"] = True
        except ValueError:
            result = {"eligible": False}
        comparisons.append({"candidate": candidate, **result})
        print(json.dumps({"stage": label, "candidate": candidate["name"],
            "tp": result.get("true_positives"), "seconds": round(time.monotonic() - started, 1)}), flush=True)
    eligible = [r for r in comparisons if r["eligible"]]
    winner = max(eligible, key=lambda r: (r["recall"], r["average_precision"], -r["feature_count"]))
    return winner["candidate"], comparisons


def calibrate_and_evaluate(candidate, cache, training, calibration, testing, calibration_cache=None, test_cache=None):
    assert_separate(training, calibration, testing)
    model = fit(candidate, cache, training)
    probability = predict(model, candidate, calibration_cache or cache, calibration)
    labels = [p[1] for p in calibration]
    block = threshold_for_fpr(labels, probability, 0.0)
    warn = min(block, threshold_for_fpr(labels, probability, 0.10))
    test_probability = predict(model, candidate, test_cache or cache, testing)
    test_labels = [p[1] for p in testing]
    result = {"candidate": candidate, "block_threshold": block, "warn_threshold": warn,
        "calibration_block": metrics(labels, probability, block),
        "test_block": metrics(test_labels, test_probability, block),
        "test_warn": metrics(test_labels, test_probability, warn)}
    predictions = [{"guid": p[0], "sequence_sha256": signature(p[2]), "label": p[1],
        "probability": float(score), "threshold": block, "predicted": int(score >= block)}
        for p, score in zip(testing, test_probability)]
    return model, result, predictions


def count_partition(processes):
    return {"groups": len(processes), "groups_by_class": {str(y): sum(p[1] == y for p in processes) for y in (0, 1)},
        "sequence_clusters": len({signature(p[2]) for p in processes}),
        "events": sum(len(p[2]) for p in processes)}


def combined_metrics(predictions):
    labels = [p["label"] for p in predictions]
    # Each outer fold has its own separately calibrated threshold.
    result = metrics(labels, [p["predicted"] for p in predictions], 0.5)
    result.pop("roc_auc")
    result.pop("average_precision")
    result["threshold_policy"] = "Each outer fold uses its own calibration-only threshold; pooled confusion counts use binary decisions"
    return result


def run(output_dir):
    output_dir = Path(output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)
    report_path = output_dir / "report.json"
    if report_path.exists():
        raise FileExistsError("Preserve prior results; choose a fresh output directory")
    plan = json.loads(PLAN_PATH.read_text(encoding="utf-8"))
    processes, audit, _ = read_processes(DEFAULT_ALL_FILE)
    fitting, calibration, testing = study_partitions(processes, plan["split_seed"])
    by_sequence = {}
    for guid, label, codes in processes:
        by_sequence.setdefault(signature(codes), []).append(label)
    report = {"experiment": plan["experiment"], "started_at": datetime.now(timezone.utc).isoformat(),
        "plan": plan, "plan_sha256": sha256(PLAN_PATH), "source_sha256": sha256(DEFAULT_ALL_FILE),
        "schema_hashes": {"v2": v2.SCHEMA_HASH, "v3": v3.SCHEMA_HASH},
        "data_audit": audit, "duplicate_audit": {
            "unique_sequences": len(by_sequence),
            "groups_in_repeated_sequences": sum(len(v) for v in by_sequence.values() if len(v) > 1),
            "mixed_label_sequences": sum(len(set(v)) > 1 for v in by_sequence.values())},
        "partitions": {name: count_partition(part) for name, part in
            [("fitting", fitting), ("calibration", calibration), ("test", testing)]},
        "guid_overlap": 0, "complete_sequence_overlap": 0,
        "test_used_for_candidate_selection": False, "calibration_used_for_candidate_selection": False,
        "family_generalization_verified": False, "previously_inspected_dataset": True,
        "environment": {name: version(name) for name in ["numpy", "pandas", "scikit-learn", "joblib", "threadpoolctl"]}}
    def save():
        report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    save()  # Freeze the protocol and partition counts before fitting any candidate.
    candidates = plan["candidates"]
    reference = next(c for c in candidates if c["name"] == "v2_reference")
    cache = WindowCache(fitting)
    nested, nested_candidate, nested_reference = [], [], []
    for fold, (dev_indices, held_indices) in enumerate(split_clusters(fitting, 3, plan["outer_seed"])):
        development, held = [fitting[i] for i in dev_indices], [fitting[i] for i in held_indices]
        inner_indices, validation_indices = split_clusters(development, 3, plan["selection_seed"])[0]
        inner, validation = [development[i] for i in inner_indices], [development[i] for i in validation_indices]
        candidate, comparisons = select(inner, cache, candidates, plan["selection_seed"], f"outer_{fold}_selection")
        _, result, rows = calibrate_and_evaluate(candidate, cache, inner, validation, held)
        _, baseline, base_rows = calibrate_and_evaluate(reference, cache, inner, validation, held)
        nested.append({"fold": fold, "selection": comparisons, "selected": result, "reference": baseline,
            "partitions": {name: count_partition(p) for name, p in [("inner", inner), ("calibration", validation), ("held_out", held)]}})
        nested_candidate.extend(rows)
        nested_reference.extend(base_rows)
        report["nested_folds"] = nested
        save()
        print("OUTER_DONE", fold, result["test_block"]["confusion_matrix"], baseline["test_block"]["confusion_matrix"], flush=True)
    report["nested_selected_block"] = combined_metrics(nested_candidate)
    report["nested_reference_block"] = combined_metrics(nested_reference)
    candidate, comparisons = select(fitting, cache, candidates, plan["selection_seed"], "final_selection")
    report.update(selection=comparisons, selected_candidate=candidate,
        selection_frozen_at=datetime.now(timezone.utc).isoformat())
    save()  # No final calibration or test probabilities have been computed yet.
    calibration_cache, test_cache = WindowCache(calibration), WindowCache(testing)
    model, selected, rows = calibrate_and_evaluate(candidate, cache, fitting, calibration, testing, calibration_cache, test_cache)
    _, baseline, base_rows = calibrate_and_evaluate(reference, cache, fitting, calibration, testing, calibration_cache, test_cache)
    schema = v3 if candidate["representation"] == "v3" else v2
    bundle = {"representation": schema.REPRESENTATION, "schema_hash": schema.SCHEMA_HASH,
        "feature_columns": schema.FEATURE_COLUMNS, "warn_threshold": selected["warn_threshold"],
        "block_threshold": selected["block_threshold"], "model": model, "confirmation_policy": "max"}
    artifact_path = output_dir / "selected.joblib"
    joblib.dump(bundle, artifact_path)
    def improved(result, baseline_result):
        return result["true_positives"] > baseline_result["true_positives"] and result["false_positive_rate"] <= baseline_result["false_positive_rate"]
    promote = (improved(report["nested_selected_block"], report["nested_reference_block"])
        and improved(selected["test_block"], baseline["test_block"])
        and selected["test_block"]["false_positive_rate"] == 0)
    report.update(selected_evaluation=selected, reference_evaluation=baseline,
        model_sha256=sha256(artifact_path), representation=schema.REPRESENTATION,
        schema_hash=schema.SCHEMA_HASH, schema=schema.SCHEMA,
        promotion_gate_passed=promote, test_used_for_promotion_gate=True,
        finished_at=datetime.now(timezone.utc).isoformat())
    pd.DataFrame([dict(row, method=method, partition=part) for part, method, values in
        [("nested", "selected", nested_candidate), ("nested", "reference", nested_reference),
         ("test", "selected", rows), ("test", "reference", base_rows)] for row in values]).to_csv(output_dir / "predictions.csv", index=False)
    save()
    print(json.dumps({key: report[key] for key in ["selected_candidate", "nested_selected_block", "nested_reference_block", "selected_evaluation", "reference_evaluation", "promotion_gate_passed"]}, indent=2), flush=True)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output-dir", type=Path, default=REPO_ROOT / "artifacts/silrad_sequence_study_v3")
    args = parser.parse_args()
    with threadpool_limits(limits=1):
        run(args.output_dir)
