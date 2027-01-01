"""Recompute offline game results, including replay, round order and state checks."""
import argparse
import csv
import json
from math import isfinite
from pathlib import Path
from statistics import geometric_mean, median

from compare import METRICS, REPLAY, orders


def read(path):
    meta = json.loads(path.read_bytes())
    samples = path.with_name("samples.csv") if path.name == "summary.json" else path.with_suffix(".csv")
    controls = ["core", "native"]
    variants = list(meta["variants"])
    labels = controls + variants
    if meta["replay"] != dict.fromkeys(labels, REPLAY):
        raise ValueError(f"{path}: incorrect replay or missing engine")
    schedule = meta["orders"]
    timed = labels if schedule == orders(labels) else variants
    tracks = meta["tracks"]
    if (schedule != orders(timed) or not timed or not tracks or len(set(tracks)) != len(tracks)
            or meta["rounds"] < 1 or set(meta["answers"]) != set(map(str, tracks))):
        raise ValueError(f"{path}: invalid schedule")
    fields = [*METRICS, "process_ms", "peak_bytes"]
    data = {}
    with samples.open(encoding="utf8", newline="") as stream:
        rows = csv.DictReader(stream)
        for r in range(meta["rounds"]):
            for i in range(len(tracks)):
                index = (i + r) % len(tracks)
                track = tracks[index]
                for pos, engine in enumerate(schedule[(r + index) % len(schedule)], 1):
                    process = None
                    for mode in ("solo", "split"):
                        row = next(rows, None)
                        key = (r + 1, track, pos, engine, mode, meta["answers"][str(track)][mode])
                        if not row or key != (int(row["round"]), int(row["track"]), int(row["order"]),
                                              row["engine"], row["mode"], row["state"]):
                            raise ValueError(f"{samples} line {rows.line_num}: expected {key}")
                        values = {k: float(row[k]) for k in fields}
                        pair = (values["process_ms"], values["peak_bytes"])
                        if ((process and pair != process) or min(pair) <= 0 or values["tick_ms"] <= 0
                                or any(not isfinite(x) or x < 0 for x in values.values())
                                or any(not values[k].is_integer() for k in fields if k.endswith("_bytes"))):
                            raise ValueError(f"{samples} line {rows.line_num}: inconsistent metrics")
                        process = pair
                        by_engine = data.setdefault(f"{track}-{mode}", {})
                        by_engine.setdefault(engine, []).append(values)
        if next(rows, None) is not None:
            raise ValueError(f"{samples}: extra rows")
    medians = {key: {e: {k: median(row[k] for row in group) for k in fields}
                     for e, group in engines.items()} for key, engines in data.items()}
    if medians != meta["medians"]:
        raise ValueError(f"{path}: incorrect medians")
    return meta, data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt", type=Path)
    args = parser.parse_args()
    meta, data = read(args.receipt)
    base, *candidates = meta["variants"]
    print(f"{meta['rounds']} verified rounds, {len(data)} track/mode pairs")
    for candidate in candidates:
        for metric in ["tick_ms", "tick_p95_ms", "draw_ms", "peak_bytes"]:
            # Both modes run in one process. Count the process peak only
            # once per track and round, after verifying that the rows agree.
            keys = [k for k in data if metric != "peak_bytes" or k.endswith("-solo")]
            ratios = [meta["medians"][k][candidate][metric] / meta["medians"][k][base][metric] for k in keys]
            pairs = [new[metric] / old[metric] for k in keys
                     for new, old in zip(data[k][candidate], data[k][base])]
            print(f"{candidate}/{base} {metric} geomean {geometric_mean(ratios)-1:+.2%}, "
                  f"paired median {median(pairs)-1:+.2%}, lower in {sum(x < 1 for x in pairs)}/{len(pairs)}")


if __name__ == "__main__":
    main()
