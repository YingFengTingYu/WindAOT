"""Validate one saved Windows campaign without rebuilding or rerunning the targets."""
import argparse
import csv
import json
from math import isfinite
from pathlib import Path
import re
import sys

from verify import read

sys.path.append(str(Path(__file__).resolve().parent / "Flipside"))
from Flipside.verify import read as read_game


def check_runs(folder):
    files = sorted(folder.glob("*.json"))
    if not files or set(folder.glob("*.csv")) != {p.with_suffix(".csv") for p in files}:
        raise ValueError(f"{folder}: missing timing receipts")
    inputs, answers, variants = {}, {}, {}
    libraries = set()
    count = 0
    for path in files:
        game = path.stem.startswith("flipside-")
        data, _ = (read_game if game else read)(path)
        if game:
            seed = data["seed"]
            key = seed["assemblies"]["Flipside.Checks.dll"].lower()
            refs = (seed["manifest_sha256"], seed["native_sha256"], data["settings"])
            libraries.add(data["pack"]["coreLibSha256"].lower())
        else:
            key = data["input"].lower()
            refs = (data.get("references"), data["native"], data["settings"])
            libraries.update(v["coreLib"].lower() for v in data["variants"].values())
        if inputs.setdefault(key, refs) != refs:
            raise ValueError(f"{path}: changed references or compilation settings")
        for case, answer in data["answers"].items():
            if answers.setdefault((key, case), answer) != answer:
                raise ValueError(f"{path}: inconsistent answer for {case}")
        for name, variant in data["variants"].items():
            if variants.setdefault((key, name), variant["sha256"]) != variant["sha256"]:
                raise ValueError(f"{path}: changed binary for {name}")
        with path.with_suffix(".csv").open(encoding="utf8", newline="") as stream:
            count += sum(1 for _ in csv.DictReader(stream))
    if len(libraries) != 1:
        raise ValueError("Multiple CoreLib inputs")
    print(f"Checked {count} timing rows across {len(files)} comparisons and {len(inputs)} frozen inputs")
    return inputs.keys(), libraries.pop()


def check_builds(folder, inputs, corelib):
    count = 0
    for path in sorted(folder.glob("*.json")):
        data = json.loads(path.read_bytes())
        if "samples" not in data:
            continue
        samples = data["samples"]
        # The three drivers record their frozen input in different places.
        if "inputs" in data:
            entry, = [v for k, v in data["inputs"].items() if k in ("WindPerf.dll", "Flipside.Checks.dll")]
            fields = ("seconds", "output_bytes")
            label = "engine"
        elif "tools" in data:
            entry = data["input"]
            fields = ("wall_ms", "transpile_ms", "peak_bytes")
            if "observer" in data:
                fields += ("allocated_bytes",)
            if data["files"] < 1 or not re.fullmatch("[0-9a-f]{64}", data["output"]):
                raise ValueError(f"{path}: missing export checks")
            label = "tool"
        else:
            entry = data["input"]
            fields = ("export_s", "export_peak_bytes", "configure_s", "compile_s", "objects",
                      "exe_bytes", "rebuild_s", "incremental_s", "edited_objects", "cpp_bytes", "header_bytes")
            if data["corelib"].lower() != corelib:
                raise ValueError(f"{path}: unexpected CoreLib")
            label = "tool"
        if entry.lower() not in inputs or not samples:
            raise ValueError(f"{path}: unknown input or empty samples")
        names = list(data.get("tools", dict.fromkeys(r[label] for r in samples)))
        n = len(names)
        if n < 2 or len(samples) % n:
            raise ValueError(f"{path}: incomplete comparison")
        for i, row in enumerate(samples):
            r, position = divmod(i, n)
            if "tools" in data:
                index = n - 1 - position if n > 2 and (r // n) % 2 else position
                expected = names[(r + index) % n]
            else:
                expected = names[::1 if r % 2 == 0 else -1][position]
            if (row["round"] != r + 1 or row[label] != expected
                    or not all(isfinite(row[k]) and row[k] > 0 for k in fields)):
                raise ValueError(f"{path}: invalid sample {i+1}")
            if "noop_s" in row and (len(row["noop_s"]) != 3 or min(row["noop_s"]) <= 0):
                raise ValueError(f"{path}: missing no-op timing")
        count += len(samples)
    if not count:
        raise ValueError(f"{folder}: missing build receipts")
    print(f"Checked {count} build and export samples")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    folder = parser.parse_args().folder
    inputs, corelib = check_runs(folder / "runs")
    check_builds(folder / "builds", inputs, corelib)


if __name__ == "__main__":
    main()
