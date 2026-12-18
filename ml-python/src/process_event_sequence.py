"""Version 2 causal sequence representation, shared by training and the live API."""
from __future__ import annotations

from collections import Counter
import hashlib
import json

from process_event_features import REPO_ROOT

SCHEMA_PATH = REPO_ROOT / "config/silrad_process_events_v2.json"
SCHEMA = json.loads(SCHEMA_PATH.read_text(encoding="utf-8"))
REPRESENTATION = SCHEMA["representation"]
EVENT_CODES = tuple(SCHEMA["event_codes"])
WINDOW_EVENTS = SCHEMA["window_events"]
FEATURE_COLUMNS = SCHEMA["feature_columns"]
SCHEMA_HASH = hashlib.sha256((
    f"{REPRESENTATION}|{','.join(map(str, EVENT_CODES))}|{WINDOW_EVENTS}|{SCHEMA['min_events']}|{SCHEMA['stride_events']}"
    f"|{','.join(map(str, SCHEMA['views']))}|{','.join(FEATURE_COLUMNS)}"
).encode("utf-8")).hexdigest()


def build_sequence_features(events):
    codes = list(events)
    if not SCHEMA["min_events"] <= len(codes) <= WINDOW_EVENTS:
        raise ValueError("Invalid process event sequence length")
    if any(type(code) is not int or code not in EVENT_CODES for code in codes):
        raise ValueError("Unsupported process event code")
    result = {}
    for size in SCHEMA["views"]:
        view = codes[-size:]
        counts = Counter(view)
        result[f"w{size}_event_count"] = float(len(view))
        result[f"w{size}_unique_count"] = float(len(counts))
        for code in EVENT_CODES:
            result[f"w{size}_event_{code}_count"] = float(counts[code])
            result[f"w{size}_event_{code}_ratio"] = counts[code] / len(view)
    pairs = Counter(zip(codes, codes[1:]))
    for first in EVENT_CODES:
        for second in EVENT_CODES:
            result[f"transition_{first}_{second}_ratio"] = pairs[first, second] / (len(codes) - 1)
    longest = {code: 0 for code in EVENT_CODES}
    previous, run = None, 0
    for code in codes:
        run = run + 1 if code == previous else 1
        longest[code] = max(longest[code], run)
        previous = code
    for code in EVENT_CODES:
        result[f"event_{code}_longest_run_ratio"] = longest[code] / len(codes)
        result[f"event_{code}_last"] = float(codes[-1] == code)
    result["event_switch_ratio"] = sum(a != b for a, b in zip(codes, codes[1:])) / (len(codes) - 1)
    result["unique_transition_count"] = float(len(pairs))
    if list(result) != FEATURE_COLUMNS:
        raise ValueError("Sequence feature order differs from the versioned schema")
    return result
