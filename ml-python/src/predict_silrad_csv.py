from __future__ import annotations

import argparse
import json
from pathlib import Path

import joblib

from features import (
    CLASS_COLUMN,
    DEFAULT_FEATURE_COLUMNS_PATH,
    DEFAULT_METADATA_PATH,
    DEFAULT_MODEL_PATH,
    DEFAULT_PREPROCESSOR_PATH,
)
from load_dataset import load_silrad_csv


def load_recommended_threshold(metadata_path: str | Path = DEFAULT_METADATA_PATH) -> float:
    path = Path(metadata_path)
    if not path.exists():
        return 0.5

    metadata = json.loads(path.read_text(encoding="utf-8"))
    return float(metadata.get("recommended_threshold", 0.5))


def predict_silrad_csv(
    input_csv: str | Path,
    model_path: str | Path = DEFAULT_MODEL_PATH,
    preprocessor_path: str | Path = DEFAULT_PREPROCESSOR_PATH,
    feature_columns_path: str | Path = DEFAULT_FEATURE_COLUMNS_PATH,
    metadata_path: str | Path = DEFAULT_METADATA_PATH,
) -> list[dict[str, object]]:
    model = joblib.load(model_path)
    preprocessor = joblib.load(preprocessor_path)
    threshold = load_recommended_threshold(metadata_path)

    from features import load_feature_columns

    preprocessor.feature_columns = load_feature_columns(feature_columns_path)
    data = load_silrad_csv(input_csv, require_label=False)
    if CLASS_COLUMN in data.columns:
        data = data.drop(columns=[CLASS_COLUMN])

    features = preprocessor.transform(data)
    predictions = model.predict(features)
    probabilities = model.predict_proba(features)[:, 1] if hasattr(model, "predict_proba") else [0.0] * len(predictions)

    results: list[dict[str, object]] = []
    for index, (predicted_class, probability) in enumerate(zip(predictions, probabilities)):
        decision = "warn" if probability >= threshold else "allow"
        results.append(
            {
                "row_index": index,
                "predicted_class": int(predicted_class),
                "ransomware_probability": float(probability),
                "threshold": threshold,
                "decision": decision,
            }
        )

    return results


def main() -> None:
    parser = argparse.ArgumentParser(description="Predict SILRAD rows with the saved RandomForest model.")
    parser.add_argument("--input", required=True, help="Path to a local SILRAD-format CSV.")
    parser.add_argument("--model", default=str(DEFAULT_MODEL_PATH), help="Path to silrad_random_forest.joblib.")
    parser.add_argument("--preprocessor", default=str(DEFAULT_PREPROCESSOR_PATH), help="Path to silrad_preprocessor.joblib.")
    parser.add_argument("--features", default=str(DEFAULT_FEATURE_COLUMNS_PATH), help="Path to silrad_feature_columns.json.")
    parser.add_argument("--metadata", default=str(DEFAULT_METADATA_PATH), help="Path to model_metadata.json.")
    args = parser.parse_args()

    results = predict_silrad_csv(args.input, args.model, args.preprocessor, args.features, args.metadata)
    for row in results[:20]:
        print(
            f"{row['row_index']},"
            f"{row['predicted_class']},"
            f"{row['ransomware_probability']:.6f},"
            f"{row['threshold']:.2f},"
            f"{row['decision']}"
        )


if __name__ == "__main__":
    main()
