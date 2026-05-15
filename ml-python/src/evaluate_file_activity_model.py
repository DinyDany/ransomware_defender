from __future__ import annotations

import argparse
import json
from datetime import datetime, timezone
from pathlib import Path

import joblib
import pandas as pd
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score, precision_score, recall_score, roc_auc_score

from features import (
    DEFAULT_FILE_ACTIVITY_EVALUATION_PATH,
    DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    DEFAULT_FILE_ACTIVITY_THRESHOLD_REPORT_PATH,
    DEFAULT_FILE_ACTIVITY_TRAINING_CSV,
    FILE_ACTIVITY_FEATURE_COLUMNS,
    load_feature_columns,
)
from train_file_activity_model import load_labeled_training_frame, split_train_test

THRESHOLDS = [round(value / 10, 1) for value in range(1, 10)]


def metrics_at_threshold(labels, probabilities, threshold: float) -> dict[str, object]:
    predictions = (probabilities >= threshold).astype(int)
    matrix = confusion_matrix(labels, predictions, labels=[0, 1])
    tn, fp, fn, tp = matrix.ravel()
    false_positive_rate = fp / (fp + tn) if (fp + tn) else 0.0
    false_negative_rate = fn / (fn + tp) if (fn + tp) else 0.0
    return {
        "threshold": threshold,
        "accuracy": accuracy_score(labels, predictions),
        "precision": precision_score(labels, predictions, zero_division=0),
        "recall": recall_score(labels, predictions, zero_division=0),
        "f1_score": f1_score(labels, predictions, zero_division=0),
        "false_positive_rate": false_positive_rate,
        "false_negative_rate": false_negative_rate,
        "confusion_matrix": matrix.tolist(),
    }


def choose_threshold(rows: list[dict[str, object]]) -> float:
    candidates = [row for row in rows if float(row["recall"]) >= 0.85]
    if candidates:
        best = min(candidates, key=lambda row: (float(row["false_positive_rate"]), -float(row["f1_score"])))
        return float(best["threshold"])
    best = max(rows, key=lambda row: (float(row["f1_score"]), float(row["recall"]), -float(row["false_positive_rate"])))
    return float(best["threshold"])


def evaluate_file_activity_model(
    input_csv: str | Path = DEFAULT_FILE_ACTIVITY_TRAINING_CSV,
    model_path: str | Path = DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    preprocessor_path: str | Path = DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    feature_columns_path: str | Path = DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    threshold_report_path: str | Path = DEFAULT_FILE_ACTIVITY_THRESHOLD_REPORT_PATH,
    evaluation_path: str | Path = DEFAULT_FILE_ACTIVITY_EVALUATION_PATH,
) -> dict[str, object]:
    labeled = load_labeled_training_frame(input_csv)
    labels = labeled["label"].astype(int)
    feature_columns = load_feature_columns(feature_columns_path)
    for column in FILE_ACTIVITY_FEATURE_COLUMNS:
        if column not in feature_columns:
            raise ValueError(f"Missing expected file-activity feature column: {column}")

    x_train, x_test, _, y_test, split_metadata = split_train_test(labeled)
    x_test = x_test[feature_columns]

    model = joblib.load(model_path)
    preprocessor = joblib.load(preprocessor_path)
    x_test_prepared = preprocessor.transform(x_test)
    probabilities = model.predict_proba(x_test_prepared)[:, 1] if hasattr(model, "predict_proba") else model.predict(x_test_prepared)

    threshold_rows = [metrics_at_threshold(y_test, probabilities, threshold) for threshold in THRESHOLDS]
    recommended_threshold = choose_threshold(threshold_rows)
    selected = next(row for row in threshold_rows if float(row["threshold"]) == recommended_threshold)

    threshold_path = Path(threshold_report_path)
    threshold_path.parent.mkdir(parents=True, exist_ok=True)
    pd.DataFrame(
        [{**row, "confusion_matrix": json.dumps(row["confusion_matrix"])} for row in threshold_rows]
    ).to_csv(threshold_path, index=False)

    report = {
        "model_name": "file_activity_window_model",
        "evaluated_at": datetime.now(timezone.utc).isoformat(),
        "total_rows": int(len(labeled)),
        "train_rows": int(len(x_train)),
        "test_rows": int(len(x_test)),
        "benign_rows": int((labels == 0).sum()),
        "suspicious_rows": int((labels == 1).sum()),
        **split_metadata,
        "recommended_threshold": recommended_threshold,
        "accuracy": selected["accuracy"],
        "precision": selected["precision"],
        "recall": selected["recall"],
        "f1_score": selected["f1_score"],
        "roc_auc": roc_auc_score(y_test, probabilities) if y_test.nunique() > 1 else 0.0,
        "confusion_matrix": selected["confusion_matrix"],
        "threshold_report_path": str(threshold_path),
        "notes": "Threshold evaluation for the defensive file-activity-window prototype model.",
    }
    output_path = Path(evaluation_path)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description="Evaluate the file-activity-window model and threshold behavior.")
    parser.add_argument("--input", default=str(DEFAULT_FILE_ACTIVITY_TRAINING_CSV))
    parser.add_argument("--model", default=str(DEFAULT_FILE_ACTIVITY_MODEL_PATH))
    parser.add_argument("--preprocessor", default=str(DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH))
    parser.add_argument("--features", default=str(DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH))
    parser.add_argument("--threshold-report", default=str(DEFAULT_FILE_ACTIVITY_THRESHOLD_REPORT_PATH))
    parser.add_argument("--evaluation", default=str(DEFAULT_FILE_ACTIVITY_EVALUATION_PATH))
    args = parser.parse_args()

    report = evaluate_file_activity_model(
        args.input,
        args.model,
        args.preprocessor,
        args.features,
        args.threshold_report,
        args.evaluation,
    )
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
