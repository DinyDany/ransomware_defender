"""Self-contained reports from one verified SILRAD replay archive."""
from __future__ import annotations

import hashlib
from html import escape
import json
from pathlib import Path
import shutil
from statistics import median


def rate(numerator, denominator):
    if not denominator:
        return "–"
    return f"{numerator}/{denominator} ({numerator/denominator:.2%})".replace(".", ",")


def timing(rows, key):
    hits = [r[key] for r in rows if r["label"] == 1 and r[key] is not None]
    return f"{median(hits):g}." if hits else "–"


def write_reports(directory, report, *, dashboard_only=False):
    rows = report["results"]
    title = report["measurement_name"]
    totals = (f"{len(rows)} folyamatcsoport · {report['events']} esemény · {report['windows']} értékelt ablak")
    subtitle = f"SILRAD v2 · Tesztadatok visszajátszása · {report['measurement_id']}"
    if report.get("model_name"):
        subtitle += " · " + report["model_name"]
    note = "Az agent és az offline modell minden ablaknál egyezett. A blokkolás javaslat, beavatkozás nem történt."
    method = ("Az első jelzés a figyelmeztetési vagy a blokkolási küszöb első elérése. "
              "A sorszámot csoportonként, a megtartott események között számoljuk. "
              "A medián csak a jelzett rosszindulatú csoportokra vonatkozik. A vonás hiányzó találatot vagy üres osztályt jelöl.")
    headers = ["Döntési szint", "Küszöb", "Felismerés", "Téves jelzés", "Első találat mediánja"]
    metrics = []
    for level, name, field, threshold in (("signal", "Legalább figyelmeztetés", "first_signal", "warn_threshold"),
                                          ("block", "Blokkolási javaslat", "first_block", "block_threshold")):
        (tn, fp), (fn, tp) = report[level + "_matrix"]
        metrics.append([name, f"{report[threshold]:.4f}".replace(".", ","), rate(tp, tp+fn), rate(fp, fp+tn), timing(rows, field)])

    labels = ["Jóindulatú", "Rosszindulatú"]
    decisions = {"allow": "Engedélyezés", "warn": "Figyelmeztetés", "block": "Blokkolási javaslat"}
    outcomes = [["Helyes negatív", "Téves pozitív"], ["Kihagyott", "Találat"]]
    details = []
    for row in rows:
        details.append([row["group"], labels[row["label"]], row["events"], row["first_signal"] or "–",
                        row["first_block"] or "–", f"{row['max_score']:.4f}".replace(".", ","),
                        decisions[row["decision"]], outcomes[row["label"]][row["predicted"]]])

    def table(columns, records):
        th = "".join(f'<th scope="col">{escape(h)}</th>' for h in columns)
        tr = "".join("<tr>" + "".join(f"<td>{escape(str(v))}</td>" for v in values) + "</tr>" for values in records)
        return f'<div class="scroll"><table><thead><tr>{th}</tr></thead><tbody>{tr}</tbody></table></div>'

    page = """<!doctype html><html lang="hu"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1"><title>SILRAD v2 · Visszajátszás</title>
<style>
body{margin:0;color:#24292f;background:white;font:15px/1.5 "Segoe UI",sans-serif}
main{max-width:1180px;padding:clamp(16px,4vw,48px);margin:auto}h1{font-size:1.75rem;margin:.5rem 0}
h2{font-size:1.15rem;margin:2rem 0 .6rem}p,h1{overflow-wrap:anywhere}
.meta{color:#57606a;font-size:.88rem;margin:0}p{max-width:94ch}
.scroll{overflow-x:auto}table{border-collapse:collapse;font-size:.92rem;width:100%;font-variant-numeric:tabular-nums}
th,td{text-align:left;padding:.6rem .75rem;white-space:nowrap;border-bottom:1px solid #d8dee4}
th{font-weight:600;background:#f6f8fa}tbody tr:hover{background:#f3f7fc}
summary{cursor:pointer;color:#0969da}details{margin-top:1.2rem}code{overflow-wrap:anywhere}
@media print{@page{size:A4 landscape;margin:12mm}main{padding:0}table{font-size:9pt}.scroll{overflow:visible}
th,td{padding:4pt}tr{break-inside:avoid}h2{break-after:avoid}}
</style></head><body><main>"""
    page += f'<p class="meta">{escape(subtitle)}</p><h1>{escape(title)}</h1><p>{totals}</p>'
    page += table(headers, metrics) + f"<p>{note}</p><p class='meta'>{method}</p>"
    page += "<h2>Eredmények csoportonként</h2>"
    page += table(["Csoport", "Címke", "Események", "Első jelzés", "Első blokk", "Maximum", "Legmagasabb szint",
                   "Blokkolás értékelése"], details)
    if report.get("timeline"):
        page += "<h2>A döntések sorrendje</h2>"
        page += table(["Esemény sorszáma", "Pontszám", "Döntés"],
                      [[r["position"], f"{r['probability']:.4f}".replace(".", ","), decisions[r["decision"]]]
                       for r in report["timeline"]])
    page += '<details><summary>Adatforrás és modell</summary>'
    for name, key in (("Forrás", "source_file"), ("Adatok SHA-256", "source_sha256"), ("Modell SHA-256", "model_sha256")):
        page += f'<p>{name} <code>{escape(report[key])}</code></p>'
    (directory / "dashboard.html").write_text(page + "</details></main></body></html>", encoding="utf-8")
    if not dashboard_only:
        lines = ["# SILRAD v2 esemény-visszajátszás", "", subtitle, "", totals, "",
                 "| " + " | ".join(headers) + " |", "|---|---|---|---|---|"]
        lines.extend("| " + " | ".join(values) + " |" for values in metrics)
        lines.extend(["", note, "", method, "", "A csoportonkénti eredmények a predictions.csv fájlban, "
                      "az ablakonkénti döntések a replay_windows.csv fájlban találhatók.", ""])
        (directory / "measurement_summary.md").write_text("\n".join(lines), encoding="utf-8")


def export(source, destination, dashboard_only):
    def load(name):
        path = source / name
        if not path.resolve().is_relative_to(source.resolve()):
            raise ValueError("Érvénytelen mérési forrás.")
        return json.loads(path.read_text(encoding="utf-8-sig"))

    metadata = load("run_metadata.json")
    manifest = load("export_manifest.json")
    comparison = source.name.endswith("_model_comparison")
    clustered = source.name.endswith("_cluster_model_comparison")
    mode = "cluster_model_comparison" if clustered else "model_comparison" if comparison else "silrad_replay"
    names = ["model_comparison_report.json" if comparison else "silrad_replay_report.json", "predictions.csv"]
    if clustered:
        names.append("partitions.csv")
    renderer = write_reports
    if comparison:
        from process_model_comparison import write_reports as renderer
    else:
        names.append("replay_windows.csv")
    report = load(names[0])
    if (metadata["status"] != "completed" or metadata["mode"] != mode or report["mode"] != mode
            or any(item["measurement_id"] != source.name for item in (metadata, manifest, report))
            or (comparison and report["protocol"] != ("sequence_cluster" if clustered else "pooled"))
            or not report["offline_verified"]):
        raise ValueError("Csak azonos méréshez tartozó befejezett visszajátszás exportálható.")
    for name in names:
        path = source / name
        if (not path.resolve().is_relative_to(source.resolve())
                or hashlib.sha256(path.read_bytes()).hexdigest() != manifest["files"][name]["sha256"]):
            raise ValueError("A visszajátszás eredményfájlja megváltozott.")
    if not dashboard_only:
        for name in names:
            shutil.copyfile(source / name, destination / name)
    renderer(destination, report, dashboard_only=dashboard_only)


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--dashboard-only", action="store_true")
    args = parser.parse_args()
    export(args.source, args.destination, args.dashboard_only)
