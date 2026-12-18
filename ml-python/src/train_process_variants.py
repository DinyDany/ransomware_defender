"""Fit two deployable classifiers on the exact SILRAD v2 development groups."""
from datetime import datetime, timezone
from importlib.metadata import version
import json
from contextlib import ExitStack
from uuid import uuid4

import joblib
from threadpoolctl import threadpool_limits

from compare_process_event_models import confirmed_scores, fit_model, make_model, windows
from process_event_features import REPO_ROOT
from process_event_inference import ProcessEventModelState
from process_event_sequence import FEATURE_COLUMNS, REPRESENTATION, SCHEMA, SCHEMA_HASH
from process_model_registry import MODELS, model_files
from silrad_replay import digest, load_partitions
from train_process_event_model import metrics, select_threshold


V2_CANDIDATES = {"random_forest": "rf_group_balanced", "extra_trees": "extra_trees_regularized",
                 "hist_gradient": "hist_gradient"}


def new_v2_model(key):
    model = make_model(V2_CANDIDATES[key])
    if key == "hist_gradient":
        # Do not let early stopping introduce a window-level random split.
        model.set_params(early_stopping=False)
    return model


def scores(model, dataset):
    features, labels, groups = dataset
    return confirmed_scores(labels, groups, model.predict_proba(features)[:, 1], "max")


def train(root=REPO_ROOT):
    reference, fit, cal, test = load_partitions(root)
    with threadpool_limits(limits=1), ExitStack() as cleanup:
        suffix = "." + uuid4().hex + ".tmp"
        training = windows(fit, "sequence128")
        calibration = windows(cal, "sequence128")
        frozen = {}
        for key in ("extra_trees", "hist_gradient"):
            print(f"{MODELS[key][0]} – {len(fit)} tanító- és {len(cal)} kalibrációs csoport", flush=True)
            model = new_v2_model(key)
            fit_model(model, V2_CANDIDATES[key], *training)
            labels, peaks = scores(model, calibration)
            warn = select_threshold(labels, peaks, .10)
            block = max(warn, select_threshold(labels, peaks, .01))
            frozen[key] = dict(model_id=key, model=model, representation=REPRESENTATION,
                               schema_hash=SCHEMA_HASH, feature_columns=FEATURE_COLUMNS,
                               warn_threshold=warn, block_threshold=block, confirmation_policy="max")

        testing = windows(list(test.values()), "sequence128")
        targets = []
        for key, bundle in frozen.items():
            path, info = model_files(root, key)
            binary, metadata = path.with_suffix(suffix), info.with_suffix(suffix)
            for staged in (binary, metadata):
                cleanup.callback(staged.unlink, missing_ok=True)
            joblib.dump(bundle, binary)
            labels, peaks = scores(bundle["model"], testing)
            data = {field: reference[field] for field in (
                "source_file", "source_sha256", "test_sha256", "partition_group_counts", "protocol",
                "test_data_audit", "training_data_audit", "test_was_previously_used_for_v1_evaluation")}
            data.update(model_id=key, representation=REPRESENTATION, schema_hash=SCHEMA_HASH, schema=SCHEMA,
                        split_seed=42, model_sha256=digest(binary), exported_at=datetime.now(timezone.utc).isoformat(),
                        model_parameters=bundle["model"].get_params(), sklearn_version=version("scikit-learn"),
                        calibration={k: bundle[k] for k in ("warn_threshold", "block_threshold")},
                        test_warn=metrics(labels, peaks, bundle["warn_threshold"]),
                        test_block=metrics(labels, peaks, bundle["block_threshold"]))
            metadata.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
            state = ProcessEventModelState(REPRESENTATION)
            state.load(binary, metadata, model_id=key)
            if not state.model_loaded:
                raise ValueError(state.load_error)
            targets.extend([(binary, path), (metadata, info)])
            print(key, data["test_warn"]["confusion_matrix"], data["test_block"]["confusion_matrix"])
        for src, dst in targets:
            src.replace(dst)


if __name__ == "__main__":
    train()
