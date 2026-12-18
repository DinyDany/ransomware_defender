"""Strict inference contract for the SILRAD process event representation."""
from __future__ import annotations

import hashlib
import json
import math
import io

import joblib
import pandas as pd

from process_event_features import (FEATURE_COLUMNS, METADATA_PATH, MODEL_PATH, REPRESENTATION,
                                    SCHEMA, SCHEMA_HASH, validate_features)
import process_event_sequence as sequence
from process_model_registry import DEFAULT_MODEL, MODELS, model_files


class ProcessEventModelState:
    def __init__(self, representation=REPRESENTATION):
        self.sequence_mode = representation == sequence.REPRESENTATION
        self.representation = sequence.REPRESENTATION if self.sequence_mode else REPRESENTATION
        self.schema = sequence.SCHEMA if self.sequence_mode else SCHEMA
        self.schema_hash = sequence.SCHEMA_HASH if self.sequence_mode else SCHEMA_HASH
        self.feature_columns = sequence.FEATURE_COLUMNS if self.sequence_mode else FEATURE_COLUMNS
        self.bundle = None
        self.load_error = "Process event model has not been loaded"
        self.model_sha256 = None
        self.model_id = None
        self.model_path, self.metadata_path = MODEL_PATH, METADATA_PATH

    @property
    def model_loaded(self):
        return self.bundle is not None

    def load_selected(self, root, model_id=DEFAULT_MODEL):
        self.load(*model_files(root, model_id), model_id=model_id)

    def load(self, model_path=MODEL_PATH, metadata_path=METADATA_PATH, *, model_id=None):
        self.model_id = model_id
        self.model_path, self.metadata_path = model_path, metadata_path
        self.bundle = None
        self.model_sha256 = None
        try:
            metadata = json.loads(metadata_path.read_text(encoding="utf-8"))
            model_bytes = model_path.read_bytes()
            checksum = hashlib.sha256(model_bytes).hexdigest()
            if checksum != metadata["model_sha256"]:
                raise ValueError("Process event model checksum differs from its training metadata")
            bundle = joblib.load(io.BytesIO(model_bytes))
            if bundle["representation"] != self.representation or bundle["schema_hash"] != self.schema_hash:
                raise ValueError("Process event model was trained with a different feature schema")
            if bundle["feature_columns"] != self.feature_columns:
                raise ValueError("Process event model feature order differs from the shared schema")
            if self.sequence_mode and bundle.get("confirmation_policy") != "max":
                raise ValueError("Unsupported v2 confirmation policy")
            if list(bundle["model"].classes_) != [0, 1]:
                raise ValueError("Expected binary goodware/ransomware model classes")
            if list(bundle["model"].feature_names_in_) != self.feature_columns:
                raise ValueError("Classifier input columns do not match the bundle")
            warn, block = bundle["warn_threshold"], bundle["block_threshold"]
            if model_id is not None and (
                    type(bundle["model"]).__name__ != MODELS[model_id][1]
                    or metadata.get("model_id", DEFAULT_MODEL) != model_id
                    or bundle.get("model_id", DEFAULT_MODEL) != model_id
                    or metadata["representation"] != self.representation
                    or metadata["schema_hash"] != self.schema_hash
                    or metadata["calibration"]["warn_threshold"] != warn
                    or metadata["calibration"]["block_threshold"] != block):
                raise ValueError("A modell típusa, sémája vagy küszöbe eltér a kiválasztott modell adatlapjától.")
            if not (math.isfinite(warn) and math.isfinite(block) and 0 <= warn <= block <= 1):
                raise ValueError("Invalid calibrated decision thresholds")
            self.bundle = bundle
            self.model_sha256 = checksum
            self.load_error = None
        except Exception as exc:
            self.load_error = str(exc)

    def info(self):
        return {"silrad_model_loaded": self.model_loaded, "model_loaded": self.model_loaded,
                "model_name": "SILRAD process event model", "model_type": type(self.bundle["model"]).__name__ if self.bundle else "unloaded",
                "input_representation": self.representation, "schema_hash": self.schema_hash, "schema": self.schema,
                "model_sha256": self.model_sha256,
                "feature_count": len(self.feature_columns), "expected_input_columns": self.feature_columns,
                "model_id": self.model_id, "model_path": str(self.model_path), "metadata_path": str(self.metadata_path),
                "using_mock_model": False, "fallback_enabled": False, "load_error": self.load_error,
                "warn_threshold": self.bundle["warn_threshold"] if self.bundle else None,
                "block_threshold": self.bundle["block_threshold"] if self.bundle else None}

    def predict(self, features, schema_hash, events=None):
        if not self.model_loaded:
            raise RuntimeError(f"Process event model is unavailable: {self.load_error}")
        if schema_hash != self.schema_hash:
            raise ValueError("Agent and model feature schema hashes differ")
        if self.sequence_mode:
            if events is None or features:
                raise ValueError("The v2 model requires raw event codes, not externally computed features")
            features = sequence.build_sequence_features(events)
        else:
            if features is None or events is not None:
                raise ValueError("The v1 model requires the legacy feature vector")
            validate_features(features)
        frame = pd.DataFrame([[features[column] for column in self.feature_columns]], columns=self.feature_columns)
        probability = float(self.bundle["model"].predict_proba(frame)[0][1])
        warn, block = self.bundle["warn_threshold"], self.bundle["block_threshold"]
        decision = "block" if probability >= block else "warn" if probability >= warn else "allow"
        return {**self.info(), "ransomware_probability": probability, "decision": decision,
                "threshold": block, "expected_feature_count": len(self.feature_columns), "features": features,
                "non_zero_feature_count": sum(value != 0 for value in features.values()),
                "all_expected_features_present": True, "missing_features_count": 0, "extra_features_count": 0}
