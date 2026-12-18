"""Paired SILRAD v2 measurements, with installed or independently refitted models."""
from datetime import datetime, timezone
import hashlib
from html import escape
from importlib.metadata import version
import io
import json

import numpy as np
from threadpoolctl import threadpool_limits

from compare_process_event_models import windows, confirmed_scores
from controller_measurements import CLUSTER_INPUTS, write_json
from controller_progress import write_progress
from process_event_inference import ProcessEventModelState
from process_event_features import read_processes
from process_event_sequence import FEATURE_COLUMNS, REPRESENTATION, SCHEMA_HASH, SCHEMA
from process_model_registry import MODELS, model_files
from silrad_replay import digest, load_partitions, save_csv
from silrad_replay_report import rate
from train_process_event_model import metrics


def evaluate_model(root, key, expected_hash, reference, dataset, unseen):
    state = ProcessEventModelState(REPRESENTATION)
    state.load_selected(root, key)
    meta = json.loads(model_files(root, key)[1].read_text(encoding="utf-8"))
    if (not state.model_loaded or state.model_sha256 != expected_hash or meta["model_sha256"] != expected_hash
            or any(meta[k] != reference[k] for k in ("source_sha256", "test_sha256", "protocol",
                                                       "partition_group_counts", "test_data_audit"))):
        raise ValueError(f"{MODELS[key][0]} – eltérő modell vagy tesztfelosztás. {state.load_error or ''}")
    features, labels, guids = dataset
    probs = state.bundle["model"].predict_proba(features)[:, 1]
    if not np.isfinite(probs).all():
        raise ValueError("Érvénytelen modellpontszám.")
    y, scores = confirmed_scores(labels, guids, probs, "max")
    result = {"model_id": key, "name": MODELS[key][0], "model_sha256": expected_hash}
    for level in ("warn", "block"):
        threshold = state.bundle[level + "_threshold"]
        result[level] = metrics(y, scores, threshold)
        if result[level]["confusion_matrix"] != meta["test_" + level]["confusion_matrix"]:
            raise ValueError(f"{result['name']} – eltérés a mentett teszteredménytől.")
        result["unseen_" + level] = metrics(y[unseen], scores[unseen], threshold)
    return result, scores


def record_scores(rows, result, peaks):
    key = result["model_id"]
    matrices = {level: [[0, 0], [0, 0]] for level in ("warn", "block")}
    for row, score in zip(rows, peaks, strict=True):
        row[key + "_max"] = float(score)
        decision = ("block" if score >= result["block"]["threshold"] else
                    "warn" if score >= result["warn"]["threshold"] else "allow")
        row[key + "_decision"] = decision
        matrices["warn"][row["label"]][int(decision != "allow")] += 1
        matrices["block"][row["label"]][int(decision == "block")] += 1
    if any(result[level]["confusion_matrix"] != matrix for level, matrix in matrices.items()):
        raise ValueError(f"{result['name']} – a csoportonkénti döntések eltérnek a mérési összesítéstől.")


def installed_comparison(root, plan, progress):
    progress("prepare", "A SILRAD-felosztás ellenőrzése")
    reference, fit, cal, test = load_partitions(root)
    known = {tuple(codes) for _, _, codes in fit + cal}
    unseen = np.array([tuple(codes) not in known for _, _, codes in test.values()])
    progress("agent", "A közös eseményablakok képzése")
    dataset = windows(list(test.values()), "sequence128")
    rows = [{"group": name, "label": label, "events": len(codes), "unseen_sequence": bool(new)}
            for (name, (_, label, codes)), new in zip(test.items(), unseen, strict=True)]
    results = []
    with threadpool_limits(limits=1):
        for i, key in enumerate(MODELS):
            progress("measurement", MODELS[key][0], current=i, total=len(MODELS), unit="modell")
            result, peaks = evaluate_model(root, key, plan["model_hashes"][key], reference, dataset, unseen)
            record_scores(rows, result, peaks)
            results.append(result)
    progress("drain", "Mindhárom modell eredménye ellenőrizve", current=3, total=3, unit="modell")
    report = dict(source_sha256=reference["source_sha256"], source_file=reference["source_file"],
                  protocol="pooled", split_seed=42, schema_hash=SCHEMA_HASH, representation=REPRESENTATION,
                  min_events=SCHEMA["min_events"], stride_events=SCHEMA["stride_events"],
                  partition_group_counts=reference["partition_group_counts"], groups=len(rows),
                  unseen_groups=int(unseen.sum()), events=sum(r["events"] for r in rows),
                  windows=len(dataset[0]), models=results, offline_verified=True)
    progress("reports", "A teljes teszthalmaz és az új eseménysorok összevetése")
    return report, rows, None


def clustered_comparison(root, plan, progress):
    from improve_process_event_model import (count_partition, signature, study_partitions, study_weights,
                                            threshold_for_fpr)
    from train_process_variants import new_v2_model, scores

    progress("prepare", "A SILRAD-adatok ellenőrzése és az azonos eseménysorok csoportosítása")
    raw = {key: (root / path).read_bytes() for key, path in CLUSTER_INPUTS.items()}
    hashes = {key: hashlib.sha256(data).hexdigest() for key, data in raw.items()}
    if hashes != plan["input_hashes"]:
        raise ValueError("A SILRAD-adatok vagy a kísérleti terv az indítás óta megváltozott.")
    study = json.loads(raw["study"])
    source = (root / CLUSTER_INPUTS["source"]).name
    budgets = {level: study[level + "_calibration_max_fpr"] for level in ("warn", "block")}
    if (study["source"] != source or study["confirmation_policy"] != "max"
            or study["split_seed"] != 20261209 or budgets != {"warn": .1, "block": 0.}):
        raise ValueError("A kísérleti terv eltér a rögzített sorozatklaszteres felosztástól vagy kalibrációtól.")
    processes, audit, _ = read_processes(io.BytesIO(raw["source"]))
    fit, cal, test = study_partitions(processes, study["split_seed"])
    parts = {"fitting": fit, "calibration": cal, "test": test}
    if (sum(map(len, parts.values())) != len(processes)
            or len({p[0] for part in parts.values() for p in part}) != len(processes)
            or any({p[1] for p in part} != {0, 1} for part in parts.values())):
        raise ValueError("A felosztás hiányos, ismétlődő csoportot tartalmaz vagy hiányzik egy osztály.")
    partitions = [{"partition": name, "group": f"{name[0].upper()}{index:03}", "label": label,
                   "events": len(codes), "guid_sha256": hashlib.sha256(guid.encode()).hexdigest(),
                   "sequence_sha256": signature(codes)}
                  for name, part in parts.items() for index, (guid, label, codes) in enumerate(part, 1)]
    rows = [dict(row, unseen_sequence=True) for row in partitions if row["partition"] == "test"]
    progress("agent", "A közös tanító- és kalibrációs ablakok előállítása")
    x, y, guids = windows(fit, "sequence128")
    if list(x.columns) != list(FEATURE_COLUMNS):
        raise ValueError("Hibás SILRAD v2 jellemzősorrend.")
    weights = study_weights(fit, y, guids, "guid")
    calibration = windows(cal, "sequence128")
    frozen = []
    for index, key in enumerate(MODELS):
        progress("measurement", MODELS[key][0] + " tanítása és kalibrálása",
                 current=index, total=len(MODELS), unit="modell")
        model = new_v2_model(key)
        model.fit(x, y, sample_weight=weights)
        labels, peaks = scores(model, calibration)
        if not np.isfinite(peaks).all():
            raise ValueError("Érvénytelen kalibrációs pontszám.")
        thresholds = {level: threshold_for_fpr(labels, peaks, budget) for level, budget in budgets.items()}
        thresholds["warn"] = min(thresholds["warn"], thresholds["block"])
        calibrated = {level: metrics(labels, peaks, threshold) for level, threshold in thresholds.items()}
        if any(calibrated[level]["false_positive_rate"] > budget for level, budget in budgets.items()):
            raise ValueError("A kalibrációs tévesjelzés-korlát nem teljesült.")
        frozen.append((key, model, calibrated))

    # All three models and thresholds are fixed before any test predictions are made.
    progress("drain", "A három modell pontozása azonos tesztablakokon")
    testing = windows(test, "sequence128")
    if list(dict.fromkeys(testing[2])) != [p[0] for p in test]:
        raise ValueError("A tesztablakok csoportsorrendje hibás.")
    results = []
    for key, model, calibrated in frozen:
        labels, peaks = scores(model, testing)
        if not np.isfinite(peaks).all() or labels.tolist() != [row["label"] for row in rows]:
            raise ValueError("Érvénytelen tesztpontszám vagy csoportsorrend.")
        result = dict(model_id=key, name=MODELS[key][0], model_parameters=model.get_params(),
                      model_class=type(model).__name__, calibration=calibrated)
        for level in budgets:
            result[level] = metrics(labels, peaks, calibrated[level]["threshold"])
        record_scores(rows, result, peaks)
        results.append(result)
    progress("reports", "A találatok és téves jelzések ellenőrzése")
    counts = {name: count_partition(part) for name, part in parts.items()}
    report = dict(source_file=source, source_sha256=hashes["source"], plan_sha256=hashes["study"],
                  protocol="sequence_cluster", split_seed=study["split_seed"], partitions=counts,
                  partition_policy=study["partition_policy"], cluster_policy=study["cluster_policy"],
                  calibration_max_fpr=budgets, confirmation_policy="max", weighting="guid",
                  guid_overlap=0, complete_sequence_overlap=0, data_audit=audit,
                  schema_hash=SCHEMA_HASH, representation=REPRESENTATION, feature_count=len(FEATURE_COLUMNS),
                  min_events=SCHEMA["min_events"], stride_events=SCHEMA["stride_events"],
                  window_events=SCHEMA["window_events"], groups=len(rows), events=counts["test"]["events"],
                  windows=len(testing[0]), models=results, model_training_performed=True,
                  previously_inspected_dataset=True, family_generalization_verified=False,
                  environment={n: version(n) for n in ("numpy", "pandas", "scikit-learn")},
                  offline_verified=True)
    return report, rows, partitions


def run_comparison(root, runtime, plan):
    def progress(phase, detail, **kwargs):
        write_progress(root, plan["id"], phase, detail, **kwargs)

    start = datetime.now(timezone.utc)
    mode = plan["request"]["mode"]
    if mode == "cluster_model_comparison":
        with threadpool_limits(limits=1):
            report, rows, partitions = clustered_comparison(root, plan, progress)
    else:
        report, rows, partitions = installed_comparison(root, plan, progress)
    identifier = plan["id"] + "_" + mode
    title = plan["request"]["name"].strip() or plan["title"]
    report.update(measurement_id=identifier, measurement_name=title, mode=mode)
    out = runtime / "logs"
    out.mkdir()
    if partitions is not None:
        save_csv(out / "partitions.csv", partitions)
    save_csv(out / "predictions.csv", rows)
    write_json(out / "model_comparison_report.json", report)
    progress("export", "Összehasonlító riport mentése")
    write_reports(out, report)
    finished = datetime.now(timezone.utc)
    write_json(out / "export_manifest.json", {"measurement_id": identifier,
               "files": {p.name: {"status": "included", "sha256": digest(p)} for p in out.iterdir()}})
    write_json(out / "run_metadata.json", dict(measurement_id=identifier, measurement_name=title,
               measurement_type=plan["title"], mode=mode, protocol=report["protocol"], status="completed", dry_run=True,
               active_profile=plan["request"]["profile"], started_at=start.isoformat(), finished_at=finished.isoformat(),
               duration_seconds=(finished-start).total_seconds(), data_quality="complete", scenario_run_ids=[]))


def write_reports(directory, report, *, dashboard_only=False):
    title = report["measurement_name"]
    clustered = report["protocol"] == "sequence_cluster"
    split = "Sorozatklaszteres felosztás" if clustered else "GUID-felosztás"
    subtitle = f"SILRAD v2 · {split} · {report['measurement_id']}"
    totals = f"{report['groups']} folyamatcsoport · {report['events']} esemény · {report['windows']} közös ablak"
    note = ("Csoportonként a legnagyobb pontszám számít. A jelzés a blokkolási javaslatot is tartalmazza. "
            "A küszöböket külön kalibrációs halmazon választottuk. A mérés során egyetlen folyamat sem állt le.")
    page = ['<!doctype html><html lang="hu"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">',
            '<title>SILRAD modell-összehasonlítás</title><style>body{font:16px/1.5 system-ui;color:#17283b;max-width:70rem;margin:3rem auto;padding:0 1rem}',
            'h1{font-size:1.75rem;overflow-wrap:anywhere}h2{font-size:1.12rem;margin-top:2rem}p,summary{color:#536474}div{overflow:auto}',
            'table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}th,td{text-align:right;white-space:nowrap;padding:.7rem;border-bottom:1px solid #d6dee6}',
            'th:first-child,td:first-child{text-align:left}th{background:#f1f5f9}code{overflow-wrap:anywhere}@media print{body{font-size:10pt}tr{break-inside:avoid}}</style>',
            f"<p>{escape(subtitle)}</p><h1>{escape(title)}</h1><p>{totals}</p>"]
    lines = ["# " + title, "", subtitle, "", totals, ""]
    headers = ["Modell", "Küszöb", "Felismerés", "Téves jelzés", "Kihagyott", "Precizitás"]
    sections = [("block", "Blokkolási javaslat"), ("warn", "Legalább figyelmeztetés")]
    sources = [(report["source_file"], report["source_sha256"])]
    if clustered:
        parts = report["partitions"]
        details = (f"Tanítás {parts['fitting']['groups']} · Kalibráció {parts['calibration']['groups']} · "
                   f"Teszt {parts['test']['groups']} csoport ({parts['test']['sequence_clusters']} különböző eseménysor). "
                   "A részhalmazok között nincs azonos teljes eseménysor.")
        note += (" A kalibrációban a blokkolási javaslatok téves pozitív arányának felső határa 0%, "
                 "a figyelmeztetéseké 10%. A tesztarány ettől eltérhet. A mérés korábban vizsgált adatokon futott.")
        sources.extend([("Kísérleti terv", report["plan_sha256"]), ("V2 séma", report["schema_hash"])])
        page.append(f"<p>{details}</p>")
        lines.extend([details, ""])
    else:
        sections.extend([("unseen_block", f"Blokkolási javaslat új eseménysorokon · {report['unseen_groups']} csoport"),
                         ("unseen_warn", "Legalább figyelmeztetés új eseménysorokon")])
        note += " Az új eseménysorok teljes kódsorozata sem a tanító-, sem a kalibrációs részben nem fordult elő. Ez a teszthalmaz részhalmaza."
        sources.extend((m["name"], m["model_sha256"]) for m in report["models"])
    for field, heading in sections:
        page.append(f"<h2>{heading}</h2><div><table><thead><tr>" +
                    "".join(f"<th>{h}</th>" for h in headers) + "</tr></thead><tbody>")
        lines.extend(["## " + heading, "", "| " + " | ".join(headers) + " |", "|---|---|---|---|---|---|"])
        for model in report["models"]:
            result = model[field]
            (tn, fp), (fn, tp) = result["confusion_matrix"]
            values = [model["name"], f"{result['threshold']:.4f}".replace(".", ","), rate(tp, tp+fn),
                      rate(fp, tn+fp), str(fn), rate(tp, tp+fp)]
            page.append("<tr>" + "".join(f"<td>{escape(v)}</td>" for v in values) + "</tr>")
            lines.append("| " + " | ".join(values) + " |")
        page.append("</tbody></table></div>")
        lines.append("")
    page.append(f"<p>{note}</p><details><summary>Forrás és SHA-256 lenyomatok</summary>")
    for name, value in sources:
        page.append(f"<p>{escape(name)} <code>{escape(value)}</code></p>")
    (directory / "dashboard.html").write_text("".join(page) + "</details></html>", encoding="utf-8")
    if not dashboard_only:
        (directory / "measurement_summary.md").write_text("\n".join(lines + [note, ""]), encoding="utf-8")
