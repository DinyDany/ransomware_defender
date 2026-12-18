from __future__ import annotations

import argparse
import json
from datetime import datetime, timezone
from pathlib import Path

import joblib
import pandas as pd
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score, precision_score, recall_score, roc_auc_score

from features import (
    DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    DEFAULT_FILE_ACTIVITY_HOLDOUT_CSV,
    DEFAULT_FILE_ACTIVITY_HOLDOUT_REPORT_PATH,
    DEFAULT_FILE_ACTIVITY_METADATA_PATH,
    DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    DEFAULT_FILE_ACTIVITY_TRAINING_CSV,
    load_feature_columns,
)
from train_file_activity_model import load_labeled_training_frame


def load_recommended_threshold(metadata_path: str | Path, fallback: float = 0.5) -> float:
    path = Path(metadata_path)
    if not path.exists():
        return fallback

    try:
        metadata = json.loads(path.read_text(encoding="utf-8"))
        return float(metadata.get("recommended_threshold", fallback))
    except (json.JSONDecodeError, OSError, ValueError):
        return fallback


def normalize_ids(values: pd.Series) -> set[str]:
    cleaned = values.fillna("").astype(str).str.strip()
    cleaned = cleaned[(cleaned != "") & (cleaned.str.lower() != "unknown")]
    return set(cleaned.tolist())


def compute_run_id_overlap(holdout_frame: pd.DataFrame, training_csv: str | Path) -> int | None:
    if "run_id" not in holdout_frame.columns:
        return None

    training_path = Path(training_csv)
    if not training_path.exists():
        return None

    # Older training logs have 20 columns, later rows append six more.
    training = pd.read_csv(training_path, usecols=lambda name: name == "run_id", dtype=str)
    if "run_id" not in training.columns or training.empty:
        return None

    holdout_ids = normalize_ids(holdout_frame["run_id"])
    training_ids = normalize_ids(training["run_id"])
    if not holdout_ids or not training_ids:
        return None
    return len(holdout_ids.intersection(training_ids))


def first_non_empty(values: pd.Series, fallback: str = "unknown") -> str:
    for value in values:
        if value is None:
            continue
        text = str(value).strip()
        if text:
            return text
    return fallback


def build_scenario_breakdown(
    labeled: pd.DataFrame,
    labels: pd.Series,
    probabilities: pd.Series,
    predictions: pd.Series,
) -> list[dict[str, object]]:
    frame = labeled.copy()
    frame["label"] = labels
    frame["prediction"] = predictions
    frame["probability"] = probabilities
    if "scenario" not in frame.columns:
        frame["scenario"] = "unknown"
    if "scenario_type" not in frame.columns:
        frame["scenario_type"] = frame["label"].apply(lambda value: "suspicious" if int(value) == 1 else "benign")
    if "expected_result" not in frame.columns:
        frame["expected_result"] = "unknown"

    frame["scenario"] = frame["scenario"].fillna("unknown").astype(str)
    frame["scenario_type"] = frame["scenario_type"].fillna("unknown").astype(str)
    frame["expected_result"] = frame["expected_result"].fillna("unknown").astype(str)

    breakdown: list[dict[str, object]] = []
    for scenario, group in frame.groupby("scenario"):
        group_labels = group["label"].astype(int)
        group_predictions = group["prediction"].astype(int)
        matrix = confusion_matrix(group_labels, group_predictions, labels=[0, 1])
        tn, fp, fn, tp = matrix.ravel()
        breakdown.append(
            {
                "scenario": scenario,
                "scenario_type": first_non_empty(group["scenario_type"]),
                "rows": int(len(group)),
                "expected_result": first_non_empty(group["expected_result"]),
                "accuracy": accuracy_score(group_labels, group_predictions),
                "precision": precision_score(group_labels, group_predictions, zero_division=0),
                "recall": recall_score(group_labels, group_predictions, zero_division=0),
                "f1_score": f1_score(group_labels, group_predictions, zero_division=0),
                "false_positive_count": int(fp),
                "false_negative_count": int(fn),
                "confusion_matrix": matrix.tolist(),
                "average_probability": float(group["probability"].mean()) if len(group) else 0.0,
                "max_probability": float(group["probability"].max()) if len(group) else 0.0,
            }
        )

    return sorted(breakdown, key=lambda item: item["scenario"])


def evaluate_holdout(
    holdout_file: str | Path,
    training_csv: str | Path = DEFAULT_FILE_ACTIVITY_TRAINING_CSV,
    model_path: str | Path = DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    preprocessor_path: str | Path = DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    feature_columns_path: str | Path = DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    metadata_path: str | Path = DEFAULT_FILE_ACTIVITY_METADATA_PATH,
    output_path: str | Path = DEFAULT_FILE_ACTIVITY_HOLDOUT_REPORT_PATH,
    threshold: float | None = None,
) -> dict[str, object]:
    labeled = load_labeled_training_frame(holdout_file)
    labels = labeled["label"].astype(int)
    feature_columns = load_feature_columns(feature_columns_path)

    model = joblib.load(model_path)
    preprocessor = joblib.load(preprocessor_path)
    frame = labeled[feature_columns]
    prepared = preprocessor.transform(frame)
    probabilities = (
        model.predict_proba(prepared)[:, 1] if hasattr(model, "predict_proba") else model.predict(prepared)
    )
    probabilities = pd.Series(probabilities, index=frame.index, dtype="float64")

    selected_threshold = threshold
    if selected_threshold is None:
        selected_threshold = load_recommended_threshold(metadata_path)
    predictions = (probabilities >= selected_threshold).astype(int)

    matrix = confusion_matrix(labels, predictions, labels=[0, 1])
    tn, fp, fn, tp = matrix.ravel()
    overlap_count = compute_run_id_overlap(labeled, training_csv)
    leakage_warning = (
        "Training and holdout run IDs could not be verified." if overlap_count is None else
        "Holdout contains run_id values that also exist in training data." if overlap_count > 0 else None
    )

    report = {
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "model_name": "file_activity_window_model",
        "model_path": str(Path(model_path)),
        "metadata_path": str(Path(metadata_path)),
        "holdout_file": str(Path(holdout_file)),
        "rows": int(len(labeled)),
        "benign_rows": int((labels == 0).sum()),
        "suspicious_rows": int((labels == 1).sum()),
        "threshold": float(selected_threshold),
        "accuracy": accuracy_score(labels, predictions),
        "precision": precision_score(labels, predictions, zero_division=0),
        "recall": recall_score(labels, predictions, zero_division=0),
        "f1_score": f1_score(labels, predictions, zero_division=0),
        "roc_auc": roc_auc_score(labels, probabilities) if labels.nunique() > 1 else 0.0,
        "confusion_matrix": matrix.tolist(),
        "false_positive_count": int(fp),
        "false_negative_count": int(fn),
        "scenario_breakdown": build_scenario_breakdown(labeled, labels, probabilities, predictions),
        "train_holdout_run_id_overlap_count": overlap_count,
        "possible_holdout_leakage_warning": leakage_warning,
        "notes": "Safe simulator evaluation. Overlap is checked against the available training log only.",
    }

    path = Path(output_path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description="Evaluate the file-activity-window model on a holdout CSV.")
    parser.add_argument("--holdout", default=str(DEFAULT_FILE_ACTIVITY_HOLDOUT_CSV))
    parser.add_argument("--training", default=str(DEFAULT_FILE_ACTIVITY_TRAINING_CSV))
    parser.add_argument("--model", default=str(DEFAULT_FILE_ACTIVITY_MODEL_PATH))
    parser.add_argument("--preprocessor", default=str(DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH))
    parser.add_argument("--features", default=str(DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH))
    parser.add_argument("--metadata", default=str(DEFAULT_FILE_ACTIVITY_METADATA_PATH))
    parser.add_argument("--output", default=str(DEFAULT_FILE_ACTIVITY_HOLDOUT_REPORT_PATH))
    parser.add_argument("--threshold", type=float, default=None)
    args = parser.parse_args()

    report = evaluate_holdout(
        args.holdout,
        args.training,
        args.model,
        args.preprocessor,
        args.features,
        args.metadata,
        args.output,
        args.threshold,
    )
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
