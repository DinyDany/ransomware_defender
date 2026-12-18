"""Stable identity shared by the loopback server and its launcher."""
from __future__ import annotations

import hashlib
import os
from pathlib import Path

APPLICATION = "ransomware-defender-controller"
PROTOCOL = 1


def workspace_id(root):
    normalized = os.path.normcase(str(Path(root).resolve()))
    return hashlib.sha256(normalized.encode("utf-8")).hexdigest()
