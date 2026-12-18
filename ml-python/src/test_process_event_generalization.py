"""Behavioral checks for leakage boundaries and the predeclared v3 experiment."""
from __future__ import annotations

import unittest

import numpy as np

from improve_process_event_model import (WindowCache, assert_separate, combined_metrics,
    signature, split_clusters, threshold_for_fpr)
from process_event_ngrams import build_ngram_features
from train_process_event_model import select_threshold


class GeneralizationTests(unittest.TestCase):
    def test_exact_duplicates_and_conflicting_labels_stay_in_same_partition(self):
        processes = [(f"g{i}", label, [1, 7] * 4 + [code] * 8)
            for i, (label, code) in enumerate([(0, 10), (1, 10), (0, 11), (0, 11),
                (1, 12), (1, 12), (0, 13), (1, 17), (0, 22), (1, 23), (0, 25), (1, 25)])]
        seen = []
        for train_indices, held_indices in split_clusters(processes, 3, 42):
            training = [processes[i] for i in train_indices]
            held = [processes[i] for i in held_indices]
            assert_separate(training, held)
            seen.extend(held_indices)
        self.assertEqual(sorted(seen), list(range(len(processes))))
        with self.assertRaises(AssertionError):
            assert_separate([processes[0]], [processes[1]])

    def test_three_event_motifs_and_recency_have_known_values(self):
        features = build_ngram_features([1, 7, 7, 11, 11, 11, 23, 13])
        self.assertEqual(len(features), 1198)
        self.assertAlmostEqual(features["triple_11_11_11_ratio"], 1 / 6)
        self.assertAlmostEqual(features["event_11_recency_ratio"], 2 / 8)
        self.assertEqual(features["event_13_recency_ratio"], 0)
        self.assertEqual(features["event_25_recency_ratio"], 1)
        self.assertAlmostEqual(sum(v for key, v in features.items() if key.startswith("triple_")), 1)

    def test_appending_future_events_does_not_change_previous_windows(self):
        prefix = [1, 7, 7, 11, 11, 11, 23, 13]
        short = WindowCache([("a", 0, prefix)])
        extended = WindowCache([("a", 0, prefix + [23] * 24)])
        np.testing.assert_array_equal(short.frames["v3"].iloc[0], extended.frames["v3"].iloc[0])
        self.assertEqual(signature(prefix), signature(list(prefix)))

    def test_fast_calibration_matches_existing_objective_with_ties(self):
        rng = np.random.default_rng(42)
        for budget in (0, 0.01, 0.1):
            for _ in range(3):
                labels = np.tile([0, 1], 20)
                probability = rng.integers(0, 20, len(labels)) / 20
                self.assertEqual(threshold_for_fpr(labels, probability, budget),
                    select_threshold(labels, probability, budget))
        with self.assertRaises(ValueError):
            threshold_for_fpr([0, 1], [1, 1], 0)

    def test_nested_confusion_uses_each_folds_frozen_decision(self):
        result = combined_metrics([
            {"label": 0, "predicted": 0}, {"label": 1, "predicted": 1},
            {"label": 0, "predicted": 1}, {"label": 1, "predicted": 0}])
        self.assertEqual(result["confusion_matrix"], [[1, 1], [1, 1]])


if __name__ == "__main__":
    unittest.main()
