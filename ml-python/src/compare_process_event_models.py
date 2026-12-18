"""Select a SILRAD-only improvement using inner grouped CV, then a separate calibration set.

The official test CSV is only opened when --evaluate-selected is explicitly set,
after the candidate configuration has been selected and saved in the report.
"""
from __future__ import annotations

import argparse
from collections import Counter, deque
from datetime import datetime, timezone
import json
from pathlib import Path

import joblib
import numpy as np
import pandas as pd
from sklearn.ensemble import ExtraTreesClassifier, HistGradientBoostingClassifier, RandomForestClassifier
from sklearn.linear_model import LogisticRegression
from sklearn.model_selection import StratifiedKFold, train_test_split
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler
from threadpoolctl import threadpool_limits

from features import DEFAULT_TRAIN_FILE, DEFAULT_TEST_FILE, DEFAULT_ALL_FILE
from process_event_features import EVENT_CODES, MIN_EVENTS, STRIDE_EVENTS, REPO_ROOT, build_features, read_processes
from train_process_event_model import metrics, select_threshold, sha256
from process_event_sequence import build_sequence_features as sequence_features

POLICIES = ("max", "two_consecutive", "two_of_three")
CANDIDATES = ("rf_baseline", "rf_group_balanced", "rf_deep", "extra_trees", "extra_trees_regularized", "hist_gradient", "logistic")


def windows(processes, representation):
    rows, labels, groups = [], [], []
    size = 32 if representation == "counts32" else 128
    for guid, label, codes in processes:
        history = deque(maxlen=size)
        for observed, code in enumerate(codes, 1):
            history.append(code)
            if observed >= MIN_EVENTS and (observed - MIN_EVENTS) % STRIDE_EVENTS == 0:
                rows.append(build_features(history) if representation == "counts32" else sequence_features(history))
                labels.append(label)
                groups.append(guid)
    return pd.DataFrame(rows), np.asarray(labels), np.asarray(groups)


def confirmed_scores(labels, groups, probability, policy):
    frame = pd.DataFrame({"label": labels, "group": groups, "probability": probability})
    result_labels, scores = [], []
    for _, group in frame.groupby("group", sort=False):
        values = group.probability.to_numpy()
        if policy == "max":
            score = values.max()
        elif policy == "two_consecutive":
            score = max((min(values[i-1:i+1]) for i in range(1, len(values))), default=0.0)
        else:
            score = max((sorted(values[max(0, i-2):i+1])[-2] for i in range(1, len(values))), default=0.0)
        result_labels.append(int(group.label.iloc[0]))
        scores.append(float(score))
    return np.asarray(result_labels), np.asarray(scores)


def make_model(name):
    common = dict(n_estimators=200, random_state=42, n_jobs=1)
    if name == "rf_baseline":
        return RandomForestClassifier(**common, max_depth=10, min_samples_leaf=3, class_weight="balanced")
    if name == "rf_group_balanced":
        return RandomForestClassifier(**common, max_depth=10, min_samples_leaf=3)
    if name == "rf_deep":
        return RandomForestClassifier(**common, min_samples_leaf=1)
    if name == "extra_trees":
        return ExtraTreesClassifier(**common, min_samples_leaf=1)
    if name == "extra_trees_regularized":
        return ExtraTreesClassifier(**common, max_depth=12, min_samples_leaf=3)
    if name == "hist_gradient":
        return HistGradientBoostingClassifier(max_iter=120, max_leaf_nodes=7, l2_regularization=1.0,
                                              learning_rate=0.05, random_state=42)
    return make_pipeline(StandardScaler(), LogisticRegression(C=1.0, max_iter=2000, random_state=42))


def fit_model(model, name, x, y, groups):
    counts = Counter(groups)
    group_labels = {guid: int(label) for guid, label in zip(groups, y)}
    classes = Counter(group_labels.values())
    weights = np.asarray([1.0 / counts[guid] for guid in groups])
    if name != "rf_baseline":
        weights *= np.asarray([len(group_labels) / (2 * classes[int(label)]) for label in y])
    weights *= len(weights) / weights.sum()
    kwargs = {"logisticregression__sample_weight" if name == "logistic" else "sample_weight": weights}
    model.fit(x, y, **kwargs)
    return model


def pooled_indices(processes):
    """Recreate the v2 split without fitting or selecting a model."""
    development, held_out = train_test_split(np.arange(len(processes)), test_size=0.20,
        random_state=42, stratify=[p[1] for p in processes])
    fitting, calibration = train_test_split(development, test_size=0.25,
        random_state=42, stratify=[processes[i][1] for i in development])
    return fitting, calibration, held_out


def compare(report_path, evaluate_selected=False, protocol="published"):
    source = DEFAULT_TRAIN_FILE if protocol == "published" else DEFAULT_ALL_FILE
    processes, audit, train_guids = read_processes(source)
    if protocol == "pooled":
        fitting_indices, calibration_indices, held_out = pooled_indices(processes)
        testing = [processes[i] for i in held_out]
    else:
        fitting_indices, calibration_indices = train_test_split(np.arange(len(processes)), test_size=0.25,
            random_state=42, stratify=[p[1] for p in processes])
    fitting = [processes[i] for i in fitting_indices]
    calibration = [processes[i] for i in calibration_indices]
    folds = list(StratifiedKFold(3, shuffle=True, random_state=20261208).split(fitting, [p[1] for p in fitting]))
    datasets, comparisons = {}, []
    for representation in ("counts32", "sequence128"):
        x, y, groups = windows(fitting, representation)
        datasets[representation] = (x, y, groups)
        for name in CANDIDATES:
            predictions = np.full(len(y), np.nan)
            for fold_train, fold_validation in folds:
                fit_groups = {fitting[i][0] for i in fold_train}
                validation_groups = {fitting[i][0] for i in fold_validation}
                assert fit_groups.isdisjoint(validation_groups)
                train_mask, val_mask = np.isin(groups, list(fit_groups)), np.isin(groups, list(validation_groups))
                model = fit_model(make_model(name), name, x.loc[train_mask], y[train_mask], groups[train_mask])
                predictions[val_mask] = model.predict_proba(x.loc[val_mask])[:, 1]
            assert np.isfinite(predictions).all()
            for policy in POLICIES:
                yy, pp = confirmed_scores(y, groups, predictions, policy)
                try:
                    threshold = select_threshold(yy, pp, 0.01)
                    result = metrics(yy, pp, threshold)
                    comparisons.append({"representation": representation, "model": name, "policy": policy, **result})
                except ValueError:
                    comparisons.append({"representation": representation, "model": name, "policy": policy, "eligible": False})
            print('CANDIDATE_DONE', representation, name, flush=True)
    eligible = [row for row in comparisons if row.get("eligible", True)]
    # Calibration and test groups have not been fitted or scored at selection time.
    winner = max(eligible, key=lambda row: (row["recall"], row["average_precision"], row["precision"],
                                           -row["false_positive_rate"], row["threshold"]))
    report = {"created_at": datetime.now(timezone.utc).isoformat(), "source_file": source.name, "source_sha256": sha256(source),
              "protocol": protocol, "selection": "3-fold stratified process-group CV on fitting groups only",
              "calibration_groups": len(calibration), "fitting_groups": len(fitting), "cv_seed": 20261208,
              "training_data_audit": audit, "candidates": comparisons, "selected": winner,
              "test_used_for_selection": False, "calibration_used_for_selection": False}
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print('SELECTED', json.dumps(winner), flush=True)
    x, y, groups = datasets[winner["representation"]]
    model = fit_model(make_model(winner["model"]), winner["model"], x, y, groups)
    x_cal, y_cal, g_cal = windows(calibration, winner["representation"])
    labels, probability = confirmed_scores(y_cal, g_cal, model.predict_proba(x_cal)[:, 1], winner["policy"])
    warn = select_threshold(labels, probability, 0.10)
    block = max(warn, select_threshold(labels, probability, 0.01))
    report["calibration"] = {"warn_threshold": warn, "block_threshold": block,
                              "block": metrics(labels, probability, block)}
    artifact = {"model": model, "model_name": winner["model"], "representation": winner["representation"],
                "policy": winner["policy"], "warn_threshold": warn, "block_threshold": block,
                "feature_columns": list(x.columns)}
    artifact_path = REPO_ROOT / "artifacts" / f"{report_path.stem}.joblib"
    artifact_path.parent.mkdir(parents=True, exist_ok=True)
    joblib.dump(artifact, artifact_path)
    report["selected_artifact_sha256"] = sha256(artifact_path)
    if evaluate_selected:
        if protocol == "published":
            testing, test_audit, _ = read_processes(DEFAULT_TEST_FILE, excluded_guids=train_guids)
        else:
            test_audit = {"groups": len(testing), "rows": sum(len(p[2]) for p in testing),
                          "groups_by_class": {str(label): sum(p[1] == label for p in testing) for label in (0, 1)}}
        x_test, y_test, g_test = windows(testing, winner["representation"])
        assert set(g_test).isdisjoint(groups) and set(g_test).isdisjoint(g_cal)
        labels, probability = confirmed_scores(y_test, g_test, model.predict_proba(x_test)[:, 1], winner["policy"])
        report["test_sha256"] = sha256(DEFAULT_TEST_FILE if protocol == "published" else DEFAULT_ALL_FILE)
        report["test_data_audit"] = test_audit
        report["test_block"] = metrics(labels, probability, block)
        report["test_warn"] = metrics(labels, probability, warn)
        report["test_fixed_0_5"] = metrics(labels, probability, 0.5)
        # A fixed baseline is compared on exactly the same groups, regardless of which model wins CV.
        base_x, base_y, base_g = windows(fitting, "counts32")
        baseline = fit_model(make_model("rf_baseline"), "rf_baseline", base_x, base_y, base_g)
        base_cal_x, base_cal_y, base_cal_g = windows(calibration, "counts32")
        cal_y, cal_p = confirmed_scores(base_cal_y, base_cal_g, baseline.predict_proba(base_cal_x)[:,1], "max")
        base_threshold = select_threshold(cal_y, cal_p, 0.01)
        base_test_x, base_test_y, base_test_g = windows(testing, "counts32")
        yy, pp = confirmed_scores(base_test_y, base_test_g, baseline.predict_proba(base_test_x)[:,1], "max")
        report["same_partition_baseline_block"] = metrics(yy, pp, base_threshold)
        report["partition_group_counts"] = {
            name: {str(label): sum(p[1] == label for p in items) for label in (0, 1)}
            for name, items in [("fitting",fitting),("calibration",calibration),("test",testing)]}
        print('TEST', json.dumps(report["test_block"]), flush=True)
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print('CALIBRATION', json.dumps(report["calibration"]), flush=True)
    return report, artifact


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, default=REPO_ROOT / "artifacts/process_event_model_selection.json")
    parser.add_argument("--evaluate-selected", action="store_true")
    parser.add_argument("--protocol", choices=["published", "pooled"], default="published")
    args = parser.parse_args()
    with threadpool_limits(limits=1):
        compare(args.report, args.evaluate_selected, args.protocol)
