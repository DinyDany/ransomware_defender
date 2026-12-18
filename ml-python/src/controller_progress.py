"""Per-request progress shared by the Python launcher and PowerShell runner."""
from __future__ import annotations

from datetime import datetime, timezone
import json
from pathlib import Path
import re

PHASES = ("prepare", "agent", "measurement", "drain", "reports", "export")


def progress_path(root, identifier):
    if not re.fullmatch(r"\d{8}_\d{6}_[a-f0-9]{8}", identifier):
        raise ValueError("Invalid measurement request identifier")
    return Path(root) / "logs/controller/measurement_requests" / (identifier + ".progress.json")


def read_progress(root, identifier):
    try:
        path = progress_path(root, identifier)
        if path.stat().st_size > 16_384:
            return None
        value = json.loads(path.read_text(encoding="utf-8-sig"))
        if (not isinstance(value, dict) or value.get("request_id") != identifier
                or value.get("phase") not in PHASES or not isinstance(value.get("detail"), str)):
            return None
        for key in ("updated_at", "phase_started_at"):
            if not isinstance(value.get(key), str):
                return None
            timestamp = datetime.fromisoformat(value[key].replace("Z", "+00:00"))
            if not timestamp.tzinfo:
                return None
        return value
    except (OSError, ValueError, TypeError):
        return None


def write_progress(root, identifier, phase, detail, *, current=None, total=None, unit=None):
    if phase not in PHASES:
        raise ValueError("Invalid measurement phase")
    path = progress_path(root, identifier)
    previous = read_progress(root, identifier)
    now = datetime.now(timezone.utc).isoformat()
    value = {"request_id": identifier, "phase": phase, "detail": detail, "updated_at": now,
             "phase_started_at": previous["phase_started_at"] if previous and previous["phase"] == phase else now}
    if current is not None:
        value.update(current=current, total=total, unit=unit)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False), encoding="utf-8")
    temporary.replace(path)
