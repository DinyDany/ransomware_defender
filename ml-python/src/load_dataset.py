from __future__ import annotations

import argparse
from pathlib import Path

import pandas as pd

from features import CLASS_COLUMN, DEFAULT_ALL_FILE, DEFAULT_TEST_FILE, DEFAULT_TRAIN_FILE


def load_silrad_csv(csv_path: str | Path, require_label: bool = False) -> pd.DataFrame:
    path = Path(csv_path)
    if not path.exists():
        raise FileNotFoundError(f"SILRAD CSV was not found: {path}")

    data = pd.read_csv(path)
    if require_label and CLASS_COLUMN not in data.columns:
        raise ValueError(
            f"SILRAD CSV '{path}' does not contain the required '{CLASS_COLUMN}' column. "
            "Training and evaluation need class labels where 0=goodware and 1=ransomware."
        )

    return data


def main() -> None:
    parser = argparse.ArgumentParser(description="Validate and preview a local SILRAD-format CSV.")
    parser.add_argument("--input", default=str(DEFAULT_TRAIN_FILE), help="Path to a local SILRAD CSV file.")
    parser.add_argument("--require-label", action="store_true", help="Require the class column.")
    parser.add_argument("--show-defaults", action="store_true", help="Print the default SILRAD file paths.")
    args = parser.parse_args()

    if args.show_defaults:
        print(f"train: {DEFAULT_TRAIN_FILE}")
        print(f"test:  {DEFAULT_TEST_FILE}")
        print(f"all:   {DEFAULT_ALL_FILE}")

    data = load_silrad_csv(args.input, require_label=args.require_label)
    print(f"Loaded rows: {len(data)}")
    print(f"Loaded columns: {len(data.columns)}")
    print(f"Contains class column: {CLASS_COLUMN in data.columns}")
    print(data.head().to_string(index=False))


if __name__ == "__main__":
    main()
