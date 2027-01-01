"""Alternate clean exports and Release builds of one frozen IL input."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time

from measure import digest
from process_metrics import run_process


def step(command, log, env):
    start = time.perf_counter()
    with log.open("wb") as stream:
        subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT, env=env, check=True)
    return round(time.perf_counter() - start, 4)


def measure(args, tool, dest, folder, env):
    project, build = folder / "project", folder / "build"
    start = time.perf_counter()
    export, peak = run_process(["dotnet", tool, args.il, "--platform", "windows", "--target", "x64",
                                "-o", project], env=env, timeout=1800)
    seconds = round(time.perf_counter() - start, 4)
    (dest / "export.log").write_text(export.stdout + export.stderr, encoding="utf8")
    export.check_returncode()
    meta = json.loads((project / "windaot.json").read_bytes())
    pack = meta["runtimePack"]
    if (meta["assemblies"][0]["Sha256"].lower() != digest(args.il) or not meta["ilDiet"]
            or not meta["invariantGlobalization"] or meta["standard"] != "c++11" or meta["interpreter"]
            or pack["origin"] != "source" or pack["rid"] != "win-x64" or pack["baseVersion"] != "11.0.1"):
        raise ValueError("Unexpected export inputs")
    generated = project / "generated"
    cfg = ["cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
           "-DWINDAOT_BUILD_ARCH=x64", "-DDN2CPP_GC_BACKEND=unity"]
    if args.no_curl:
        cfg.append("-DDN2CPP_USE_CURL=OFF")
    configure = step(cfg, dest / "configure.log", env)
    cmd = ["cmake", "--build", build, "--target", "app", "--parallel", str(args.jobs)]
    compile_time = step(cmd, dest / "build.log", env)
    ninja = build / ".ninja_log"

    def objects():
        return sum(".obj\t" in s for s in ninja.read_text(encoding="utf8").splitlines())

    compiled = objects()
    exe = build / "bin" / (meta["app"] + ".exe")
    stamp = exe.stat().st_mtime_ns
    repeat = [step(cmd, dest / f"noop-{i}.log", env) for i in range(3)]
    if exe.stat().st_mtime_ns != stamp or objects() != compiled:
        raise ValueError("No-op build recompiled or relinked the executable")
    size = exe.stat().st_size
    # Reconfiguring should leave content-identical generated sources alone.
    reconfigure = step(cfg, dest / "reconfigure.log", env)
    rebuild = step(cmd, dest / "rebuild.log", env)
    recompiled = objects() - compiled
    relinked = exe.stat().st_mtime_ns != stamp
    # Simulate a single translation unit edit without changing semantics.
    changed = next(iter(sorted(generated.glob("generated_b*.cpp"))), generated / "generated.cpp")
    changed.touch(exist_ok=True)
    edit = step(cmd, dest / "incremental.log", env)
    edited = objects() - compiled - recompiled
    if edited < 1:
        raise ValueError("Edited translation unit was not rebuilt")
    shutil.copyfile(ninja, dest / "ninja.log")
    return dict(version=meta["version"], tool_sha256=digest(tool), corelib=pack["coreLibSha256"], export_s=seconds,
                export_peak_bytes=peak, configure_s=configure, compile_s=compile_time,
                noop_s=repeat, objects=compiled, exe_bytes=size,
                reconfigure_s=reconfigure, rebuild_s=rebuild, recompiled=recompiled, relinked=relinked,
                incremental_s=edit, edited_objects=edited, edited_file=changed.name,
                cpp_bytes=sum(p.stat().st_size for p in generated.glob("*.cpp")),
                header_bytes=sum(p.stat().st_size for p in generated.glob("*.h")))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("il", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("tools", type=Path, nargs="+", help="Distinct parent folder names identify builds")
    parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--rounds", type=int, default=4)
    parser.add_argument("--no-curl", action="store_true", help="Match the fixed-work timing configuration")
    args = parser.parse_args()
    if (min(args.rounds, args.jobs) < 1 or len({p.parent.name.casefold() for p in args.tools}) != len(args.tools)
            or len(args.tools) > 2
            or os.environ.get("VSCMD_ARG_TGT_ARCH") != "x64"):
        parser.error("Use one or two distinct tool folders and positive counts in an x64 developer shell")
    if any(os.environ.get(key) for key in ["CL", "_CL_", "LINK", "_LINK_"]):
        parser.error("Remove compiler and linker overrides")
    args.out = args.out.resolve()
    args.out.mkdir(parents=True)
    flags = "/arch:SSE4.2 /fp:precise /Z7"
    env = dict(os.environ, CFLAGS=flags, CXXFLAGS=flags, LDFLAGS="/DEBUG:FULL /INCREMENTAL:NO")
    data = dict(input=digest(args.il), jobs=args.jobs, no_curl=args.no_curl, samples=[])
    for i in range(args.rounds):
        for tool in args.tools[::1 if i % 2 == 0 else -1]:
            label = tool.parent.name
            dest = args.out / f"{i+1}-{label}"
            dest.mkdir()
            with tempfile.TemporaryDirectory(dir=args.out) as scratch:
                result = measure(args, tool, dest, Path(scratch), env)
            if (result["corelib"] != data.setdefault("corelib", result["corelib"])
                    or digest(args.il) != data["input"]):
                raise ValueError("Input changed between trials")
            data["samples"].append(dict(round=i+1, tool=label, **result))
            (args.out / "builds.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf8")
            print(i+1, label, result, flush=True)


if __name__ == "__main__":
    main()
