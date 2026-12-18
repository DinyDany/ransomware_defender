from __future__ import annotations

import asyncio
import json
import unittest
from unittest.mock import patch

from fastapi import HTTPException
import numpy as np

import inference_api
from process_event_sequence import FEATURE_COLUMNS, SCHEMA_HASH, REPRESENTATION, build_sequence_features
from process_event_inference import ProcessEventModelState
from compare_process_event_models import confirmed_scores, windows


class FixedSequenceClassifier:
    def predict_proba(self, frame):
        return np.tile([0.01, 0.99], (len(frame), 1))


class SequenceTests(unittest.TestCase):
    events = [1, 7, 7, 11, 11, 11, 23, 13]

    def test_multi_scale_transitions_and_runs_have_known_values(self):
        features = build_sequence_features(self.events)
        self.assertEqual(len(features), 188)
        self.assertEqual(list(features), FEATURE_COLUMNS)
        for size in (8, 32, 128):
            self.assertEqual(features[f'w{size}_event_11_count'], 3)
            self.assertEqual(features[f'w{size}_unique_count'], 5)
        self.assertAlmostEqual(features['transition_11_11_ratio'], 2/7)
        self.assertAlmostEqual(features['event_switch_ratio'], 4/7)
        self.assertEqual(features['event_11_longest_run_ratio'], 3/8)
        self.assertEqual(features['event_13_last'], 1)
        self.assertEqual(features['unique_transition_count'], 6)

    def test_latest_views_preserve_bounded_context_and_causality(self):
        x, _, _ = windows([('opaque', 1, self.events + [11]*64 + [23]*64)], 'sequence128')
        self.assertEqual(x.iloc[0].to_dict(), build_sequence_features(self.events))
        last = x.iloc[-1]
        self.assertEqual(last['w8_event_23_count'], 8)
        self.assertEqual(last['w32_event_23_count'], 32)
        self.assertEqual(last['w128_event_11_count'], 64)
        self.assertEqual(last['w128_event_23_count'], 64)
        self.assertNotIn('ProcessGuid', x.columns)

    def test_unsupported_codes_and_lengths_are_rejected(self):
        for events in [[], [11]*7, [11]*129, [11]*7+[255]]:
            with self.subTest(events=events[:8]), self.assertRaises(ValueError):
                build_sequence_features(events)

    def test_confirmation_ablation_rejects_an_isolated_probability_spike(self):
        _, score = confirmed_scores([0]*3, ['same']*3, [0.1, 0.99, 0.1], 'two_consecutive')
        self.assertEqual(score[0], 0.1)
        _, score = confirmed_scores([1]*3, ['same']*3, [0.9, 0.1, 0.95], 'two_of_three')
        self.assertEqual(score[0], 0.9)

    def state(self):
        state = ProcessEventModelState(REPRESENTATION)
        state.bundle = {'model': FixedSequenceClassifier(), 'warn_threshold':0.7, 'block_threshold':0.9}
        state.load_error = None
        return state

    def test_api_computes_features_from_raw_codes_using_the_training_function(self):
        with patch.object(inference_api, 'process_event_state', self.state()):
            result = asyncio.run(inference_api.predict_process_events(inference_api.ProcessEventPredictRequest(
                events=self.events, schema_hash=SCHEMA_HASH)))
        self.assertEqual(result['decision'], 'block')
        self.assertEqual(result['features'], build_sequence_features(self.events))
        self.assertEqual(result['feature_count'], 188)

    def test_api_rejects_supplied_features_for_sequence_model(self):
        with patch.object(inference_api, 'process_event_state', self.state()), self.assertRaises(HTTPException) as raised:
            asyncio.run(inference_api.predict_process_events(inference_api.ProcessEventPredictRequest(
                events=self.events, features={'injected':1}, schema_hash=SCHEMA_HASH)))
        self.assertEqual(raised.exception.status_code, 422)


if __name__ == '__main__':
    unittest.main()
