"""Family-agnostic v3 features: v2 plus all event triples and event recency.

The vocabulary is the Cartesian product of the fixed public event taxonomy. It
is not learned from the dataset, labels, filenames or a particular ransomware.
Only previously observed events enter an individual feature vector.
"""
from __future__ import annotations

from collections import Counter
import hashlib
from itertools import product
import json

from process_event_features import REPO_ROOT
from process_event_sequence import EVENT_CODES, build_sequence_features

SCHEMA_PATH = REPO_ROOT / "config/silrad_process_events_v3.json"
SCHEMA = json.loads(SCHEMA_PATH.read_text(encoding="utf-8"))
REPRESENTATION = SCHEMA["representation"]
FEATURE_COLUMNS = SCHEMA["feature_columns"]
TRIPLES = tuple(product(EVENT_CODES, repeat=3))
SCHEMA_HASH = hashlib.sha256((
    f"{REPRESENTATION}|{','.join(map(str, EVENT_CODES))}|{SCHEMA['window_events']}"
    f"|{SCHEMA['min_events']}|{SCHEMA['stride_events']}"
    f"|{','.join(map(str, SCHEMA['views']))}|{','.join(FEATURE_COLUMNS)}"
).encode("utf-8")).hexdigest()


def build_ngram_features(events):
    codes = list(events)
    result = build_sequence_features(codes)
    triples = Counter(zip(codes, codes[1:], codes[2:]))
    for first, second, third in TRIPLES:
        result[f"triple_{first}_{second}_{third}_ratio"] = triples[first, second, third] / (len(codes) - 2)
    for code in EVENT_CODES:
        # 1 means absent, 0 means the most recent event. Distances are in event
        # counts, never seconds: timestamps are unavailable in the SILRAD CSV.
        distance = next((i for i, value in enumerate(reversed(codes)) if value == code), len(codes))
        result[f"event_{code}_recency_ratio"] = distance / len(codes)
    if list(result) != FEATURE_COLUMNS:
        raise ValueError("N-gram feature order differs from the versioned schema")
    return result
