from __future__ import annotations

import json
from pathlib import Path

CLASS_COLUMN = "class"

REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_SILRAD_DIR = REPO_ROOT / "SILRAD-dataset-SILRAD-1.0"
DEFAULT_TRAIN_FILE = DEFAULT_SILRAD_DIR / "fasttext-trainmodel.csv"
DEFAULT_TEST_FILE = DEFAULT_SILRAD_DIR / "fasttext-testmodel.csv"
DEFAULT_ALL_FILE = DEFAULT_SILRAD_DIR / "fasttext-all-nofamily.csv"

DEFAULT_MODEL_DIR = REPO_ROOT / "ml-python" / "models"
DEFAULT_REPORT_DIR = REPO_ROOT / "ml-python" / "reports"
DEFAULT_MODEL_PATH = DEFAULT_MODEL_DIR / "silrad_random_forest.joblib"
DEFAULT_PREPROCESSOR_PATH = DEFAULT_MODEL_DIR / "silrad_preprocessor.joblib"
DEFAULT_FEATURE_COLUMNS_PATH = DEFAULT_MODEL_DIR / "silrad_feature_columns.json"
DEFAULT_METADATA_PATH = DEFAULT_MODEL_DIR / "model_metadata.json"
DEFAULT_THRESHOLD_REPORT_PATH = DEFAULT_REPORT_DIR / "threshold_evaluation.csv"

DEFAULT_FILE_ACTIVITY_TRAINING_CSV = REPO_ROOT / "logs" / "training" / "file_activity_training_windows.csv"
DEFAULT_FILE_ACTIVITY_HOLDOUT_CSV = REPO_ROOT / "logs" / "holdout" / "file_activity_holdout.csv"
DEFAULT_FILE_ACTIVITY_MODEL_PATH = DEFAULT_MODEL_DIR / "file_activity_window_model.joblib"
DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH = DEFAULT_MODEL_DIR / "file_activity_window_preprocessor.joblib"
DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH = DEFAULT_MODEL_DIR / "file_activity_window_feature_columns.json"
DEFAULT_FILE_ACTIVITY_METADATA_PATH = DEFAULT_MODEL_DIR / "file_activity_model_metadata.json"
DEFAULT_FILE_ACTIVITY_METRICS_PATH = DEFAULT_REPORT_DIR / "file_activity_model_metrics.json"
DEFAULT_FILE_ACTIVITY_THRESHOLD_REPORT_PATH = DEFAULT_REPORT_DIR / "file_activity_threshold_evaluation.csv"
DEFAULT_FILE_ACTIVITY_EVALUATION_PATH = DEFAULT_REPORT_DIR / "file_activity_model_evaluation.json"
DEFAULT_FILE_ACTIVITY_HOLDOUT_REPORT_PATH = REPO_ROOT / "logs" / "file_activity_model_holdout_report.json"

FILE_ACTIVITY_FEATURE_COLUMNS = [
    "window_seconds",
    "file_create_count",
    "file_change_count",
    "file_delete_count",
    "file_rename_count",
    "total_file_events",
    "unique_extensions_count",
    "unique_directories_count",
    "estimated_write_intensity",
    "process_count_started",
    "encrypted_extension_count",
    "encrypted_extension_ratio",
    "high_entropy_write_indicator",
    "extension_change_count",
    "extension_change_ratio",
    "rapid_content_rewrite_count",
    "created_encrypted_file_count",
    "original_to_encrypted_rename_count",
]

CLASS_MAPPING = {
    "0": "goodware",
    "1": "ransomware",
}


def split_features_and_label_columns(columns: list[str]) -> tuple[list[str], str]:
    if CLASS_COLUMN not in columns:
        raise ValueError(f"SILRAD CSV must contain a '{CLASS_COLUMN}' column for training/evaluation.")

    return [column for column in columns if column != CLASS_COLUMN], CLASS_COLUMN


def save_feature_columns(feature_columns: list[str], path: str | Path = DEFAULT_FEATURE_COLUMNS_PATH) -> Path:
    output_path = Path(path)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(feature_columns, indent=2), encoding="utf-8")
    return output_path


def load_feature_columns(path: str | Path = DEFAULT_FEATURE_COLUMNS_PATH) -> list[str]:
    input_path = Path(path)
    data = json.loads(input_path.read_text(encoding="utf-8"))
    if not isinstance(data, list) or not all(isinstance(column, str) for column in data):
        raise ValueError(f"Feature columns file must contain a JSON array of strings: {input_path}")

    return data
