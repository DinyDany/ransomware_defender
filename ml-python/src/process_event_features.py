"""Dataset-only SILRAD features; identifiers never enter the classifier."""
from __future__ import annotations

import hashlib
import json
import math
from collections import Counter, deque
from pathlib import Path
from typing import Iterable, Mapping

import pandas as pd

REPO_ROOT = Path(__file__).resolve().parents[2]
SCHEMA_PATH = REPO_ROOT / "config" / "silrad_process_events_v1.json"
SCHEMA = json.loads(SCHEMA_PATH.read_text(encoding="utf-8"))
REPRESENTATION = SCHEMA["representation"]
EVENT_CODES = tuple(SCHEMA["event_codes"])
WINDOW_EVENTS = SCHEMA["window_events"]
MIN_EVENTS = SCHEMA["min_events"]
STRIDE_EVENTS = SCHEMA["stride_events"]
SCHEMA_HASH = hashlib.sha256(
    f"{REPRESENTATION}|{','.join(map(str, EVENT_CODES))}|{WINDOW_EVENTS}|{MIN_EVENTS}|{STRIDE_EVENTS}".encode("utf-8")
).hexdigest()
FEATURE_COLUMNS = ["event_count", "unique_event_code_count"] + [
    f"event_{code}_{suffix}" for suffix in ("count", "ratio") for code in EVENT_CODES
]
MODEL_PATH = REPO_ROOT / "ml-python" / "models" / "silrad_process_events.joblib"
METADATA_PATH = REPO_ROOT / "ml-python" / "models" / "silrad_process_events_metadata.json"


def build_features(events: Iterable[int]) -> dict[str, float]:
    codes = list(events)
    if not MIN_EVENTS <= len(codes) <= WINDOW_EVENTS:
        raise ValueError(f"Expected {MIN_EVENTS}..{WINDOW_EVENTS} observed events")
    if any(code not in EVENT_CODES for code in codes):
        raise ValueError("Unsupported event code in the process window")
    counts = Counter(codes)
    return {
        "event_count": float(len(codes)),
        "unique_event_code_count": float(len(counts)),
        **{f"event_{code}_count": float(counts[code]) for code in EVENT_CODES},
        **{f"event_{code}_ratio": counts[code] / len(codes) for code in EVENT_CODES},
    }


def validate_features(features: Mapping[str, float]) -> None:
    if set(features) != set(FEATURE_COLUMNS):
        raise ValueError("Process-event feature columns do not match the shared schema")
    if any(not math.isfinite(value) for value in features.values()):
        raise ValueError("Features must be finite")
    size = features["event_count"]
    if size != int(size) or not MIN_EVENTS <= size <= WINDOW_EVENTS:
        raise ValueError("Invalid process window size")
    counts = [features[f"event_{code}_count"] for code in EVENT_CODES]
    if any(value < 0 or value != int(value) for value in counts) or sum(counts) != size:
        raise ValueError("Event counts must be nonnegative integers summing to event_count")
    if features["unique_event_code_count"] != sum(value > 0 for value in counts):
        raise ValueError("Invalid unique event count")
    for code, count in zip(EVENT_CODES, counts):
        if not math.isclose(features[f"event_{code}_ratio"], count / size, abs_tol=1e-10):
            raise ValueError("Event ratios must agree with the counts")


def read_processes(path: Path, excluded_guids: set[str] | None = None):
    """Use encoded GUIDs only as opaque groups, preserving CSV order within each group.

    A GUID with inconsistent labels or multiple encoded PIDs is ambiguous and is
    excluded. These conservative exclusions must be reported, not silently fixed.
    """
    frame = pd.read_csv(path, usecols=["event.code", "ProcessGuid", "ProcessId", "class"],
                        dtype={"ProcessGuid": "string", "ProcessId": "string"})
    all_guids = set(frame["ProcessGuid"].dropna())
    overlap = frame["ProcessGuid"].isin(excluded_guids or set())
    audit = {"input_rows": len(frame), "input_rows_by_class": {str(k): int(v) for k, v in frame["class"].value_counts().items()},
             "overlap_removed_rows": int(overlap.sum()),
             "overlap_removed_groups": int(frame.loc[overlap, "ProcessGuid"].nunique())}
    frame = frame.loc[~overlap].copy()
    invalid = frame[["ProcessGuid", "ProcessId"]].isna().any(axis=1)
    invalid |= ~frame["class"].isin([0, 1])
    invalid |= frame["ProcessGuid"].isin(["", "unknown", "nan"])
    audit["invalid_removed_rows"] = int(invalid.sum())
    frame = frame.loc[~invalid]
    consistency = frame.groupby("ProcessGuid").agg(labels=("class", "nunique"), pids=("ProcessId", "nunique"))
    ambiguous = set(consistency.index[(consistency.labels != 1) | (consistency.pids != 1)])
    audit["ambiguous_removed_groups"] = len(ambiguous)
    audit["ambiguous_removed_rows"] = int(frame["ProcessGuid"].isin(ambiguous).sum())
    frame = frame.loc[~frame["ProcessGuid"].isin(ambiguous)]
    audit["unsupported_event_rows"] = int((~frame["event.code"].isin(EVENT_CODES)).sum())
    frame = frame.loc[frame["event.code"].isin(EVENT_CODES)]
    processes = []
    short_rows = short_groups = 0
    for guid, group in frame.groupby("ProcessGuid", sort=False):
        codes = group["event.code"].astype(int).tolist()
        if len(codes) < MIN_EVENTS:
            short_groups += 1
            short_rows += len(codes)
            continue
        processes.append((str(guid), int(group["class"].iloc[0]), codes))
    audit.update(short_removed_groups=short_groups, short_removed_rows=short_rows,
                 retained_groups=len(processes), retained_rows=sum(len(item[2]) for item in processes),
                 retained_groups_by_class={str(label): sum(p[1] == label for p in processes) for label in (0, 1)})
    return processes, audit, all_guids


def make_windows(processes):
    rows, labels, groups = [], [], []
    for guid, label, codes in processes:
        window: deque[int] = deque(maxlen=WINDOW_EVENTS)
        for observed, code in enumerate(codes, start=1):
            window.append(code)
            if observed >= MIN_EVENTS and (observed - MIN_EVENTS) % STRIDE_EVENTS == 0:
                rows.append(build_features(window))
                labels.append(label)
                groups.append(guid)
    return pd.DataFrame(rows, columns=FEATURE_COLUMNS), pd.Series(labels, dtype=int), pd.Series(groups, dtype=str)
