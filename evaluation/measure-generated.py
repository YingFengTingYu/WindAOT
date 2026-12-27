"""Read source sizes and optional Ninja timings without launching a build."""
import argparse
from collections import Counter, defaultdict
import csv
import hashlib
import json
from pathlib import Path
from statistics import median


def input_id(entries):
    hashes = sorted(item.get("Sha256", item.get("sha256")).lower() for item in entries)
    return hashlib.sha256("\n".join(hashes).encode("ascii")).hexdigest()


def category(name):
    if name == "generated.h":
        return "header"
    if name == "generated.cpp":
        return "primary"
    for prefix, group in (("generated_b", "body"), ("generated_m", "metadata"),
                          ("generated_data_", "data")):
        if name.startswith(prefix) and name[len(prefix):-4].isdigit():
            return group
    return "other"


def measure_sources(project, manifest):
    generated = project / "generated"
    files = [generated / "generated.h", *generated.glob("generated*.cpp")]
    if len(files) - 1 != manifest["translationUnits"] or not (generated / "generated.cpp").is_file():
        raise ValueError("Generated source count does not match windaot.json")
    groups = defaultdict(list)
    for path in files:
        groups[category(path.name)].append(path.stat().st_size)
    return {key: dict(files=len(v), bytes=sum(v), largestBytes=max(v))
            for key, v in sorted(groups.items())}


def measure_ninja(project, build):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8-sig", errors="replace")
    home = next((line.split("=", 1)[1] for line in cache.splitlines()
                 if line.startswith("CMAKE_HOME_DIRECTORY:INTERNAL=")), None)
    if not home or Path(home).resolve() != project.resolve():
        raise ValueError("Build directory belongs to another project")
    sources = {p.name for p in (project / "generated").glob("generated*.cpp")}
    # Incremental builds can record an output more than once. Count the last
    # successful compile of each object. Parallel task durations overlap.
    latest = {}
    with (build / ".ninja_log").open(encoding="utf-8-sig", errors="replace") as log:
        if not log.readline().startswith("# ninja log v"):
            raise ValueError("Not a Ninja build log")
        for line in log:
            columns = line.rstrip("\n").split("\t")
            if len(columns) < 5:
                continue
            output = columns[3].replace("\\", "/")
            name = output.rsplit("/", 1)[-1]
            if name.startswith("cmake_pch.") and name.endswith((".obj", ".gch", ".pch")):
                # MSVC emits a .pch and an object from one action.
                output, group = output.rsplit(".", 1)[0], "pch"
            elif name.endswith((".cpp.obj", ".cpp.o")) and name.rsplit(".", 1)[0] in sources:
                group = category(name.rsplit(".", 1)[0])
            else:
                continue
            latest[output] = group, int(columns[1]) - int(columns[0])
    groups = defaultdict(list)
    for key, elapsed in latest.values():
        groups[key].append(elapsed)
    return {key: dict(tasks=len(v), sumTaskMs=sum(v), medianTaskMs=median(v), maxTaskMs=max(v))
            for key, v in sorted(groups.items())}


def measure_bodies(report, digest):
    info = json.loads((report / "summary.json").read_bytes())
    if input_id(info["inputs"]) != digest:
        raise ValueError("Inspection uses different input assemblies")
    counts = Counter()
    total = 0
    with (report / "s0-bodies.tsv").open(encoding="utf-8-sig", newline="") as table:
        for row in csv.DictReader(table, delimiter="\t", quoting=csv.QUOTE_NONE):
            total += 1
            if row["hasIL"] == "1" and row["token"] != "06000000":
                counts[row["assembly"], row["token"], row["method"]] += 1
    if total != int(info["measurement"]["successfulBodyCount"]):
        raise ValueError("Incomplete body report")
    return dict(tool=info["tool"], ilDiet=info["ilDiet"], target=info["target"],
                passed=info["passedStaticAnalysis"], reportedBodies=total,
                repeatedDefinitions=[dict(assembly=key[0], token=key[1], method=key[2], bodies=count)
                                     for key, count in counts.most_common(10) if count > 1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="Directory containing windaot.json")
    parser.add_argument("--build", type=Path, help="Ninja build directory")
    parser.add_argument("--report", type=Path, help="Optional --check report for the same assemblies")
    args = parser.parse_args()
    manifest = json.loads((args.project / "windaot.json").read_bytes())
    digest = input_id(manifest["assemblies"])
    groups = measure_sources(args.project, manifest)
    result = dict(tool=manifest["version"], platform=manifest["platform"], target=manifest["target"],
                  ilDiet=manifest["ilDiet"], reflectionTrimLevel=manifest["reflectionTrimLevel"],
                  inputs=digest, sourceBytes=sum(v["bytes"] for v in groups.values()), sources=groups)
    if args.build:
        result["compile"] = measure_ninja(args.project, args.build)
    if args.report:
        result["inspection"] = measure_bodies(args.report, digest)
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    try:
        main()
    except (OSError, KeyError, ValueError) as error:
        raise SystemExit(f"Cannot measure generated output: {error}") from error
