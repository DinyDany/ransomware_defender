from __future__ import annotations

import argparse
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np
import pandas as pd

from features import CLASS_COLUMN, DEFAULT_TRAIN_FILE, split_features_and_label_columns
from load_dataset import load_silrad_csv


@dataclass
class SilradPreprocessor:
    feature_columns: list[str]
    categorical_maps: dict[str, dict[str, int]] = field(default_factory=dict)

    def fit(self, data: pd.DataFrame) -> "SilradPreprocessor":
        for column in self.feature_columns:
            converted = pd.to_numeric(data[column], errors="coerce")
            non_null_count = data[column].notna().sum()
            converted_count = converted.notna().sum()
            if non_null_count > 0 and converted_count == non_null_count:
                continue

            values = data[column].fillna("unknown").astype(str)
            categories = sorted(values.unique())
            self.categorical_maps[column] = {value: index + 1 for index, value in enumerate(categories)}
            print(f"[preprocess] encoded non-numeric column safely: {column}")

        return self

    def transform(self, data: pd.DataFrame) -> pd.DataFrame:
        aligned = data.copy()
        for column in self.feature_columns:
            if column not in aligned.columns:
                aligned[column] = 0

        transformed = pd.DataFrame(index=aligned.index)
        for column in self.feature_columns:
            if column in self.categorical_maps:
                mapping = self.categorical_maps[column]
                transformed[column] = (
                    aligned[column]
                    .fillna("unknown")
                    .astype(str)
                    .map(mapping)
                    .fillna(0)
                    .astype(float)
                )
                continue

            transformed[column] = pd.to_numeric(aligned[column], errors="coerce").replace([np.inf, -np.inf], np.nan).fillna(0)

        return transformed.astype(float)


def prepare_labels(data: pd.DataFrame) -> pd.Series:
    if CLASS_COLUMN not in data.columns:
        raise ValueError(f"Missing required label column: {CLASS_COLUMN}")

    labels = pd.to_numeric(data[CLASS_COLUMN], errors="coerce")
    labels = labels.dropna().astype(int)
    if not labels.isin([0, 1]).all():
        raise ValueError("The class column must contain only 0=goodware and 1=ransomware labels.")

    return labels


def fit_transform_training_data(data: pd.DataFrame) -> tuple[pd.DataFrame, pd.Series, SilradPreprocessor, list[str]]:
    feature_columns, _ = split_features_and_label_columns(list(data.columns))
    labels = prepare_labels(data)
    data = data.loc[labels.index]

    preprocessor = SilradPreprocessor(feature_columns).fit(data)
    features = preprocessor.transform(data)
    return features, labels, preprocessor, feature_columns


def main() -> None:
    parser = argparse.ArgumentParser(description="Preprocess a local SILRAD CSV into numeric model features.")
    parser.add_argument("--input", default=str(DEFAULT_TRAIN_FILE), help="Path to a local SILRAD CSV file.")
    args = parser.parse_args()

    data = load_silrad_csv(Path(args.input), require_label=True)
    features, labels, _, feature_columns = fit_transform_training_data(data)
    print(f"Prepared feature matrix: {features.shape[0]} rows x {features.shape[1]} columns")
    print(f"Feature columns: {len(feature_columns)}")
    print("Label distribution:")
    print(labels.value_counts().sort_index().to_string())


if __name__ == "__main__":
    main()
