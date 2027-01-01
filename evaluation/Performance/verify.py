"""Recompute the reported Windows medians, changes and paired time ratios."""
from argparse import ArgumentParser
import csv
from itertools import combinations
import json
from math import isfinite
from pathlib import Path
from statistics import geometric_mean, median

from measure import WORK, PUBLIC, PROBES, SIMULATION, RESOURCES, engine_orders


def engines_in_order(meta):
    if "native_unavailable" in meta:
        if not (meta["native_unavailable"].strip() and meta.get("coreclr")
                and set(meta["work"]) <= (PROBES | RESOURCES).keys()):
            raise ValueError("Unsupported omission of the NativeAOT control")
        return ["coreclr", *meta["variants"]]
    return ["native", *(["coreclr"] if meta.get("coreclr") else []), *meta["variants"]]


def read(path):
    samples = path.with_name("samples.csv") if path.name == "summary.json" else path.with_suffix(".csv")
    meta = json.loads(path.read_text(encoding="utf8"))
    cases = list(meta["work"])
    variants = meta["variants"]
    labels = engines_in_order(meta)
    if not cases or not 1 <= len(variants) <= 3 or len(set(labels)) != len(labels) or meta["rounds"] < 1:
        raise ValueError(f"{path}: invalid comparison")
    work = WORK | PUBLIC | PROBES | SIMULATION | RESOURCES
    if {case: work[case] for case in cases} != meta["work"]:
        raise ValueError(f"{path}: changed iteration counts")
    if set(meta["answers"]) != set(cases) or set(meta["median_ms"]) != set(cases):
        raise ValueError(f"{path}: inconsistent cases")
    orders = engine_orders(labels, meta.get("coreclr"))
    times = {case: {k: [] for k in labels} for case in cases}
    with samples.open(encoding="utf8", newline="") as f:
        rows = csv.DictReader(f)
        for r in range(meta["rounds"]):
            start = r * 3 % len(cases)
            for case in cases[start:] + cases[:start]:
                order = orders[(r + cases.index(case)) % len(orders)]
                for pos, label in enumerate(order, 1):
                    row = next(rows, None)
                    if row is None:
                        raise ValueError(f"{samples}: missing {case}/{label} in round {r + 1}")
                    key = int(row["round"]), row["case"], int(row["order"]), row["engine"]
                    result = [int(row["warm"]), int(row["result"])]
                    ticks, hz = int(row["ticks"]), int(row["frequency"])
                    wall = float(row["wall_ms"])
                    if (key != (r + 1, case, pos, label) or int(row["work"]) != work[case]
                            or result != meta["answers"][case] or min(ticks, hz) <= 0
                            or min(int(row["allocated"]), int(row["collections"])) < 0
                            or (row.get("peak_bytes") and int(row["peak_bytes"]) <= 0)
                            or not isfinite(wall) or wall <= 0
                            or float(row["ms"]) != ticks * 1000 / hz):
                        raise ValueError(f"{samples} line {rows.line_num}: inconsistent sample for {key}")
                    times[case][label].append(ticks * 1000 / hz)
        if next(rows, None) is not None:
            raise ValueError(f"{samples}: unexpected extra results")
    for name, data in times.items():
        if {k: median(v) for k, v in data.items()} != meta["median_ms"][name]:
            raise ValueError(f"{path}: wrong medians for {name}")
    return meta, times


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("receipts", type=Path, nargs="*", help="summary.json or saved JSON/CSV pair")
    args = parser.parse_args()
    folder = Path(__file__).parent / "results/win-x64"
    paths = args.receipts or sorted(p.with_suffix(".json") for p in folder.glob("*.csv"))
    if not paths:
        parser.error("No timing receipts")
    common, engines, answers = {}, {}, {}
    for path in paths:
        meta, times = read(path)
        if common.setdefault("references", meta.get("references")) != meta.get("references"):
            raise ValueError(f"{path}: mismatched managed references")
        for key in ("input", "native", "affinity", "settings"):
            if common.setdefault(key, meta[key]) != meta[key]:
                raise ValueError(f"{path}: mismatched {key}")
        for label, build in meta["variants"].items():
            if (engines.setdefault(label, build) != build
                    or common.setdefault("coreLib", build["coreLib"]) != build["coreLib"]):
                raise ValueError(f"{path}: inconsistent build for {label}")
        for case, expected in meta["answers"].items():
            if answers.setdefault(case, expected) != expected:
                raise ValueError(f"{path}: inconsistent reference result for {case}")
        labels = engines_in_order(meta)
        print(f"{path.name} {meta['rounds']} rounds, incremental={meta['incremental']}, milliseconds")
        for base, target in combinations(list(meta["variants"]) if len(meta["variants"]) > 1 else labels, 2):
            print("case", *labels, f"{target}/{base} change, paired change")
            ratios = []
            for case, values in times.items():
                m = meta["median_ms"][case]
                ratios.append(m[target] / m[base])
                paired = median(a / b for a, b in zip(values[target], values[base]))
                print(case, *(f"{m[k]:.2f}" for k in labels), f"{ratios[-1]-1:+.2%}", f"{paired-1:+.2%}")
            print(f"geometric mean of time ratios {geometric_mean(ratios):.5f}")


if __name__ == "__main__":
    main()
