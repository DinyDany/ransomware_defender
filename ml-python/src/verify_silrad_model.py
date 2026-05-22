from __future__ import annotations

import argparse
import json
import statistics
import sys
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import joblib
import pandas as pd
from sklearn.metrics import (
    accuracy_score,
    confusion_matrix,
    f1_score,
    precision_score,
    recall_score,
    roc_auc_score,
)

SRC_DIR = Path(__file__).resolve().parent
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from features import (  # noqa: E402
    DEFAULT_ALL_FILE,
    DEFAULT_FEATURE_COLUMNS_PATH,
    DEFAULT_METADATA_PATH,
    DEFAULT_MODEL_PATH,
    DEFAULT_PREPROCESSOR_PATH,
    DEFAULT_TEST_FILE,
    DEFAULT_TRAIN_FILE,
    load_feature_columns,
)
from predict_silrad_csv import load_recommended_threshold  # noqa: E402

LABEL_CANDIDATES = ("class", "label", "target", "classlabels")


@dataclass
class ArtifactStatus:
    model_loaded: bool
    model_path: str
    preprocessor_path: str
    feature_columns_path: str
    model_path_exists: bool
    preprocessor_path_exists: bool
    feature_columns_path_exists: bool
    feature_count: int
    model_type: str
    load_error: str | None


def detect_label_column(data: pd.DataFrame, explicit: str | None) -> str:
    if explicit:
        if explicit not in data.columns:
            raise ValueError(f"Explicit class column was not found in CSV: {explicit}")
        return explicit

    matches = [candidate for candidate in LABEL_CANDIDATES if candidate in data.columns]
    if len(matches) == 1:
        return matches[0]
    if not matches:
        raise ValueError(
            "Could not detect class label column. Expected one of: "
            + ", ".join(LABEL_CANDIDATES)
        )
    raise ValueError(
        "Multiple possible class label columns found: "
        + ", ".join(matches)
        + ". Re-run with --class-column."
    )


def load_artifacts(
    model_path: Path,
    preprocessor_path: Path,
    feature_columns_path: Path,
) -> tuple[Any | None, Any | None, list[str], ArtifactStatus]:
    model = None
    preprocessor = None
    feature_columns: list[str] = []
    load_error = None
    try:
        model = joblib.load(model_path)
        preprocessor = joblib.load(preprocessor_path)
        feature_columns = load_feature_columns(feature_columns_path)
        if hasattr(preprocessor, "feature_columns"):
            preprocessor.feature_columns = feature_columns
    except Exception as exc:  # Report, do not hide load problems.
        load_error = str(exc)
        model = None
        preprocessor = None
        feature_columns = []

    return model, preprocessor, feature_columns, ArtifactStatus(
        model_loaded=model is not None and preprocessor is not None and bool(feature_columns),
        model_path=str(model_path),
        preprocessor_path=str(preprocessor_path),
        feature_columns_path=str(feature_columns_path),
        model_path_exists=model_path.exists(),
        preprocessor_path_exists=preprocessor_path.exists(),
        feature_columns_path_exists=feature_columns_path.exists(),
        feature_count=len(feature_columns),
        model_type=type(model).__name__ if model is not None else "unloaded",
        load_error=load_error,
    )


def normalize_labels(series: pd.Series) -> pd.Series:
    labels = pd.to_numeric(series, errors="coerce")
    labels = labels.dropna().astype(int)
    if not labels.isin([0, 1]).all():
        raise ValueError("Class labels must normalize to 0=goodware and 1=ransomware.")
    return labels


def feature_compatibility(
    data: pd.DataFrame,
    label_column: str,
    feature_columns: list[str],
) -> dict[str, Any]:
    csv_feature_columns = [column for column in data.columns if column != label_column]
    missing = [column for column in feature_columns if column not in csv_feature_columns]
    extra = [column for column in csv_feature_columns if column not in feature_columns]
    order_matches = csv_feature_columns[: len(feature_columns)] == feature_columns
    reordered = not order_matches and not missing
    nan_ratio = {
        column: float(data[column].isna().mean())
        for column in csv_feature_columns
    }
    numeric_conversion_failures: dict[str, int] = {}
    for column in csv_feature_columns:
        converted = pd.to_numeric(data[column], errors="coerce")
        original_non_null = data[column].notna()
        failures = int((original_non_null & converted.isna()).sum())
        if failures > 0:
            numeric_conversion_failures[column] = failures

    non_zero_counts = []
    for column in feature_columns:
        if column not in data.columns:
            continue
        converted = pd.to_numeric(data[column], errors="coerce").fillna(0)
        non_zero_counts.append(int((converted != 0).sum()))

    return {
        "feature_compatibility_ok": not missing,
        "csv_feature_count": len(csv_feature_columns),
        "artifact_feature_count": len(feature_columns),
        "missing_feature_columns": missing,
        "extra_feature_columns": extra,
        "order_matches": order_matches,
        "reordered_columns": reordered,
        "zero_filled_columns": missing,
        "nan_ratio_by_column": nan_ratio,
        "numeric_conversion_failures": numeric_conversion_failures,
        "non_zero_feature_count_min": min(non_zero_counts) if non_zero_counts else 0,
        "non_zero_feature_count_max": max(non_zero_counts) if non_zero_counts else 0,
        "non_zero_feature_count_mean": (
            sum(non_zero_counts) / len(non_zero_counts) if non_zero_counts else 0
        ),
    }


def probability_stats(values: list[float]) -> dict[str, float | None]:
    if not values:
        return {"min": None, "max": None, "mean": None, "median": None}
    return {
        "min": min(values),
        "max": max(values),
        "mean": sum(values) / len(values),
        "median": statistics.median(values),
    }


def row_samples(
    data: pd.DataFrame,
    labels: pd.Series,
    probabilities: list[float],
    predictions: list[int],
    kind: str,
    limit: int = 10,
) -> list[dict[str, Any]]:
    rows: list[tuple[int, float]] = list(enumerate(probabilities))
    if kind == "high":
        selected = sorted(rows, key=lambda item: item[1], reverse=True)[:limit]
    elif kind == "low":
        selected = sorted(rows, key=lambda item: item[1])[:limit]
    elif kind == "false_positive":
        selected = [
            (index, probability)
            for index, probability in rows
            if labels.iloc[index] == 0 and predictions[index] == 1
        ][:limit]
    elif kind == "false_negative":
        selected = [
            (index, probability)
            for index, probability in rows
            if labels.iloc[index] == 1 and predictions[index] == 0
        ][:limit]
    else:
        selected = []

    samples = []
    for index, probability in selected:
        row = data.iloc[index]
        samples.append(
            {
                "row_index": int(index),
                "class": int(labels.iloc[index]),
                "predicted_class": int(predictions[index]),
                "ransomware_probability": float(probability),
                "event.code": row.get("event.code"),
                "Image": row.get("Image"),
                "CommandLine": row.get("CommandLine"),
                "TargetObject": row.get("TargetObject"),
                "task": row.get("task"),
            }
        )
    return samples


def event_code_distribution(data: pd.DataFrame, labels: pd.Series | None = None) -> dict[str, Any]:
    if "event.code" not in data.columns:
        return {}

    event_codes = data["event.code"].astype(str)
    result: dict[str, Any] = {
        "all": event_codes.value_counts().sort_index().to_dict()
    }
    if labels is not None:
        for label_value, name in ((0, "benign"), (1, "ransomware")):
            subset = event_codes[labels == label_value]
            result[name] = subset.value_counts().sort_index().to_dict()
    return result


def feature_distribution_summary(data: pd.DataFrame, labels: pd.Series, feature_columns: list[str]) -> dict[str, Any]:
    summary: dict[str, Any] = {}
    aligned = data.copy()
    for column in feature_columns:
        if column not in aligned.columns:
            aligned[column] = 0
    for label_value, name in ((0, "benign"), (1, "ransomware")):
        subset = aligned.loc[labels == label_value, feature_columns]
        non_zero = {}
        for column in feature_columns:
            converted = pd.to_numeric(subset[column], errors="coerce").fillna(0)
            non_zero[column] = int((converted != 0).sum())
        summary[name] = {
            "rows": int(len(subset)),
            "top_non_zero_features": sorted(
                non_zero.items(),
                key=lambda item: item[1],
                reverse=True,
            )[:20],
        }
    return summary


def verify(args: argparse.Namespace) -> dict[str, Any]:
    output_dir = Path(args.output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)

    model_path = Path(args.model)
    preprocessor_path = Path(args.preprocessor)
    feature_columns_path = Path(args.features)
    train_csv = Path(args.train_csv)
    test_csv = Path(args.test_csv)
    all_csv = Path(args.all_csv)

    model, preprocessor, feature_columns, artifact_status = load_artifacts(
        model_path,
        preprocessor_path,
        feature_columns_path,
    )

    test_data = pd.read_csv(test_csv)
    label_column = detect_label_column(test_data, args.class_column)
    labels = normalize_labels(test_data[label_column])
    test_data = test_data.loc[labels.index].reset_index(drop=True)
    labels = labels.reset_index(drop=True)

    train_rows = int(len(pd.read_csv(train_csv))) if train_csv.exists() else None
    compatibility = feature_compatibility(test_data, label_column, feature_columns)

    threshold = load_recommended_threshold(args.metadata)
    predictions: list[int] = []
    probabilities: list[float] = []
    metrics: dict[str, Any] = {}
    if artifact_status.model_loaded:
        frame = test_data.copy()
        for column in feature_columns:
            if column not in frame.columns:
                frame[column] = 0
        transformed = preprocessor.transform(frame)
        if hasattr(model, "predict_proba"):
            probabilities = [float(value) for value in model.predict_proba(transformed)[:, 1]]
        else:
            probabilities = [float(value) for value in model.predict(transformed)]
        predictions = [1 if probability >= threshold else 0 for probability in probabilities]
        matrix = confusion_matrix(labels, predictions, labels=[0, 1])
        metrics = {
            "accuracy": accuracy_score(labels, predictions),
            "precision": precision_score(labels, predictions, zero_division=0),
            "recall": recall_score(labels, predictions, zero_division=0),
            "f1_score": f1_score(labels, predictions, zero_division=0),
            "confusion_matrix": matrix.tolist(),
        }
        if labels.nunique() > 1 and len(set(probabilities)) > 1:
            metrics["roc_auc"] = roc_auc_score(labels, probabilities)

    predictions_path = output_dir / "silrad_model_verification_predictions.csv"
    prediction_rows = pd.DataFrame(
        {
            "row_index": list(range(len(test_data))),
            "class": labels.tolist(),
            "ransomware_probability": probabilities if probabilities else [None] * len(test_data),
            "predicted_class": predictions if predictions else [None] * len(test_data),
            "threshold": [threshold] * len(test_data),
        }
    )
    prediction_rows.to_csv(predictions_path, index=False)

    ransomware_probs = [probabilities[i] for i in range(len(labels)) if labels.iloc[i] == 1] if probabilities else []
    benign_probs = [probabilities[i] for i in range(len(labels)) if labels.iloc[i] == 0] if probabilities else []
    all_data = pd.read_csv(all_csv) if all_csv.exists() else pd.DataFrame()
    report = {
        **asdict(artifact_status),
        "using_mock_model": False,
        "train_csv_path": str(train_csv),
        "test_csv_path": str(test_csv),
        "all_csv_path": str(all_csv) if all_csv.exists() else None,
        "train_rows": train_rows,
        "test_rows": int(len(test_data)),
        "class_column": label_column,
        "class_distribution": labels.value_counts().sort_index().to_dict(),
        "threshold": threshold,
        **metrics,
        "ransomware_probability_stats": probability_stats(ransomware_probs),
        "benign_probability_stats": probability_stats(benign_probs),
        "sample_high_probability_rows": row_samples(test_data, labels, probabilities, predictions, "high"),
        "sample_low_probability_rows": row_samples(test_data, labels, probabilities, predictions, "low"),
        "false_positive_samples": row_samples(test_data, labels, probabilities, predictions, "false_positive"),
        "false_negative_samples": row_samples(test_data, labels, probabilities, predictions, "false_negative"),
        "feature_compatibility": compatibility,
        "feature_compatibility_ok": compatibility["feature_compatibility_ok"],
        "missing_feature_columns": compatibility["missing_feature_columns"],
        "extra_feature_columns": compatibility["extra_feature_columns"],
        "reordered_columns": compatibility["reordered_columns"],
        "zero_filled_columns": compatibility["zero_filled_columns"],
        "expected_feature_columns": feature_columns,
        "event_code_distribution_silrad": event_code_distribution(test_data, labels),
        "all_csv_event_code_distribution": event_code_distribution(all_data) if not all_data.empty else {},
        "feature_distribution_summary": feature_distribution_summary(test_data, labels, feature_columns)
        if feature_columns
        else {},
        "predictions_csv_path": str(predictions_path),
    }

    report_path = output_dir / "silrad_model_verification_report.json"
    report_path.write_text(json.dumps(report, indent=2, default=str), encoding="utf-8")

    summary_path = output_dir / "silrad_model_verification_summary.md"
    summary_path.write_text(render_summary(report), encoding="utf-8")
    return report


def render_summary(report: dict[str, Any]) -> str:
    lines = [
        "# SILRAD Model Verification Summary",
        "",
        f"- Model loaded: {report.get('model_loaded')}",
        f"- Model type: {report.get('model_type')}",
        f"- Feature count: {report.get('feature_count')}",
        f"- Feature compatibility OK: {report.get('feature_compatibility_ok')}",
        f"- Test rows: {report.get('test_rows')}",
        f"- Threshold: {report.get('threshold')}",
        f"- Accuracy: {report.get('accuracy', 'n/a')}",
        f"- Precision: {report.get('precision', 'n/a')}",
        f"- Recall: {report.get('recall', 'n/a')}",
        f"- F1-score: {report.get('f1_score', 'n/a')}",
        f"- ROC AUC: {report.get('roc_auc', 'n/a')}",
        "",
        "## Feature Compatibility",
        "",
        f"- Missing feature columns: {report.get('missing_feature_columns')}",
        f"- Extra feature columns: {report.get('extra_feature_columns')}",
        f"- Reordered columns: {report.get('reordered_columns')}",
        "",
        "## Probability Stats",
        "",
        f"- Ransomware probability stats: {report.get('ransomware_probability_stats')}",
        f"- Benign probability stats: {report.get('benign_probability_stats')}",
        "",
    ]
    if report.get("load_error"):
        lines.extend(["## Load Error", "", str(report["load_error"]), ""])
    return "\n".join(lines)


def main() -> None:
    parser = argparse.ArgumentParser(description="Verify saved SILRAD model artifacts against local SILRAD CSV files.")
    parser.add_argument("--train-csv", default=str(DEFAULT_TRAIN_FILE))
    parser.add_argument("--test-csv", default=str(DEFAULT_TEST_FILE))
    parser.add_argument("--all-csv", default=str(DEFAULT_ALL_FILE))
    parser.add_argument("--model", default=str(DEFAULT_MODEL_PATH))
    parser.add_argument("--preprocessor", default=str(DEFAULT_PREPROCESSOR_PATH))
    parser.add_argument("--features", default=str(DEFAULT_FEATURE_COLUMNS_PATH))
    parser.add_argument("--metadata", default=str(DEFAULT_METADATA_PATH))
    parser.add_argument("--class-column", default=None)
    parser.add_argument("--output-dir", default=str(Path(__file__).resolve().parents[2] / "logs" / "silrad_verification"))
    args = parser.parse_args()

    report = verify(args)
    print(json.dumps({
        "model_loaded": report["model_loaded"],
        "feature_compatibility_ok": report["feature_compatibility_ok"],
        "accuracy": report.get("accuracy"),
        "precision": report.get("precision"),
        "recall": report.get("recall"),
        "f1_score": report.get("f1_score"),
        "output_dir": args.output_dir,
    }, indent=2))


if __name__ == "__main__":
    main()
