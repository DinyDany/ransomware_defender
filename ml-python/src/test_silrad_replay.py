import hashlib
from pathlib import Path
from types import SimpleNamespace
import unittest

import numpy as np

import silrad_replay as replay
from controller_measurements import write_json
from silrad_replay_report import export, write_reports
from test_controller import workspace_temporary, cleanup_workspace


class ReplayTests(unittest.TestCase):
    def setUp(self):
        self.groups = {"T001": ("guid-a", 1, [1] * 19), "T003": ("guid-b", 0, [11] * 8)}
        self.rows = [
            dict(id="T001", position=8, probability=.5, decision="warn", warn=.5, block=.8),
            dict(id="T001", position=16, probability=.8, decision="block", warn=.5, block=.8),
            dict(id="T003", position=8, probability=.5, decision="warn", warn=.5, block=.8)]
        model = SimpleNamespace(predict_proba=lambda x: np.array([[.5, .5], [.2, .8], [.5, .5]]))
        self.state = SimpleNamespace(bundle=dict(model=model, warn_threshold=.5, block_threshold=.8))

    def test_select_only_held_out_group_and_strip_labels_and_identifiers(self):
        selected = replay.select_groups(self.groups, "T003")
        self.assertEqual(replay.agent_input(selected, "hash")["groups"], [{"id": "T003", "events": [11]*8}])
        with self.assertRaises(ValueError):
            replay.select_groups(self.groups, "T002")

    def test_positions_group_weighting_and_two_thresholds(self):
        results = replay.evaluate(self.groups, self.rows, self.state)
        self.assertEqual([x["first_signal"] for x in results], [8, 8])
        self.assertEqual([x["first_block"] for x in results], [16, None])
        self.assertEqual(replay.matrix(results, "first_signal"), [[0, 1], [0, 1]])
        self.assertEqual(replay.matrix(results, "first_block"), [[1, 0], [0, 1]])
        self.assertEqual([x["windows"] for x in results], [2, 1])

    def test_incomplete_or_divergent_replay_cannot_be_published(self):
        with self.assertRaises(ValueError):
            replay.evaluate(self.groups, self.rows[:-1], self.state)
        for change in (dict(id="T003"), dict(position=9), dict(decision="allow"),
                       dict(probability=.6), dict(warn=.45), dict(block=.85)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                replay.evaluate(self.groups, [self.rows[0] | change, *self.rows[1:]], self.state)

    def test_report_and_export_use_only_verified_selected_results(self):
        tmp = workspace_temporary()
        self.addCleanup(cleanup_workspace, tmp)
        source = Path(tmp.name) / "one_silrad_replay"
        out = Path(tmp.name) / "copy"
        out.mkdir()
        source.mkdir()
        rows = replay.evaluate(self.groups, self.rows, self.state)[:1]
        report = dict(measurement_id=source.name, measurement_name="<b>Sample</b>", mode="silrad_replay",
                      groups=1, events=19, windows=2, signal_matrix=[[0,0],[0,1]], block_matrix=[[0,0],[0,1]],
                      offline_verified=True, results=rows, source_file="dataset.csv",
                      model_sha256="hash", source_sha256="hash", warn_threshold=.5, block_threshold=.8)
        write_reports(source, report)
        write_json(source / "silrad_replay_report.json", report)
        replay.save_csv(source / "predictions.csv", rows)
        replay.save_csv(source / "replay_windows.csv", self.rows[:2])
        write_json(source / "run_metadata.json", dict(measurement_id=source.name, status="completed", mode="silrad_replay"))
        manifest = {"measurement_id": source.name, "files": {p.name: {"sha256": replay.digest(p)} for p in source.iterdir()}}
        write_json(source / "export_manifest.json", manifest)
        export(source, out, True)
        page = (out / "dashboard.html").read_text(encoding="utf-8")
        self.assertIn("&lt;b&gt;Sample&lt;/b&gt;", page)
        self.assertIn("T001", page)
        self.assertNotIn("T003", page)
        self.assertNotIn("0/0", page)
        self.assertFalse((out / "predictions.csv").exists())
        export(source, out, False)
        self.assertEqual((out / "predictions.csv").read_bytes(), (source / "predictions.csv").read_bytes())
        (source / "predictions.csv").write_text("stale", encoding="utf-8")
        with self.assertRaises(ValueError):
            export(source, out, True)

    def test_partition_cannot_use_another_dataset(self):
        tmp = workspace_temporary()
        self.addCleanup(cleanup_workspace, tmp)
        root = Path(tmp.name)
        data = root / replay.DEFAULT_ALL_FILE.parent.name / replay.DEFAULT_ALL_FILE.name
        data.parent.mkdir()
        data.write_bytes(b"changed")
        original = hashlib.sha256(b"original").hexdigest()
        write_json(root / "ml-python/models" / replay.METADATA_PATH.name, dict(
            source_file=data.name, protocol="pooled", representation=replay.REPRESENTATION,
            schema_hash=replay.SCHEMA_HASH, source_sha256=original, test_sha256=original))
        with self.assertRaisesRegex(ValueError, "SILRAD"):
            replay.load_test_partition(root)
