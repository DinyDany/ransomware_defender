from __future__ import annotations

import asyncio
import hashlib
import json
from pathlib import Path
from contextlib import contextmanager
import shutil
import uuid
import unittest
from unittest.mock import patch

import joblib
import numpy as np
import pandas as pd
from fastapi import HTTPException

from process_event_features import (FEATURE_COLUMNS, REPO_ROOT, REPRESENTATION, SCHEMA_HASH, build_features,
                                    make_windows, read_processes, validate_features)
from process_event_inference import ProcessEventModelState
from train_process_event_model import process_scores, select_threshold
import inference_api


@contextmanager
def test_directory():
    # Normal inherited ACLs also work with restricted Windows execution tokens.
    path = (REPO_ROOT / "artifacts/process_event_tests" / uuid.uuid4().hex).resolve()
    if not path.is_relative_to(REPO_ROOT.resolve()):
        raise RuntimeError("Test directory must be inside the repository")
    path.mkdir(parents=True)
    try:
        yield path
    finally:
        if not path.resolve().is_relative_to(REPO_ROOT.resolve()):
            raise RuntimeError("Refusing to remove a directory outside the repository")
        shutil.rmtree(path)


class FixedClassifier:
    """Test double only; it is never used by the training command or production API."""
    classes_ = np.array([0, 1])
    feature_names_in_ = np.array(FEATURE_COLUMNS)

    def predict_proba(self, frame):
        return np.tile([0.01, 0.99], (len(frame), 1))


class ProcessEventTests(unittest.TestCase):
    def setUp(self):
        self.fixture = json.loads((REPO_ROOT / "tests/fixtures/silrad_process_events.json").read_text())

    def test_shared_contract_has_expected_schema_and_values(self):
        self.assertEqual(self.fixture["schema_hash"], SCHEMA_HASH)
        self.assertEqual(build_features(self.fixture["events"]), self.fixture["features"])
        self.assertEqual(list(self.fixture["features"]), FEATURE_COLUMNS)

    def test_rolling_window_is_causal_and_drops_old_events(self):
        prefix = self.fixture["events"]
        features, labels, groups = make_windows([("opaque-guid", 1, prefix + [11] * 16 + [23] * 16)])
        self.assertEqual(len(features), 5)
        self.assertEqual(features.iloc[0].to_dict(), self.fixture["features"])
        self.assertEqual(features.iloc[-1]["event_1_count"], 0)
        self.assertEqual(features.iloc[-1]["event_11_count"], 16)
        self.assertEqual(features.iloc[-1]["event_23_count"], 16)
        self.assertEqual(features.iloc[-1]["event_count"], 32)
        self.assertNotIn("ProcessGuid", features.columns)

    def test_identifiers_do_not_change_model_inputs(self):
        first, _, _ = make_windows([("first-guid", 0, self.fixture["events"])])
        second, _, _ = make_windows([("unseen-guid", 1, self.fixture["events"])])
        pd.testing.assert_frame_equal(first, second)

    def test_invalid_or_inconsistent_features_are_rejected(self):
        for change in [{"event_count": 7}, {"event_11_ratio": 0.99}, {"event_7_count": -1},
                       {"event_1_ratio": float("nan")}, {"ProcessId": 1234}]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                validate_features({**self.fixture["features"], **change})

    def test_ambiguous_groups_and_cross_partition_groups_are_removed(self):
        rows = []
        for guid, pid, label in [("kept", "1", 1), ("overlap", "2", 0), ("mixed", "3", 0), ("mixed", "3", 1),
                                 ("multiple-pids", "4", 0), ("multiple-pids", "5", 0)]:
            rows.extend({"ProcessGuid": guid, "ProcessId": pid, "class": label, "event.code": code}
                        for code in self.fixture["events"])
        with test_directory() as directory:
            path = Path(directory) / "fixture.csv"
            pd.DataFrame(rows).to_csv(path, index=False)
            processes, audit, _ = read_processes(path, {"overlap"})
        self.assertEqual([p[0] for p in processes], ["kept"])
        self.assertEqual(audit["overlap_removed_groups"], 1)
        self.assertEqual(audit["ambiguous_removed_groups"], 2)

    def test_process_alarm_uses_maximum_over_all_windows(self):
        labels, scores = process_scores([0, 0, 1], ["benign", "benign", "malicious"], [0.1, 0.8, 0.9])
        np.testing.assert_array_equal(labels, [0, 1])
        np.testing.assert_allclose(scores, [0.8, 0.9])
        self.assertEqual(select_threshold(labels, scores, 0.01), 0.9)

    def create_state(self, directory):
        path, metadata = Path(directory) / "model.joblib", Path(directory) / "metadata.json"
        joblib.dump({"model": FixedClassifier(), "feature_columns": FEATURE_COLUMNS, "schema_hash": SCHEMA_HASH,
                     "representation": REPRESENTATION, "warn_threshold": 0.8, "block_threshold": 0.98}, path)
        metadata.write_text(json.dumps({"model_sha256": hashlib.sha256(path.read_bytes()).hexdigest()}))
        state = ProcessEventModelState()
        state.load(path, metadata)
        return state, path, metadata

    def test_model_checksum_mismatch_disables_inference(self):
        with test_directory() as directory:
            state, path, metadata = self.create_state(directory)
            self.assertTrue(state.model_loaded)
            metadata.write_text(json.dumps({"model_sha256": "incorrect"}))
            state.load(path, metadata)
            self.assertFalse(state.model_loaded)
            with self.assertRaises(RuntimeError):
                state.predict(self.fixture["features"], SCHEMA_HASH)

    def test_api_uses_calibrated_thresholds_and_shared_contract(self):
        with test_directory() as directory:
            state, _, _ = self.create_state(directory)
            with patch.object(inference_api, "process_event_state", state):
                result = asyncio.run(inference_api.predict_process_events(inference_api.ProcessEventPredictRequest(
                    features=self.fixture["features"], schema_hash=SCHEMA_HASH)))
                self.assertEqual(result["decision"], "block")
                self.assertEqual(result["block_threshold"], 0.98)
                self.assertEqual(result["input_representation"], REPRESENTATION)
                self.assertTrue(inference_api.health(REPRESENTATION)["model_loaded"])

    def test_api_rejects_schema_mismatch_instead_of_filling_columns(self):
        with test_directory() as directory:
            state, _, _ = self.create_state(directory)
            with patch.object(inference_api, "process_event_state", state), self.assertRaises(HTTPException) as raised:
                asyncio.run(inference_api.predict_process_events(inference_api.ProcessEventPredictRequest(
                    features=self.fixture["features"], schema_hash="different")))
            self.assertEqual(raised.exception.status_code, 422)

    def test_api_reports_missing_model_as_unavailable(self):
        with patch.object(inference_api, "process_event_state", ProcessEventModelState()), self.assertRaises(HTTPException) as raised:
            asyncio.run(inference_api.predict_process_events(inference_api.ProcessEventPredictRequest(
                features=self.fixture["features"], schema_hash=SCHEMA_HASH)))
        self.assertEqual(raised.exception.status_code, 503)


if __name__ == "__main__":
    unittest.main()
