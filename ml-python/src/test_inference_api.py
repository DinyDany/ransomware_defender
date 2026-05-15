from __future__ import annotations

import json
import urllib.error
import urllib.request


def main() -> None:
    payload = {
        "features": {
            "event.code": 1,
            "CallTrace": 0,
            "CommandLine": 0,
            "Image": 0,
            "ProcessId": 0,
            "TargetObject": 0,
            "task": 0,
        }
    }
    request = urllib.request.Request(
        "http://127.0.0.1:8000/predict",
        data=json.dumps(payload).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="POST",
    )

    try:
        with urllib.request.urlopen(request, timeout=10) as response:
            print(response.read().decode("utf-8"))
    except urllib.error.URLError as exc:
        raise SystemExit(
            "Inference API is not reachable. Start it with: "
            "python -m uvicorn src.inference_api:app --reload --host 127.0.0.1 --port 8000"
        ) from exc


if __name__ == "__main__":
    main()
