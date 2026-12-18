"""Reproduce the pooled process-group experiment and export the selected v2 model."""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
from importlib.metadata import version
import json
from pathlib import Path
import platform

import joblib
from threadpoolctl import threadpool_limits

from compare_process_event_models import compare
from process_event_features import MODEL_PATH, METADATA_PATH, REPO_ROOT
from process_event_sequence import FEATURE_COLUMNS, SCHEMA, SCHEMA_HASH, REPRESENTATION
from train_process_event_model import sha256


def export_selected(report, artifact):
    # A changed selection needs a new reviewed runtime contract, not a silent fallback.
    if (artifact["representation"] != "sequence128" or artifact["policy"] != "max"
            or type(artifact["model"]).__name__ != "RandomForestClassifier"):
        raise ValueError("Selected model is not supported by the v2 runtime; review the comparison before deployment")
    if artifact["feature_columns"] != FEATURE_COLUMNS:
        raise ValueError("Selected model does not match the v2 feature contract")
    MODEL_PATH.parent.mkdir(parents=True, exist_ok=True)
    baseline_path = MODEL_PATH.with_name("silrad_process_events_v1_baseline.joblib")
    if MODEL_PATH.exists() and not baseline_path.exists():
        previous = joblib.load(MODEL_PATH)
        if previous.get("representation") == "silrad_process_events_v1":
            baseline_path.write_bytes(MODEL_PATH.read_bytes())
    bundle = {"representation": REPRESENTATION, "schema_hash": SCHEMA_HASH, "feature_columns": FEATURE_COLUMNS,
              "warn_threshold": artifact["warn_threshold"], "block_threshold": artifact["block_threshold"],
              "model": artifact["model"], "confirmation_policy": "max"}
    joblib.dump(bundle, MODEL_PATH)
    report.update(representation=REPRESENTATION, schema_hash=SCHEMA_HASH, schema=SCHEMA,
                  model_sha256=sha256(MODEL_PATH), exported_at=datetime.now(timezone.utc).isoformat(),
                  data_policy="Only published SILRAD data; pooled 60/20/20 process-group split",
                  test_was_previously_used_for_v1_evaluation=True,
                  model_parameters=artifact["model"].get_params(),
                  feature_importance=dict(zip(FEATURE_COLUMNS, artifact["model"].feature_importances_.tolist()))
                    if hasattr(artifact["model"], "feature_importances_") else None,
                  environment={"python": platform.python_version(), **{name:version(name) for name in
                    ["numpy","pandas","scikit-learn","joblib","threadpoolctl"]}})
    METADATA_PATH.write_text(json.dumps(report,indent=2)+'\n',encoding="utf-8")
    destination = REPO_ROOT / "ml-python/reports/silrad_process_events_optimized_metrics.json"
    destination.write_text(json.dumps(report,indent=2)+'\n',encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--from-comparison", type=Path, help="Export an already frozen and evaluated comparison without reselecting")
    args = parser.parse_args()
    if args.from_comparison:
        report=json.loads(args.from_comparison.read_text(encoding="utf-8"))
        artifact_path=REPO_ROOT / "artifacts" / f"{args.from_comparison.stem}.joblib"
        if sha256(artifact_path)!=report["selected_artifact_sha256"]:
            raise ValueError("Frozen candidate checksum mismatch")
        artifact=joblib.load(artifact_path)
    else:
        with threadpool_limits(limits=1):
            report,artifact=compare(REPO_ROOT / "artifacts/pooled_process_event_model_selection.json", True, "pooled")
    if report["protocol"] != "pooled" or "test_block" not in report:
        raise ValueError("An evaluated pooled comparison is required")
    export_selected(report,artifact)
    print(json.dumps({key:report[key] for key in ["selected","test_block","same_partition_baseline_block"]},indent=2))
