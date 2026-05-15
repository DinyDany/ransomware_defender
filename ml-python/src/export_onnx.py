from __future__ import annotations

import argparse
from pathlib import Path

import joblib
from skl2onnx import convert_sklearn
from skl2onnx.common.data_types import FloatTensorType

from features import DEFAULT_FEATURE_COLUMNS_PATH, DEFAULT_MODEL_PATH, load_feature_columns


def export_to_onnx(
    model_path: str | Path,
    output_path: str | Path,
    feature_columns_path: str | Path = DEFAULT_FEATURE_COLUMNS_PATH,
) -> Path:
    model = joblib.load(model_path)
    feature_columns = load_feature_columns(feature_columns_path)
    initial_types = [("float_input", FloatTensorType([None, len(feature_columns)]))]
    onnx_model = convert_sklearn(model, initial_types=initial_types)

    path = Path(output_path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(onnx_model.SerializeToString())
    return path


def main() -> None:
    parser = argparse.ArgumentParser(description="Export a trained RandomForest joblib model to ONNX.")
    parser.add_argument("--model", default=str(DEFAULT_MODEL_PATH), help="Path to silrad_random_forest.joblib.")
    parser.add_argument("--features", default=str(DEFAULT_FEATURE_COLUMNS_PATH), help="Path to silrad_feature_columns.json.")
    parser.add_argument("--output", default="ml-python/models/silrad_random_forest.onnx", help="Output ONNX model path.")
    args = parser.parse_args()

    output_path = export_to_onnx(args.model, args.output, args.features)
    print(f"Exported ONNX model: {output_path}")


if __name__ == "__main__":
    main()
