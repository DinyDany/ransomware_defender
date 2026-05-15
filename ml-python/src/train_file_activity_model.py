from __future__ import annotations

import argparse
import json
from datetime import datetime, timezone
from pathlib import Path

import joblib
import pandas as pd
from sklearn.ensemble import RandomForestClassifier
from sklearn.impute import SimpleImputer
from sklearn.metrics import accuracy_score, confusion_matrix, f1_score, precision_score, recall_score, roc_auc_score
from sklearn.model_selection import GroupShuffleSplit, train_test_split
from sklearn.pipeline import Pipeline
from sklearn.preprocessing import StandardScaler

from features import (
    DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    DEFAULT_FILE_ACTIVITY_METADATA_PATH,
    DEFAULT_FILE_ACTIVITY_METRICS_PATH,
    DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    DEFAULT_FILE_ACTIVITY_TRAINING_CSV,
    FILE_ACTIVITY_FEATURE_COLUMNS,
    save_feature_columns,
)


def load_labeled_training_frame(path: str | Path) -> pd.DataFrame:
    input_path = Path(path)
    if not input_path.exists():
        raise FileNotFoundError(f"Training CSV not found: {input_path}")

    data = pd.read_csv(input_path)
    if "label" not in data.columns:
        raise ValueError("Training CSV must contain a 'label' column.")

    labeled = data[data["label"].notna()].copy()
    if labeled.empty:
        raise ValueError("Training CSV has no labeled rows. Run SafeSimulator data collection first.")

    for column in FILE_ACTIVITY_FEATURE_COLUMNS:
        if column not in labeled.columns:
            labeled[column] = 0
        labeled[column] = pd.to_numeric(labeled[column], errors="coerce").fillna(0)

    labels = pd.to_numeric(labeled["label"], errors="coerce")
    labeled = labeled[labels.notna()]
    labels = labels.loc[labeled.index].astype(int)
    if labels.nunique() < 2:
        raise ValueError("Training data must contain both benign (0) and suspicious (1) labels.")

    labeled["label"] = labels
    return labeled


def load_training_data(path: str | Path) -> tuple[pd.DataFrame, pd.Series]:
    labeled = load_labeled_training_frame(path)
    return labeled[FILE_ACTIVITY_FEATURE_COLUMNS], labeled["label"].astype(int)


def choose_group_column(labeled: pd.DataFrame) -> tuple[str | None, pd.Series | None, str, str | None]:
    for column, strategy in (
        ("run_id", "group_shuffle_split_by_run_id"),
        ("scenario", "group_shuffle_split_by_scenario"),
    ):
        if column in labeled.columns:
            groups = labeled[column].fillna("unknown").astype(str)
            usable = groups[groups.str.strip().ne("") & groups.ne("unknown")]
            if usable.nunique() >= 2:
                return column, groups, strategy, None

    return (
        None,
        None,
        "random_row_split_no_group_available",
        "No usable run_id or scenario groups were available; random row split may overestimate validation metrics.",
    )


def split_train_test(
    labeled: pd.DataFrame,
    test_size: float = 0.25,
    random_state: int = 42,
) -> tuple[pd.DataFrame, pd.DataFrame, pd.Series, pd.Series, dict[str, object]]:
    features = labeled[FILE_ACTIVITY_FEATURE_COLUMNS]
    labels = labeled["label"].astype(int)
    group_column, groups, split_strategy, warning = choose_group_column(labeled)

    if groups is not None:
        last_split: tuple[pd.DataFrame, pd.DataFrame, pd.Series, pd.Series] | None = None
        for seed in range(random_state, random_state + 50):
            splitter = GroupShuffleSplit(n_splits=1, test_size=test_size, random_state=seed)
            train_index, test_index = next(splitter.split(features, labels, groups))
            x_train = features.iloc[train_index]
            x_test = features.iloc[test_index]
            y_train = labels.iloc[train_index]
            y_test = labels.iloc[test_index]
            last_split = (x_train, x_test, y_train, y_test)
            if y_train.nunique() >= 2 and y_test.nunique() >= 2:
                train_groups = set(groups.iloc[train_index])
                test_groups = set(groups.iloc[test_index])
                metadata = {
                    "split_strategy": split_strategy,
                    "group_column": group_column,
                    "train_group_count": len(train_groups),
                    "test_group_count": len(test_groups),
                    "possible_leakage_warning": None,
                    "validation_notes": (
                        f"Validation is grouped by {group_column}; identical groups are kept out of both train and test."
                    ),
                }
                return x_train, x_test, y_train, y_test, metadata

        if last_split is not None:
            x_train, x_test, y_train, y_test = last_split
            train_groups = set(groups.loc[x_train.index])
            test_groups = set(groups.loc[x_test.index])
            warning = (
                f"Grouped split by {group_column} was used, but train/test class balance may be weak because the dataset is small."
            )
            metadata = {
                "split_strategy": split_strategy,
                "group_column": group_column,
                "train_group_count": len(train_groups),
                "test_group_count": len(test_groups),
                "possible_leakage_warning": warning,
                "validation_notes": warning,
            }
            return x_train, x_test, y_train, y_test, metadata

    stratify = labels if labels.value_counts().min() >= 2 else None
    x_train, x_test, y_train, y_test = train_test_split(
        features,
        labels,
        test_size=test_size,
        random_state=random_state,
        stratify=stratify,
    )
    metadata = {
        "split_strategy": split_strategy,
        "group_column": group_column,
        "train_group_count": 0,
        "test_group_count": 0,
        "possible_leakage_warning": warning,
        "validation_notes": warning or "Random row split was used.",
    }
    return x_train, x_test, y_train, y_test, metadata


def train_file_activity_model(
    input_csv: str | Path = DEFAULT_FILE_ACTIVITY_TRAINING_CSV,
    model_path: str | Path = DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    preprocessor_path: str | Path = DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    feature_columns_path: str | Path = DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    metrics_path: str | Path = DEFAULT_FILE_ACTIVITY_METRICS_PATH,
    metadata_path: str | Path = DEFAULT_FILE_ACTIVITY_METADATA_PATH,
) -> dict[str, object]:
    labeled = load_labeled_training_frame(input_csv)
    labels = labeled["label"].astype(int)
    x_train, x_test, y_train, y_test, split_metadata = split_train_test(labeled)

    preprocessor = Pipeline(
        steps=[
            ("imputer", SimpleImputer(strategy="median")),
            ("scaler", StandardScaler()),
        ]
    )
    x_train_prepared = preprocessor.fit_transform(x_train)
    x_test_prepared = preprocessor.transform(x_test)

    model = RandomForestClassifier(
        n_estimators=150,
        random_state=42,
        class_weight="balanced",
        n_jobs=1,
    )
    model.fit(x_train_prepared, y_train)

    predictions = model.predict(x_test_prepared)
    probabilities = model.predict_proba(x_test_prepared)[:, 1] if hasattr(model, "predict_proba") else predictions
    roc_auc = roc_auc_score(y_test, probabilities) if y_test.nunique() > 1 else 0.0

    metrics = {
        "model_name": "file_activity_window_model",
        "model_type": "RandomForestClassifier",
        "trained_at": datetime.now(timezone.utc).isoformat(),
        "total_rows": int(len(labeled)),
        "train_rows": int(len(x_train)),
        "test_rows": int(len(x_test)),
        "benign_rows": int((labels == 0).sum()),
        "suspicious_rows": int((labels == 1).sum()),
        **split_metadata,
        "class_distribution": {str(key): int(value) for key, value in labels.value_counts().sort_index().items()},
        "accuracy": accuracy_score(y_test, predictions),
        "precision": precision_score(y_test, predictions, zero_division=0),
        "recall": recall_score(y_test, predictions, zero_division=0),
        "f1_score": f1_score(y_test, predictions, zero_division=0),
        "confusion_matrix": confusion_matrix(y_test, predictions, labels=[0, 1]).tolist(),
        "roc_auc": roc_auc,
        "recommended_threshold": 0.5,
        "notes": (
            "Defensive file-activity-window prototype model trained from locally collected "
            "SafeSimulator/agent FeatureVector windows. Scenario names are not used as model features."
        ),
    }

    Path(model_path).parent.mkdir(parents=True, exist_ok=True)
    Path(preprocessor_path).parent.mkdir(parents=True, exist_ok=True)
    Path(metrics_path).parent.mkdir(parents=True, exist_ok=True)
    Path(metadata_path).parent.mkdir(parents=True, exist_ok=True)

    joblib.dump(model, model_path)
    joblib.dump(preprocessor, preprocessor_path)
    save_feature_columns(FILE_ACTIVITY_FEATURE_COLUMNS, feature_columns_path)
    Path(metrics_path).write_text(json.dumps(metrics, indent=2), encoding="utf-8")
    Path(metadata_path).write_text(json.dumps(metrics, indent=2), encoding="utf-8")
    return metrics


def main() -> None:
    parser = argparse.ArgumentParser(description="Train a defensive file-activity-window model from local labeled CSV windows.")
    parser.add_argument("--input", default=str(DEFAULT_FILE_ACTIVITY_TRAINING_CSV))
    parser.add_argument("--model", default=str(DEFAULT_FILE_ACTIVITY_MODEL_PATH))
    parser.add_argument("--preprocessor", default=str(DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH))
    parser.add_argument("--features", default=str(DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH))
    parser.add_argument("--metrics", default=str(DEFAULT_FILE_ACTIVITY_METRICS_PATH))
    parser.add_argument("--metadata", default=str(DEFAULT_FILE_ACTIVITY_METADATA_PATH))
    args = parser.parse_args()

    metrics = train_file_activity_model(args.input, args.model, args.preprocessor, args.features, args.metrics, args.metadata)
    print(json.dumps(metrics, indent=2))


if __name__ == "__main__":
    main()
