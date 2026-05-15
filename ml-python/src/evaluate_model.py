from __future__ import annotations

import argparse
import json
from pathlib import Path

import joblib
import pandas as pd
from sklearn.metrics import (
    accuracy_score,
    classification_report,
    confusion_matrix,
    f1_score,
    precision_score,
    recall_score,
    roc_auc_score,
)

from features import (
    DEFAULT_METADATA_PATH,
    DEFAULT_MODEL_PATH,
    DEFAULT_PREPROCESSOR_PATH,
    DEFAULT_TEST_FILE,
    DEFAULT_THRESHOLD_REPORT_PATH,
    load_feature_columns,
)
from load_dataset import load_silrad_csv
from preprocess import prepare_labels

THRESHOLDS = [0.10, 0.20, 0.30, 0.40, 0.50, 0.60, 0.70]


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


def choose_recommended_threshold(threshold_metrics: list[dict[str, object]]) -> tuple[float, str]:
    candidates = [row for row in threshold_metrics if float(row["recall"]) >= 0.85]
    if candidates:
        best = min(
            candidates,
            key=lambda row: (
                float(row["false_positive_rate"]),
                -float(row["f1_score"]),
                -float(row["recall"]),
            ),
        )
        reason = (
            "Selected the lowest false-positive-rate threshold that keeps ransomware recall "
            "at or above 0.85 among the tested thresholds."
        )
        return float(best["threshold"]), reason

    best = max(
        threshold_metrics,
        key=lambda row: (
            float(row["recall"]),
            float(row["f1_score"]),
            -float(row["false_positive_rate"]),
        ),
    )
    reason = (
        "No tested threshold reached ransomware recall >= 0.85; selected the threshold with "
        "the highest recall, using F1-score and false-positive-rate as tie breakers."
    )
    return float(best["threshold"]), reason


def write_threshold_report(threshold_metrics: list[dict[str, object]], output_path: str | Path) -> Path:
    path = Path(output_path)
    path.parent.mkdir(parents=True, exist_ok=True)
    rows = []
    for row in threshold_metrics:
        rows.append(
            {
                **row,
                "confusion_matrix": json.dumps(row["confusion_matrix"]),
            }
        )
    pd.DataFrame(rows).to_csv(path, index=False)
    return path


def update_metadata(
    metadata_path: str | Path,
    recommended_threshold: float,
    threshold_reason: str,
    threshold_report_path: str | Path,
) -> None:
    path = Path(metadata_path)
    metadata = {}
    if path.exists():
        metadata = json.loads(path.read_text(encoding="utf-8"))

    metadata["recommended_threshold"] = recommended_threshold
    metadata["recommended_threshold_reason"] = threshold_reason
    metadata["threshold_report_path"] = str(Path(threshold_report_path))
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(metadata, indent=2), encoding="utf-8")


def evaluate_model(
    model_path: str | Path = DEFAULT_MODEL_PATH,
    preprocessor_path: str | Path = DEFAULT_PREPROCESSOR_PATH,
    feature_columns_path: str | Path | None = None,
    input_csv: str | Path = DEFAULT_TEST_FILE,
    threshold_report_path: str | Path = DEFAULT_THRESHOLD_REPORT_PATH,
    metadata_path: str | Path = DEFAULT_METADATA_PATH,
) -> dict[str, object]:
    model = joblib.load(model_path)
    preprocessor = joblib.load(preprocessor_path)
    feature_columns = load_feature_columns(feature_columns_path or Path(model_path).with_name("silrad_feature_columns.json"))

    data = load_silrad_csv(input_csv, require_label=True)
    labels = prepare_labels(data)
    data = data.loc[labels.index]
    preprocessor.feature_columns = feature_columns
    features = preprocessor.transform(data)

    predictions = model.predict(features)
    metrics: dict[str, object] = {
        "accuracy": accuracy_score(labels, predictions),
        "precision": precision_score(labels, predictions, zero_division=0),
        "recall": recall_score(labels, predictions, zero_division=0),
        "f1_score": f1_score(labels, predictions, zero_division=0),
        "confusion_matrix": confusion_matrix(labels, predictions, labels=[0, 1]).tolist(),
        "classification_report": classification_report(labels, predictions, zero_division=0),
    }

    if hasattr(model, "predict_proba"):
        probabilities = model.predict_proba(features)
        if probabilities.shape[1] > 1 and labels.nunique() > 1:
            ransomware_probabilities = probabilities[:, 1]
            metrics["roc_auc"] = roc_auc_score(labels, ransomware_probabilities)
            threshold_metrics = [
                metrics_at_threshold(labels, ransomware_probabilities, threshold)
                for threshold in THRESHOLDS
            ]
            report_path = write_threshold_report(threshold_metrics, threshold_report_path)
            recommended_threshold, threshold_reason = choose_recommended_threshold(threshold_metrics)
            update_metadata(metadata_path, recommended_threshold, threshold_reason, report_path)

            metrics["threshold_evaluation"] = threshold_metrics
            metrics["threshold_report_path"] = str(report_path)
            metrics["recommended_threshold"] = recommended_threshold
            metrics["recommended_threshold_reason"] = threshold_reason

    return metrics


def main() -> None:
    parser = argparse.ArgumentParser(description="Evaluate a trained SILRAD joblib model on a local CSV.")
    parser.add_argument("--model", default=str(DEFAULT_MODEL_PATH), help="Path to silrad_random_forest.joblib.")
    parser.add_argument("--preprocessor", default=str(DEFAULT_PREPROCESSOR_PATH), help="Path to silrad_preprocessor.joblib.")
    parser.add_argument("--features", default=None, help="Path to silrad_feature_columns.json.")
    parser.add_argument("--input", default=str(DEFAULT_TEST_FILE), help="Path to the local SILRAD test CSV.")
    parser.add_argument("--threshold-report", default=str(DEFAULT_THRESHOLD_REPORT_PATH), help="Path to threshold evaluation CSV output.")
    parser.add_argument("--metadata", default=str(DEFAULT_METADATA_PATH), help="Path to model_metadata.json to update.")
    args = parser.parse_args()

    metrics = evaluate_model(
        args.model,
        args.preprocessor,
        args.features,
        args.input,
        args.threshold_report,
        args.metadata,
    )
    print(json.dumps(metrics, indent=2))
    if "recommended_threshold" in metrics:
        print(
            "Best threshold: "
            f"{metrics['recommended_threshold']} - {metrics['recommended_threshold_reason']}"
        )


if __name__ == "__main__":
    main()
