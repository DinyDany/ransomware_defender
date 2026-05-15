from __future__ import annotations

import argparse
from pathlib import Path

import pandas as pd

from features import CLASS_COLUMN

SILRAD_DUMMY_COLUMNS = [
    "event.code",
    "CallTrace",
    "CommandLine",
    "Company",
    "CurrentDirectory",
    "Description",
    "Details",
    "EventType",
    "GrantedAccess",
    "Image",
    "ImageLoaded",
    "IntegrityLevel",
    "IsExecutable",
    "OriginalFileName",
    "ParentCommandLine",
    "ParentImage",
    "ParentProcessGuid",
    "ParentProcessId",
    "ParentUser",
    "ProcessGuid",
    "ProcessId",
    "Product",
    "RuleName",
    "Signature",
    "SignatureStatus",
    "Signed",
    "SourceThreadId",
    "SourceUser",
    "TargetImage",
    "TargetObject",
    "TargetProcessGUID",
    "TargetProcessId",
    "TargetUser",
    "TerminalSessionId",
    "User",
    "task",
    CLASS_COLUMN,
]


def generate_dummy_csv(output_path: str | Path) -> Path:
    rows = []
    for index in range(20):
        label = 0 if index < 10 else 1
        event_code = 1 if index % 3 == 0 else 11 if index % 3 == 1 else 13
        base = 0.05 * index if label == 0 else 1.0 + (0.08 * index)
        row = []
        for column in SILRAD_DUMMY_COLUMNS:
            if column == CLASS_COLUMN:
                row.append(label)
            elif column == "event.code":
                row.append(event_code)
            elif column in {"ProcessId", "ParentProcessId", "TargetProcessId", "TerminalSessionId", "SourceThreadId"}:
                row.append(index + (1000 if label == 1 else 100))
            else:
                row.append(round(base, 6))
        rows.append(row)

    path = Path(output_path)
    path.parent.mkdir(parents=True, exist_ok=True)
    pd.DataFrame(rows, columns=SILRAD_DUMMY_COLUMNS).to_csv(path, index=False)
    return path


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate a local SILRAD-format dummy training CSV.")
    parser.add_argument("--output", default="data/dummy.csv", help="Output CSV path.")
    args = parser.parse_args()

    path = generate_dummy_csv(args.output)
    print(f"Wrote dummy SILRAD training CSV: {path}")


if __name__ == "__main__":
    main()
