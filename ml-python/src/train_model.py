from __future__ import annotations

import argparse
import json
from datetime import datetime, timezone
from pathlib import Path

import joblib
from sklearn.ensemble import RandomForestClassifier
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score, precision_score, recall_score
from sklearn.model_selection import train_test_split

from features import (
    CLASS_MAPPING,
    DEFAULT_FEATURE_COLUMNS_PATH,
    DEFAULT_METADATA_PATH,
    DEFAULT_MODEL_DIR,
    DEFAULT_MODEL_PATH,
    DEFAULT_PREPROCESSOR_PATH,
    DEFAULT_TRAIN_FILE,
    save_feature_columns,
)
from load_dataset import load_silrad_csv
from preprocess import fit_transform_training_data


def train_random_forest(
    input_csv: str | Path = DEFAULT_TRAIN_FILE,
    output_dir: str | Path = DEFAULT_MODEL_DIR,
) -> dict[str, object]:
    data = load_silrad_csv(input_csv, require_label=True)
    features, labels, preprocessor, feature_columns = fit_transform_training_data(data)

    stratify = labels if labels.nunique() > 1 and labels.value_counts().min() >= 2 else None
    x_train, x_validation, y_train, y_validation = train_test_split(
        features,
        labels,
        test_size=0.2,
        random_state=42,
        stratify=stratify,
    )

    model = RandomForestClassifier(
        n_estimators=100,
        random_state=42,
        class_weight="balanced",
        n_jobs=1,
    )
    model.fit(x_train, y_train)

    predictions = model.predict(x_validation)
    metrics = {
        "accuracy": accuracy_score(y_validation, predictions),
        "precision": precision_score(y_validation, predictions, zero_division=0),
        "recall": recall_score(y_validation, predictions, zero_division=0),
        "f1": f1_score(y_validation, predictions, zero_division=0),
        "confusion_matrix": confusion_matrix(y_validation, predictions, labels=[0, 1]).tolist(),
    }

    output_path = Path(output_dir)
    output_path.mkdir(parents=True, exist_ok=True)

    model_path = output_path / DEFAULT_MODEL_PATH.name
    preprocessor_path = output_path / DEFAULT_PREPROCESSOR_PATH.name
    feature_columns_path = output_path / DEFAULT_FEATURE_COLUMNS_PATH.name
    metadata_path = output_path / DEFAULT_METADATA_PATH.name

    joblib.dump(model, model_path)
    joblib.dump(preprocessor, preprocessor_path)
    save_feature_columns(feature_columns, feature_columns_path)

    metadata = {
        "model_name": "silrad_random_forest",
        "model_type": "RandomForestClassifier",
        "trained_at": datetime.now(timezone.utc).isoformat(),
        "train_file": str(Path(input_csv)),
        "feature_count": len(feature_columns),
        "class_mapping": CLASS_MAPPING,
        "recommended_threshold": 0.5,
        "notes": "Defensive research prototype trained on local SILRAD CSV data. No malware is downloaded or executed.",
        "validation_metrics": metrics,
    }
    metadata_path.write_text(json.dumps(metadata, indent=2), encoding="utf-8")

    return {
        **metrics,
        "model_path": str(model_path),
        "preprocessor_path": str(preprocessor_path),
        "feature_columns_path": str(feature_columns_path),
        "metadata_path": str(metadata_path),
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="Train a SILRAD RandomForestClassifier from a local CSV.")
    parser.add_argument("--input", default=str(DEFAULT_TRAIN_FILE), help="Path to the local SILRAD train CSV.")
    parser.add_argument("--output-dir", default=str(DEFAULT_MODEL_DIR), help="Directory where model artifacts are written.")
    args = parser.parse_args()

    metrics = train_random_forest(args.input, args.output_dir)
    print(json.dumps(metrics, indent=2))


if __name__ == "__main__":
    main()
