from __future__ import annotations

import sys
import asyncio
import os
import time
from pathlib import Path
from typing import Any
from datetime import datetime, timezone

import joblib
import pandas as pd
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel

# The saved joblib preprocessor was trained from scripts that import `preprocess`
# from the src directory. Keep that module path available when running via uvicorn.
SRC_DIR = Path(__file__).resolve().parent
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from features import (  # noqa: E402
    DEFAULT_FEATURE_COLUMNS_PATH,
    DEFAULT_FILE_ACTIVITY_EVALUATION_PATH,
    DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH,
    DEFAULT_FILE_ACTIVITY_MODEL_PATH,
    DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH,
    DEFAULT_METADATA_PATH,
    DEFAULT_MODEL_PATH,
    DEFAULT_PREPROCESSOR_PATH,
    FILE_ACTIVITY_FEATURE_COLUMNS,
    load_feature_columns,
)
from predict_silrad_csv import load_recommended_threshold  # noqa: E402
from process_event_features import REPRESENTATION  # noqa: E402
from process_event_inference import ProcessEventModelState  # noqa: E402
from process_model_registry import MODEL_ENV, DEFAULT_MODEL  # noqa: E402
from process_event_sequence import REPRESENTATION as SEQUENCE_REPRESENTATION  # noqa: E402


class PredictRequest(BaseModel):
    features: dict[str, Any]


class ProcessEventPredictRequest(BaseModel):
    features: dict[str, float] | None = None
    schema_hash: str
    events: list[int] | None = None


class FileActivityPredictRequest(BaseModel):
    window_seconds: float = 5
    file_create_count: int = 0
    file_change_count: int = 0
    file_delete_count: int = 0
    file_rename_count: int = 0
    total_file_events: int = 0
    unique_extensions_count: int = 0
    unique_directories_count: int = 0
    estimated_write_intensity: float = 0
    process_count_started: int = 0
    encrypted_extension_count: int = 0
    encrypted_extension_ratio: float = 0
    high_entropy_write_indicator: int = 0
    extension_change_count: int = 0
    extension_change_ratio: float = 0
    rapid_content_rewrite_count: int = 0
    created_encrypted_file_count: int = 0
    original_to_encrypted_rename_count: int = 0


class ModelState:
    def __init__(self) -> None:
        self.model = None
        self.preprocessor = None
        self.feature_columns: list[str] = []
        self.recommended_threshold = 0.5
        self.load_error: str | None = None
        self.file_activity_model = None
        self.file_activity_preprocessor = None
        self.file_activity_feature_columns: list[str] = []
        self.file_activity_threshold = 0.5
        self.file_activity_load_error: str | None = None
        self.loaded_at: str | None = None

    @property
    def model_loaded(self) -> bool:
        return self.model is not None and self.preprocessor is not None and bool(self.feature_columns)

    @property
    def file_activity_model_loaded(self) -> bool:
        return (
            self.file_activity_model is not None
            and self.file_activity_preprocessor is not None
            and bool(self.file_activity_feature_columns)
        )


state = ModelState()
process_event_state = ProcessEventModelState(SEQUENCE_REPRESENTATION)
app = FastAPI(title="Ransomware Defense SILRAD Inference API")
predict_semaphore = asyncio.Semaphore(int(os.getenv("RANSOMWARE_DEFENSE_API_MAX_CONCURRENT_PREDICT", "8")))


def load_model_artifacts() -> None:
    process_event_state.load_selected(SRC_DIR.parents[1], os.getenv(MODEL_ENV, DEFAULT_MODEL))
    try:
        state.model = joblib.load(DEFAULT_MODEL_PATH)
        state.preprocessor = joblib.load(DEFAULT_PREPROCESSOR_PATH)
        state.feature_columns = load_feature_columns(DEFAULT_FEATURE_COLUMNS_PATH)
        state.preprocessor.feature_columns = state.feature_columns
        state.recommended_threshold = load_recommended_threshold(DEFAULT_METADATA_PATH)
        state.load_error = None
    except Exception as exc:  # Keep /health available even when artifacts are missing.
        state.model = None
        state.preprocessor = None
        state.feature_columns = []
        state.load_error = str(exc)

    try:
        state.file_activity_model = joblib.load(DEFAULT_FILE_ACTIVITY_MODEL_PATH)
        state.file_activity_preprocessor = joblib.load(DEFAULT_FILE_ACTIVITY_PREPROCESSOR_PATH)
        state.file_activity_feature_columns = load_feature_columns(DEFAULT_FILE_ACTIVITY_FEATURE_COLUMNS_PATH)
        if DEFAULT_FILE_ACTIVITY_EVALUATION_PATH.exists():
            import json

            metadata = json.loads(DEFAULT_FILE_ACTIVITY_EVALUATION_PATH.read_text(encoding="utf-8"))
            state.file_activity_threshold = float(metadata.get("recommended_threshold", 0.5))
        state.file_activity_load_error = None
    except Exception as exc:  # Optional model; keep the API available.
        state.file_activity_model = None
        state.file_activity_preprocessor = None
        state.file_activity_feature_columns = FILE_ACTIVITY_FEATURE_COLUMNS
        state.file_activity_load_error = str(exc)

    state.loaded_at = datetime.now(timezone.utc).isoformat()


@app.on_event("startup")
def startup() -> None:
    load_model_artifacts()


@app.get("/health")
def health(representation: str | None = None) -> dict[str, object]:
    if representation in (REPRESENTATION, SEQUENCE_REPRESENTATION):
        return {"status": "ok" if process_event_state.model_loaded else "unavailable",
                **process_event_state.info()}
    return {
        "status": "ok",
        "model_loaded": state.model_loaded,
        "feature_count": len(state.feature_columns),
        "recommended_threshold": state.recommended_threshold,
        "load_error": state.load_error,
        "process_event_model_loaded": process_event_state.model_loaded,
        "process_event_load_error": process_event_state.load_error,
        "file_activity_model_loaded": state.file_activity_model_loaded,
        "file_activity_feature_count": len(state.file_activity_feature_columns),
        "file_activity_threshold": state.file_activity_threshold,
        "file_activity_load_error": state.file_activity_load_error,
    }


@app.get("/model-info")
def model_info(representation: str | None = None) -> dict[str, object]:
    if representation in (REPRESENTATION, SEQUENCE_REPRESENTATION):
        return process_event_state.info()
    return {
        "silrad_model_loaded": state.model_loaded,
        "model_path": str(DEFAULT_MODEL_PATH),
        "preprocessor_path": str(DEFAULT_PREPROCESSOR_PATH),
        "feature_columns_path": str(DEFAULT_FEATURE_COLUMNS_PATH),
        "model_path_exists": DEFAULT_MODEL_PATH.exists(),
        "preprocessor_path_exists": DEFAULT_PREPROCESSOR_PATH.exists(),
        "feature_columns_path_exists": DEFAULT_FEATURE_COLUMNS_PATH.exists(),
        "feature_count": len(state.feature_columns),
        "model_type": type(state.model).__name__ if state.model is not None else "unloaded",
        "using_mock_model": False,
        "fallback_enabled": False,
        "process_event_model_loaded": process_event_state.model_loaded,
        "process_event_load_error": process_event_state.load_error,
        "loaded_at": state.loaded_at,
        "expected_input_columns": state.feature_columns,
        "load_error": state.load_error,
        "file_activity_model_enabled": state.file_activity_model_loaded,
        "file_activity_model_deprecated": True,
        "file_activity_model_status": "deprecated local experiment",
        "file_activity_model_loaded": state.file_activity_model_loaded,
        "file_activity_feature_count": len(state.file_activity_feature_columns),
        "file_activity_load_error": state.file_activity_load_error,
    }


@app.post("/predict-process-events")
async def predict_process_events(request: ProcessEventPredictRequest) -> dict[str, object]:
    started = time.perf_counter()
    try:
        async with predict_semaphore:
            result = await asyncio.to_thread(process_event_state.predict, request.features, request.schema_hash, request.events)
    except RuntimeError as exc:
        raise HTTPException(status_code=503, detail=str(exc)) from exc
    except ValueError as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc
    result["prediction_latency_ms"] = round((time.perf_counter() - started) * 1000, 3)
    return result


@app.post("/predict")
async def predict(request: PredictRequest) -> dict[str, object]:
    started = time.perf_counter()
    async with predict_semaphore:
        result = await asyncio.to_thread(_predict_sync, request)
    result["prediction_latency_ms"] = round((time.perf_counter() - started) * 1000, 3)
    return result


def _predict_sync(request: PredictRequest) -> dict[str, object]:
    if not state.model_loaded:
        raise HTTPException(status_code=503, detail=f"Model artifacts are not loaded: {state.load_error}")

    input_features = request.features
    expected = set(state.feature_columns)
    provided = set(input_features.keys())
    missing_features = sorted(expected - provided)
    extra_features = sorted(provided - expected)
    missing_features_count = len(missing_features)
    extra_features_count = len(extra_features)
    non_zero_feature_count = sum(1 for value in input_features.values() if _is_non_zero(value))

    row = {column: input_features.get(column, 0) for column in state.feature_columns}
    frame = pd.DataFrame([row], columns=state.feature_columns)
    transformed = state.preprocessor.transform(frame)

    if hasattr(state.model, "predict_proba"):
        ransomware_probability = float(state.model.predict_proba(transformed)[0][1])
    else:
        ransomware_probability = float(state.model.predict(transformed)[0])

    decision = "block" if ransomware_probability >= state.recommended_threshold else "allow"
    return {
        "ransomware_probability": ransomware_probability,
        "threshold": state.recommended_threshold,
        "decision": decision,
        "missing_features_count": missing_features_count,
        "extra_features_count": extra_features_count,
        "missing_features": missing_features,
        "extra_features": extra_features,
        "input_feature_count": len(input_features),
        "expected_feature_count": len(state.feature_columns),
        "non_zero_feature_count": non_zero_feature_count,
        "expected_input_columns": state.feature_columns,
        "received_feature_columns": sorted(provided),
        "all_expected_features_present": missing_features_count == 0,
        "model_type": type(state.model).__name__,
        "model_loaded": state.model_loaded,
        "using_mock_model": False,
    }


def _is_non_zero(value: Any) -> bool:
    if value is None:
        return False
    try:
        return float(value) != 0.0
    except (TypeError, ValueError):
        return bool(value)


@app.post("/predict-file-activity")
def predict_file_activity(request: FileActivityPredictRequest) -> dict[str, object]:
    if not state.file_activity_model_loaded:
        return {
            "suspicious_probability": 0.0,
            "threshold": state.file_activity_threshold,
            "decision": "unavailable",
            "model_name": "file_activity_window_model",
            "model_available": False,
        }

    row = request.dict()
    frame = pd.DataFrame(
        [{column: row.get(column, 0) for column in state.file_activity_feature_columns}],
        columns=state.file_activity_feature_columns,
    )
    transformed = state.file_activity_preprocessor.transform(frame)
    if hasattr(state.file_activity_model, "predict_proba"):
        suspicious_probability = float(state.file_activity_model.predict_proba(transformed)[0][1])
    else:
        suspicious_probability = float(state.file_activity_model.predict(transformed)[0])

    if suspicious_probability >= state.file_activity_threshold:
        decision = "block"
    elif suspicious_probability >= 0.3:
        decision = "warn"
    else:
        decision = "allow"

    return {
        "suspicious_probability": suspicious_probability,
        "threshold": state.file_activity_threshold,
        "decision": decision,
        "model_name": "file_activity_window_model",
        "model_available": True,
    }
