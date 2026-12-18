"""Model selection, pairing and provenance. No live agent is launched."""
import csv
import hashlib
from pathlib import Path
import shutil
import unittest
from unittest.mock import patch

import pandas as pd
from pydantic import ValidationError

from controller_data import ResearchData
from controller_jobs import JobManager
from controller_measurements import MeasurementRequest, make_plan, read_json
from evaluate_file_activity_holdout import compute_run_id_overlap
from features import DEFAULT_ALL_FILE
from process_event_inference import ProcessEventModelState
from process_event_sequence import REPRESENTATION
from process_model_comparison import run_comparison
from process_model_registry import DEFAULT_MODEL, MODEL_ENV, MODELS, model_files, model_options
from silrad_replay_report import export
from test_controller import workspace_temporary, cleanup_workspace


ROOT = Path(__file__).resolve().parents[2]


class ComparisonTests(unittest.TestCase):
    def setUp(self):
        temporary = workspace_temporary()
        self.addCleanup(cleanup_workspace, temporary)
        self.root = Path(temporary.name)

    def test_closed_model_list_and_profile_compatibility(self):
        with self.assertRaises(ValueError):
            model_files(self.root, "../extra_trees")
        for key in ("extra_trees", "hist_gradient"):
            for profile in ("DemoSafe", "SilradProcessEventsEnforced"):
                with self.assertRaises(ValidationError):
                    MeasurementRequest(mode="observation", profile=profile, model_id=key, confirm_enforcement=True)
            for mode in ("model_comparison", "cluster_model_comparison"):
                for kwargs in ({"model_id": key}, {"confirm_enforcement": True}, {"replay_group": "T001"}):
                    with self.assertRaises(ValidationError):
                        MeasurementRequest(mode=mode, profile="SilradProcessEvents", **kwargs)
            self.assertEqual(MeasurementRequest(mode="silrad_replay", profile="SilradProcessEvents", model_id=key).model_id, key)

    def test_api_receives_exact_selection_and_non_default_cannot_enforce(self):
        jobs = JobManager(self.root)
        for key in MODELS:
            with self.assertRaises(ValueError):
                jobs.start_api(key)
            for path in model_files(self.root, key):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"fixture")
            with patch.object(jobs, "port_busy", return_value=False), patch.object(jobs, "launch") as launch:
                jobs.start_api(key)
                self.assertEqual(launch.call_args.kwargs["env"][MODEL_ENV], key)
            if key != DEFAULT_MODEL:
                with patch.object(jobs, "api_status", return_value=dict(healthy=True, representation=REPRESENTATION, model_id=key)):
                    self.assertEqual(jobs._agent_model(False), ["observe"])
                    with self.assertRaisesRegex(ValueError, "megfigyel"):
                        jobs._agent_model(True)

    def test_failed_training_rolls_back_both_variants(self):
        jobs = JobManager(self.root)
        for key in MODELS:
            for path in model_files(self.root, key):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"original")
        validate, restore = jobs.model_backup(variants=True)
        for path in model_files(self.root, "hist_gradient"):
            path.write_bytes(b"incomplete")
        with self.assertRaises(ValueError):
            validate({})
        restore({})
        for key in MODELS:
            for path in model_files(self.root, key):
                self.assertEqual(path.read_bytes(), b"original")

    def test_mixed_training_log_width_is_not_an_unknown_or_false_zero(self):
        training = self.root / "training.csv"
        training.write_text("timestamp,run_id,label\nx,one,1\ny,two,0,a,b,c\n", encoding="utf-8")
        self.assertEqual(compute_run_id_overlap(pd.DataFrame({"run_id": ["two", "two"]}), training), 1)
        self.assertIsNone(compute_run_id_overlap(pd.DataFrame({"run_id": ["unknown"]}), training))
        self.assertEqual(compute_run_id_overlap(pd.DataFrame({"run_id": ["three"]}), training), 0)

    @unittest.skipUnless(all(p.is_file() for p in model_files(ROOT, DEFAULT_MODEL)), "Local v2 baseline required")
    def test_mislabelled_classifier_is_not_used(self):
        model = ProcessEventModelState(REPRESENTATION)
        model.load(*model_files(ROOT, DEFAULT_MODEL), model_id="extra_trees")
        self.assertFalse(model.model_loaded)
        self.assertFalse(model.info()["fallback_enabled"])

    @unittest.skipUnless(DEFAULT_ALL_FILE.is_file(), "Local SILRAD dataset required")
    def test_cluster_comparison_refits_without_installed_models_and_checks_source(self):
        request = MeasurementRequest(mode="cluster_model_comparison", profile="SilradProcessEvents", name="A < B")
        plan = make_plan(ROOT, request)
        self.assertIsNone(plan["model_hashes"])
        self.assertIsNone(plan["model_sha256"])
        changed = dict(plan, input_hashes={**plan["input_hashes"], "study": "changed"})
        with patch("process_model_comparison.write_progress"), patch("process_model_comparison.model_files",
                                                                       side_effect=AssertionError):
            with self.assertRaisesRegex(ValueError, "megváltozott"):
                run_comparison(ROOT, self.root, changed)
            run_comparison(ROOT, self.root, plan)

        def records(path):
            with path.open(encoding="utf-8-sig", newline="") as stream:
                return list(csv.DictReader(stream))

        out = self.root / "logs"
        report = read_json(out / "model_comparison_report.json")
        self.assertEqual(report["protocol"], "sequence_cluster")
        self.assertEqual(report["calibration_max_fpr"], {"block": 0, "warn": .1})
        self.assertEqual((report["groups"], report["windows"], report["feature_count"]), (190, 823, 188))
        parts = records(out / "partitions.csv")
        self.assertEqual(len(parts), 964)
        self.assertEqual(len({r["guid_sha256"] for r in parts}), len(parts))
        seen = set()
        for split, size, clusters in (("fitting", 578, 364), ("calibration", 196, 121), ("test", 190, 114)):
            part = [r for r in parts if r["partition"] == split]
            signatures = {r["sequence_sha256"] for r in part}
            self.assertEqual((len(part), len(signatures)), (size, clusters))
            self.assertTrue(seen.isdisjoint(signatures))
            seen.update(signatures)
        rows = records(out / "predictions.csv")
        self.assertEqual([{k: row[k] for k in parts[0]} for row in rows], [r for r in parts if r["partition"] == "test"])
        self.assertEqual([m["model_id"] for m in report["models"]], list(MODELS))
        for model in report["models"]:
            key = model["model_id"]
            for level, budget in report["calibration_max_fpr"].items():
                cal = model["calibration"][level]
                self.assertEqual(cal["samples"], 196)
                self.assertLessEqual(cal["false_positive_rate"], budget)
                self.assertEqual(cal["threshold"], model[level]["threshold"])
                matrix = [[0, 0], [0, 0]]
                for r in rows:
                    flag = float(r[key + "_max"]) >= cal["threshold"]
                    decision = r[key + "_decision"]
                    self.assertEqual(flag, decision == "block" if level == "block" else decision != "allow")
                    matrix[int(r["label"])][int(flag)] += 1
                self.assertEqual(matrix, model[level]["confusion_matrix"])
        archive = ROOT / "ml-python/reports/silrad_process_events_generalization_v3_predictions.csv"
        if archive.is_file():
            saved = {hashlib.sha256(r["guid"].encode()).hexdigest(): r for r in records(archive)
                     if r["method"] == "reference" and r["partition"] == "test"}
            self.assertEqual(set(saved), {r["guid_sha256"] for r in rows})
            for row in rows:
                old = saved[row["guid_sha256"]]
                self.assertEqual(old["sequence_sha256"], row["sequence_sha256"])
                self.assertAlmostEqual(float(old["probability"]), float(row["random_forest_max"]), places=12)

        workspace = self.root / "workspace"
        source = workspace / "logs/runs" / report["measurement_id"]
        shutil.copytree(out, source)
        experiment, = ResearchData(workspace).experiments()
        self.assertEqual(experiment["mode"], request.mode)
        self.assertEqual([m["id"] for m in experiment["models"]], list(MODELS))
        destination = self.root / "export"
        destination.mkdir()
        export(source, destination, False)
        for filename in ("dashboard.html", "partitions.csv", "predictions.csv"):
            self.assertEqual((destination / filename).read_bytes(), (out / filename).read_bytes())
        (source / "partitions.csv").write_bytes(b"changed")
        with self.assertRaises(ValueError):
            export(source, destination, True)
        (source / "model_comparison_report.json").write_bytes(b"{}")
        self.assertEqual(ResearchData(workspace).experiments(), [])

    @unittest.skipUnless(DEFAULT_ALL_FILE.is_file() and all(m["available"] for m in model_options(ROOT)),
                         "Local SILRAD dataset and three trained classifiers required")
    def test_real_comparison_pairs_groups_and_rejects_modified_exports(self):
        request = MeasurementRequest(mode="model_comparison", profile="SilradProcessEvents", name="A < B")
        plan = make_plan(ROOT, request)
        with patch("process_model_comparison.write_progress"):
            run_comparison(ROOT, self.root, plan)
        out = self.root / "logs"
        report = read_json(out / "model_comparison_report.json")
        self.assertEqual((report["groups"], report["windows"], report["unseen_groups"]), (193, 6169, 100))
        with (out / "predictions.csv").open(encoding="utf-8-sig", newline="") as stream:
            rows = list(csv.DictReader(stream))
        self.assertEqual(len({r["group"] for r in rows}), report["groups"])
        self.assertEqual(len(rows), report["groups"])
        self.assertEqual([m["model_id"] for m in report["models"]], list(MODELS))
        for model in report["models"]:
            key = model["model_id"]
            self.assertEqual(model["model_sha256"], plan["model_hashes"][key])
            for level in ("warn", "block"):
                expected = model[level]["confusion_matrix"]
                actual = [[0, 0], [0, 0]]
                for row in rows:
                    flagged = float(row[key + "_max"]) >= model[level]["threshold"]
                    actual[int(row["label"])][int(flagged)] += 1
                self.assertEqual(actual, expected)
        source = self.root / report["measurement_id"]
        shutil.copytree(out, source)
        destination = self.root / "export"
        destination.mkdir()
        export(source, destination, False)
        self.assertIn("A &lt; B", (destination / "dashboard.html").read_text(encoding="utf-8"))
        (source / "predictions.csv").write_bytes(b"changed")
        with self.assertRaises(ValueError):
            export(source, destination, True)
