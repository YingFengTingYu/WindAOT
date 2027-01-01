"""Run original Flipside checks on frozen inputs, one process at a time."""
import argparse
import csv
import json
import os
from pathlib import Path
import re
from statistics import median
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from measure import build_settings, digest, pin
from process_metrics import run_process


APP = "Flipside.Checks"
REPLAY = "All 2660 ticks match the reference on both axles and four wheels. Final state 239D3D68."
ROW = re.compile(
    r"(\d+)\s+(solo|split)\s+(\d+\.\d+)\s*/\s*(\d+\.\d+)\s+(\d+)\s+"
    r"(\d+\.\d+)\s*/\s*(\d+\.\d+)\s+(\d+)\s+([0-9A-F]{8})"
)
METRICS = ["tick_ms", "tick_p95_ms", "tick_bytes", "draw_ms", "draw_p95_ms", "draw_bytes"]


def read_builds(root, variants):
    seed = json.loads((root / "seed.json").read_bytes())
    frozen = root / "frozen"
    native = root / "na" / f"{APP}.exe"
    commands = {"core": ["dotnet", frozen / f"{APP}.dll"], "native": [native]}
    flags = (root / f"seed/obj/{APP}/release_win-x64/native/{APP}.ilc.rsp").read_text(
        encoding="utf-8-sig").splitlines()
    if (digest(native) != seed["native_sha256"] or not {
            "-O", "--instruction-set:x86-64-v2", "--targetarch:x64", "--targetos:win"} <= set(flags)):
        raise ValueError("NativeAOT image or compiler flags changed")
    ilc_inputs = {p.name: p for p in (Path(line[3:].strip('"')) for line in flags if line.startswith("-r:"))}
    ilc_inputs[f"{APP}.dll"] = Path(flags[0].strip('"'))
    assemblies = {}
    for name, checksum in seed["inputs"].items():
        if digest(frozen / name) != checksum:
            raise ValueError(f"Changed frozen input {name}")
        if name.endswith(".dll"):
            if digest(ilc_inputs[name]) != checksum:
                raise ValueError(f"NativeAOT IL mismatch for {name}")
            assemblies[Path(name).stem] = checksum
    meta = dict(seed=seed, variants={})
    for label in variants:
        folder = root / label
        build = json.loads((folder / "build.json").read_bytes())
        project = json.loads((folder / "project/windaot.json").read_bytes())
        pack = project["runtimePack"]
        settings = build_settings(folder)
        exe = folder / "build/bin" / f"{APP}.exe"
        if (pack["rid"] != "win-x64" or pack["baseVersion"] != "11.0.1" or pack["origin"] != "source"
                or pack != meta.setdefault("pack", pack) or settings != meta.setdefault("settings", settings)
                or build["jobs"] != meta.setdefault("jobs", build["jobs"])
                or not project["invariantGlobalization"] or not project["ilDiet"]
                or project["standard"] != "c++11" or project["interpreter"]
                or {a["Name"]: a["Sha256"].lower() for a in project["assemblies"]} != assemblies
                or digest(exe) != build["sha256"] or project["version"] != build["tool"]):
            raise ValueError(f"{label} input or build configuration mismatch")
        commands[label] = [exe]
        meta["variants"][label] = build
    for name, checksum in seed["inputs"].items():
        if name.startswith(("wind-assets/", "Fixtures/")):
            for label, command in commands.items():
                if digest(command[-1].parent / name) != checksum:
                    raise ValueError(f"{label} changed {name}")
    return commands, meta


def invoke(command, incremental, *args):
    env = dict(os.environ, DN2CPP_GC_INCREMENTAL=str(incremental), DOTNET_TieredCompilation="0")
    start = time.perf_counter_ns()
    proc, peak = run_process([*command, *args], env=env, cwd=command[-1].parent, timeout=300)
    wall = (time.perf_counter_ns() - start) / 1e6
    if proc.returncode or proc.stderr.strip():
        raise RuntimeError(f"{command} {args}: exit {proc.returncode}\n{proc.stderr[-2000:]}\n{proc.stdout[-500:]}")
    return proc.stdout.strip(), wall, peak


def perf(command, incremental, track):
    result, wall, peak = invoke(command, incremental, "perf", str(track))
    lines = result.splitlines()
    if len(lines) != 3 or not lines[0].startswith("Track "):
        raise ValueError(result)
    samples = {}
    for mode, line in zip(("solo", "split"), lines[1:]):
        row = ROW.fullmatch(line.strip())
        if not row or int(row[1]) != track or row[2] != mode:
            raise ValueError(line)
        samples[mode] = dict(tick_ms=float(row[3]), tick_p95_ms=float(row[4]), tick_bytes=int(row[5]),
                             draw_ms=float(row[6]), draw_p95_ms=float(row[7]), draw_bytes=int(row[8]),
                             state=row[9])
    return samples, wall, peak


def orders(engines):
    # A balanced Latin square. Odd sizes need the reversed orders as well.
    n = len(engines)
    first = [i // 2 if i % 2 == 0 else -(i + 1) // 2 for i in range(n)]
    rows = [[engines[(i + j) % n] for i in first] for j in range(n)]
    return rows + [row[::-1] for row in rows] if n % 2 else rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("variants", nargs="+")
    parser.add_argument("--tracks", type=int, choices=range(1, 16), nargs="+", default=[1, 6, 9, 13, 15])
    parser.add_argument("--rounds", type=int, default=12)
    parser.add_argument("--mask", type=lambda v: int(v, 0), default=0)
    parser.add_argument("--incremental", choices=[0, 1], type=int, default=1)
    parser.add_argument("--wind-only", action="store_true", help="Time only WindAOT after all controls pass")
    args = parser.parse_args()
    if (args.rounds < 1 or len(set(args.tracks)) != len(args.tracks)
            or len({v.lower() for v in args.variants}) != len(args.variants)
            or any(not v.isidentifier() or v.lower() in {"native", "core"} for v in args.variants)):
        parser.error("Use a positive round count, distinct tracks and distinct WindAOT names.")
    if args.output.exists():
        parser.error("Choose a fresh results directory.")
    pin(args.mask)
    commands, meta = read_builds(args.root.resolve(), args.variants)
    engines = args.variants if args.wind_only else list(commands)
    schedule = orders(engines)
    meta.update(affinity=args.mask, incremental=args.incremental, rounds=args.rounds, tracks=args.tracks,
                orders=schedule, replay={}, answers={}, medians={}, coreclr_tiered=False)
    for label, command in commands.items():
        msg, _, _ = invoke(command, args.incremental, "replay")
        if msg != REPLAY:
            raise ValueError(f"{label} replay failed: {msg}")
        meta["replay"][label] = msg
        print(f"{label} {msg}", flush=True)
    for track in args.tracks:
        ref, _, _ = perf(commands["core"], args.incremental, track)
        meta["answers"][track] = {mode: sample["state"] for mode, sample in ref.items()}
    args.output.mkdir(parents=True)
    data = {}
    with (args.output / "samples.csv").open("x", newline="", encoding="utf8") as f:
        writer = csv.DictWriter(f, fieldnames=["round", "track", "order", "engine", "mode", "state",
                                               *METRICS, "process_ms", "peak_bytes"])
        writer.writeheader()
        for r in range(args.rounds):
            for i in range(len(args.tracks)):
                index = (i + r) % len(args.tracks)
                track = args.tracks[index]
                for pos, label in enumerate(schedule[(r + index) % len(schedule)], 1):
                    samples, wall, peak = perf(commands[label], args.incremental, track)
                    for mode, sample in samples.items():
                        if sample["state"] != meta["answers"][track][mode]:
                            raise ValueError(f"{track} {mode} {label} state mismatch: {sample}")
                        row = dict(round=r+1, track=track, order=pos, engine=label, mode=mode,
                                   **sample, process_ms=wall, peak_bytes=peak)
                        data.setdefault((track, mode, label), []).append(row)
                        writer.writerow(row)
                    f.flush()
            print(f"verified {r+1}/{args.rounds} rounds", flush=True)
    for (track, mode, label), rows in data.items():
        group = meta["medians"].setdefault(f"{track}-{mode}", {})
        group[label] = {m: median(row[m] for row in rows) for m in [*METRICS, "process_ms", "peak_bytes"]}
    (args.output / "summary.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf8")
    for name, group in meta["medians"].items():
        print(name, " ".join(f"{k}={v['tick_ms']:.4f} ms/tick" for k, v in group.items()))


if __name__ == "__main__":
    main()
