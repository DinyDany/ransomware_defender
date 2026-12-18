"""Single entry point for the local controller and its owned child processes."""
from __future__ import annotations

import argparse
from pathlib import Path
import sys

SRC = Path(__file__).resolve().parent / "src"
sys.path.insert(0, str(SRC))
from controller_launcher import launch_controller


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--no-browser", action="store_true")
    args = parser.parse_args()
    if not 1024 <= args.port <= 65535 or args.port == 8000:
        parser.error("Válassz 1024 és 65535 közötti portot, a modell API 8000-es portját kivéve.")
    return launch_controller(args.port, args.no_browser)


if __name__ == "__main__":
    raise SystemExit(main())
