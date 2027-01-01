"""Compare fresh processes serially. Validate every answer before reporting a median."""
import argparse
import csv
import ctypes
from hashlib import sha256
from itertools import permutations
import json
import os
from pathlib import Path
import re
from statistics import median
import subprocess
import time
from process_metrics import run_process

WORK = dict(nbody=100, trees=9, fannkuch=3, spectral=4, lru=160,
            fft=35, sor=64, monte=1300, sparse=160, lu=136)
PUBLIC = dict(binarytrees=2, matmult=600, addarray=6000, newarray=8000,
              interface=5000, virtual=5000, delegate=400, isinst=500, covariance=300,
              monitor=6000, interlocked=2400, append=800, indexof=6000)
PROBES = dict(cast_same=3000, cast_alternate=3000, cast_cycle=3000, cast_mixed=3000, cast_short=3000,
              alloc_small=480, alloc_medium=640, alloc_large=640, alloc_mixed=640,
              alloc_dense=640, alloc_threads=640, builder_short=6000, builder_format=6000,
              builder_literals=2400, builder_variable=2400, dispatch_same=4000,
              builder_long=800, builder_reuse=800, builder_edit=800, builder_index=220,
              dispatch_mixed=2500, dispatch_short=4000)
SIMULATION = dict(fields=100, quests=100)
RESOURCES = dict(manifest=1200, resmanager=10000)


def engine_orders(labels, balanced):
    # In the CoreCLR-inclusive comparison each block of n rounds gives
    # each of the n engines every position once, even with four engines.
    if not balanced:
        return list(permutations(labels))
    labels = list(labels)
    result = []
    for tail in permutations(labels[1:]):
        order = (labels[0], *tail)
        result.extend(order[i:] + order[:i] for i in range(len(order)))
    return result


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def build_settings(folder):
    build = folder / "build"
    cache = {}
    for line in (build / "CMakeCache.txt").read_text(encoding="utf8").splitlines():
        if not line or line.startswith(("//", "#")) or "=" not in line:
            continue
        key, value = line.split("=", 1)
        cache[key.split(":", 1)[0]] = value
    info, = (build / "CMakeFiles").glob("*/CMakeCXXCompiler.cmake")
    version = re.search(r'set\(CMAKE_CXX_COMPILER_VERSION "([^"]+)"', info.read_text(encoding="utf8"))
    if not version:
        raise ValueError("Missing C++ compiler version")
    result = {k: cache[k] for k in (
        "CMAKE_C_FLAGS", "CMAKE_C_FLAGS_RELEASE", "CMAKE_CXX_FLAGS", "CMAKE_CXX_FLAGS_RELEASE",
        "CMAKE_EXE_LINKER_FLAGS", "CMAKE_EXE_LINKER_FLAGS_RELEASE", "CMAKE_BUILD_TYPE",
        "DN2CPP_GC_BACKEND", "DN2CPP_HOT_ARCH", "DN2CPP_USE_CURL")}
    result["msvc"] = version[1]
    flags = (build / "build.ninja").read_text(encoding="utf8")
    generated = sorted({line.split(" /Y")[0].strip() for line in flags.splitlines()
                        if line.startswith("  FLAGS = ") and "/bigobj" in line})
    if (cache["CMAKE_BUILD_TYPE"] != "Release" or cache["DN2CPP_GC_BACKEND"] != "unity"
            or cache["DN2CPP_HOT_ARCH"] or cache["DN2CPP_USE_CURL"] != "OFF" or not generated
            or any("/arch:SSE4.2" not in s or "/O2" not in s or "/fp:fast" in s for s in generated)):
        raise ValueError(f"Unexpected measurement configuration in {folder.name}")
    result["generated"] = generated
    return result


def pin(mask):
    # Affects the measurement driver and its children only.
    if not mask:
        return
    if os.name == "nt":
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.GetCurrentProcess.restype = ctypes.c_void_p
        kernel.SetProcessAffinityMask.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
        if not kernel.SetProcessAffinityMask(kernel.GetCurrentProcess(), mask):
            raise ctypes.WinError(ctypes.get_last_error())
    else:
        os.sched_setaffinity(0, {i for i in range(mask.bit_length()) if mask & (1 << i)})


def sample(command, name, work, incremental):
    env = dict(os.environ, DN2CPP_GC_INCREMENTAL=str(incremental))
    start = time.perf_counter_ns()
    args = [*command, name, str(work)]
    if os.name == "nt":
        proc, peak = run_process(args, env=env)
    else:
        proc = subprocess.run(args, env=env, capture_output=True, timeout=120, text=True, errors="replace")
        peak = None
    wall = time.perf_counter_ns() - start
    fields = proc.stdout.strip().split()
    if proc.returncode or len(fields) != 9 or fields[:3] != ["PERF", name, str(work)]:
        raise RuntimeError(f"{command} {name} {work}: exit {proc.returncode} "
                           f"{proc.stderr[-1000:]} {proc.stdout[-500:]}")
    warm, result, ticks, frequency, allocated, gc = map(int, fields[3:])
    if min(ticks, frequency) <= 0 or min(allocated, gc) < 0:
        raise ValueError(fields)
    return dict(warm=warm, result=result, ticks=ticks, frequency=frequency, ms=ticks * 1000 / frequency,
                allocated=allocated, collections=gc, wall_ms=wall / 1e6, peak_bytes=peak)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("variants", nargs="+", help="Folders produced by Build.ps1")
    parser.add_argument("--rounds", type=int, default=6)
    parser.add_argument("--incremental", type=int, choices=(0, 1), default=0)
    parser.add_argument("--mask", type=lambda x: int(x, 0), default=0)
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--cases", nargs="+", choices=WORK | PUBLIC | PROBES | SIMULATION | RESOURCES)
    group.add_argument("--public", action="store_true", help="Run all cases from Public/prepare.py")
    group.add_argument("--probes", action="store_true", help="Run all supplemental distribution probes")
    group.add_argument("--simulation", action="store_true", help="Run the offline MoleWorld simulation checks")
    parser.add_argument("--coreclr", action="store_true", help="Time CoreCLR alongside native images")
    parser.add_argument("--native-unavailable", metavar="REASON",
                        help="Use CoreCLR for a supplemental probe unsupported by the SDK image")
    args = parser.parse_args()
    if args.native_unavailable is not None and not (
            args.native_unavailable.strip() and args.coreclr and args.cases
            and set(args.cases) <= (PROBES | RESOURCES).keys()):
        parser.error("A missing NativeAOT control requires a reason, --coreclr and explicit supplemental cases.")
    root = args.root.resolve()
    if args.rounds < 1 or len(args.variants) > 3 or len(set(args.variants)) != len(args.variants):
        parser.error("Use one to three distinct WindAOT variants and at least one round.")
    pin(args.mask)
    il = digest(root / "frozen/WindPerf.dll")
    oracle = root / "seed/bin/WindPerf/release_win-x64/WindPerf.dll"
    native = root / "na/WindPerf.exe"
    rsp = root / "seed/obj/WindPerf/release_win-x64/native/WindPerf.ilc.rsp"
    options = rsp.read_text(encoding="utf-8-sig").splitlines()
    if digest(oracle) != il or digest(Path(options[0].strip('"'))) != il or not {
            "-O", "--instruction-set:x86-64-v2", "--targetarch:x64", "--targetos:win"} <= set(options):
        raise ValueError("NativeAOT inputs or compilation flags disagree")
    commands = {"native": [native]}
    if args.coreclr:
        commands["coreclr"] = ["dotnet", oracle]
        os.environ["DOTNET_TieredCompilation"] = "0"
    meta = dict(input=il, native=digest(native), affinity=args.mask, incremental=args.incremental,
                rounds=args.rounds, variants={}, coreclr=args.coreclr)
    if args.native_unavailable:
        del commands["native"]
        meta["native_unavailable"] = args.native_unavailable
    refs = {p.name: digest(p) for p in (root / "frozen").glob("*.dll") if p.name != oracle.name}
    if refs:
        ilc = {p.name: p for p in (Path(x[3:].strip('"')) for x in options if x.startswith("-r:"))}
        if any(digest(oracle.parent / name) != sha or digest(ilc[name]) != sha for name, sha in refs.items()):
            raise ValueError("NativeAOT references differ from the frozen managed inputs")
        meta["references"] = refs
    pack = None
    for label in args.variants:
        if label in ("native", "coreclr") or not label.isidentifier():
            parser.error("Use a short identifier distinct from native for each WindAOT build.")
        folder = root / label
        data = json.loads((folder / "project/windaot.json").read_bytes())
        flags = build_settings(folder)
        if meta.setdefault("settings", flags) != flags:
            raise ValueError("Compare the same compiler and build settings.")
        current = data["runtimePack"]
        local = {item["Name"] + ".dll": item["Sha256"].lower() for item in data["assemblies"][1:]}
        if local != refs:
            raise ValueError(f"{label} managed references differ from the frozen inputs")
        if (data["assemblies"][0]["Sha256"].lower() != il or current["rid"] != "win-x64"
                or current["baseVersion"] != "11.0.1" or current["origin"] != "source"
                or not data["invariantGlobalization"] or not data["ilDiet"]
                or pack is not None and current != pack):
            raise ValueError(f"{label} input or pack mismatch")
        pack = current
        exe = folder / "build/bin/WindPerf.exe"
        commands[label] = [exe]
        meta["variants"][label] = dict(sha256=digest(exe), tool=data["version"],
                                      coreLib=current["coreLibSha256"])
    work = WORK | PUBLIC | PROBES | SIMULATION | RESOURCES
    cases = args.cases or list(PUBLIC if args.public else PROBES if args.probes else SIMULATION if args.simulation else WORK)
    if len(set(cases)) != len(cases):
        parser.error("Duplicate cases.")
    answers = {}
    for name in cases:
        ref = sample(["dotnet", oracle], name, work[name], 0)
        answers[name] = [ref["warm"], ref["result"]]
    # Three-way comparisons visit all six orders once per six rounds.
    # Rotate the starting workload too. Timings never overlap.
    orders = engine_orders(commands, args.coreclr)
    meta["answers"] = answers
    meta["work"] = {n: work[n] for n in cases}
    args.output.mkdir(parents=True)
    summary = {name: {label: [] for label in commands} for name in cases}
    with (args.output / "samples.csv").open("x", newline="") as f:
        cols = ["round", "case", "order", "engine", "work", "warm", "result", "ticks", "frequency",
                "ms", "allocated", "collections", "wall_ms", "peak_bytes"]
        rows = csv.DictWriter(f, fieldnames=cols)
        rows.writeheader()
        for r in range(args.rounds):
            start = (r * 3) % len(cases)
            for name in cases[start:] + cases[:start]:
                order = orders[(r + cases.index(name)) % len(orders)]
                for pos, label in enumerate(order):
                    s = sample(commands[label], name, work[name], args.incremental)
                    if [s["warm"], s["result"]] != answers[name]:
                        raise ValueError(f"{name} {label} result mismatch {s} vs {answers[name]}")
                    rows.writerow(dict(round=r+1, case=name, order=pos+1, engine=label, work=work[name], **s))
                    summary[name][label].append(s["ms"])
                    f.flush()
            print(f"verified {r+1}/{args.rounds} rounds", flush=True)
    meta["median_ms"] = {n: {k: median(v) for k, v in values.items()} for n, values in summary.items()}
    (args.output / "summary.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf8")
    for name, values in meta["median_ms"].items():
        print(name, " ".join(f"{k}={t:.2f}" for k, t in values.items()))


if __name__ == "__main__":
    main()
