from __future__ import annotations

import asyncio
import logging
import os
os.environ.setdefault("OMP_NUM_THREADS", "1")
import platform
import traceback
from datetime import datetime, timezone
from pathlib import Path

import uvicorn


ROOT_DIR = Path(__file__).resolve().parents[1]
LOG_DIR = ROOT_DIR / "logs"
RUNTIME_LOG = LOG_DIR / "python_api_runtime.log"


def configure_logging() -> logging.Logger:
    LOG_DIR.mkdir(parents=True, exist_ok=True)
    logger = logging.getLogger("ransomware_defense.python_api")
    logger.setLevel(logging.INFO)
    logger.handlers.clear()

    formatter = logging.Formatter("%(asctime)s %(levelname)s %(message)s")
    file_handler = logging.FileHandler(RUNTIME_LOG, encoding="utf-8")
    file_handler.setFormatter(formatter)
    logger.addHandler(file_handler)

    console_handler = logging.StreamHandler()
    console_handler.setFormatter(formatter)
    logger.addHandler(console_handler)
    return logger


def env_bool(name: str, default: bool) -> bool:
    value = os.getenv(name)
    if value is None:
        return default

    return value.strip().lower() in {"1", "true", "yes", "on"}


def main() -> None:
    logger = configure_logging()
    logger.info("Python SILRAD inference API starting at %s", datetime.now(timezone.utc).isoformat())

    if platform.system() == "Windows":
        asyncio.set_event_loop_policy(asyncio.WindowsSelectorEventLoopPolicy())
        logger.info("Using asyncio.WindowsSelectorEventLoopPolicy")

    access_log = env_bool("RANSOMWARE_DEFENSE_API_ACCESS_LOG", False)
    host = os.getenv("RANSOMWARE_DEFENSE_API_HOST", "127.0.0.1")
    port = int(os.getenv("RANSOMWARE_DEFENSE_API_PORT", "8000"))
    logger.info("Starting uvicorn host=%s port=%s workers=1 access_log=%s", host, port, access_log)

    try:
        uvicorn.run(
            "src.inference_api:app",
            host=host,
            port=port,
            workers=1,
            log_level="info",
            access_log=access_log,
        )
        logger.info("Python SILRAD inference API stopped normally at %s", datetime.now(timezone.utc).isoformat())
    except Exception:
        logger.error("Python SILRAD inference API crashed:\n%s", traceback.format_exc())
        raise


if __name__ == "__main__":
    main()
