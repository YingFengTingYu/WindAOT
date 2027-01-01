"""Check a repeated MSVC configure with a package-provided DLL."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import time

from measure import digest


def run(cmd, log, expected=0, env=None):
    start = time.perf_counter()
    with log.open("wb") as stream:
        proc = subprocess.run(cmd, cwd=log.parent, stdout=stream, stderr=subprocess.STDOUT, env=env)
    elapsed = round(1000 * (time.perf_counter() - start), 3)
    if proc.returncode != expected:
        raise ValueError(f"{cmd[0]} exit {proc.returncode}, expected {expected}, see {log}")
    return elapsed


def stage(build):
    paths = (build / "native/runtime/native-assets-publish.txt").read_text(encoding="utf8").splitlines()
    asset, = [Path(p) for p in paths]
    if asset.parent.parent.name != ".dn2cpp-native" or asset.name != "ArrayInterop.dll":
        raise ValueError("Unexpected package staging path")
    dest = build / "bin" / ".dn2cpp-native" / asset.parent.name
    dest.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(asset, dest / asset.name)


def setup(tool, root, jobs):
    tag = tool.parent.name
    trial = root / tag
    trial.mkdir()
    project = trial / "project"
    build = trial / "build"
    lib = root / "seed" / "ArrayInterop.dll"
    il = root / "seed" / "ByRefArrays.dll"
    run(["dotnet", tool, il, "--platform", "windows", "--target", "x64", "-o", project,
         "--custom-native-main", "executable"], trial / "export.log")
    # The host's direct import is not in the IL. Supply its module and symbol
    # in addition to the untouched managed program's own imports.
    for file, line in (("pinvoke-libs", "ArrayInterop"), ("pinvoke-symbols", "ArrayInterop\tNone")):
        with (project / "generated" / (file + ".txt")).open("a", encoding="utf8") as stream:
            stream.write(line + "\n")
    (project / "generated/native-assets.txt").write_text(lib.as_posix() + "\n", encoding="utf8")
    config = ["cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
              "-DWINDAOT_BUILD_ARCH=x64", "-DDN2CPP_USE_CURL=OFF",
              "-DWINDAOT_NATIVE_MAIN_LIBRARY=" + (root / "seed" / "Host.lib").as_posix()]
    make = ["cmake", "--build", build, "--target", "app", "--parallel", str(jobs)]
    run(config, trial / "configure.log")
    run(make, trial / "build.log")
    hook, = build.rglob("dn2cpp_delay_hook.cpp")
    archive, = build.rglob("dn2cpp-delay-*.lib")
    paths = (hook, archive, build / "bin" / "ByRefArrays.exe")
    stage(build)
    for mode in (0, 1):
        run([paths[-1]], trial / f"invoke-{mode}.log", 100, dict(os.environ, DN2CPP_GC_INCREMENTAL=str(mode)))
    return trial, config, make, paths


def rebuild(state, i):
    trial, config, make, paths = state
    before = [p.stat().st_mtime_ns for p in paths]
    configure = run(config, trial / f"configure-{i}.log")
    log = trial / f"build-{i}.log"
    compile_ms = run(make, log)
    changed = [p.stat().st_mtime_ns != stamp for p, stamp in zip(paths, before)]
    run([paths[-1]], trial / f"test-{i}.log", 100)
    row = dict(round=i, tool=trial.name, configure_ms=configure, build_ms=compile_ms,
               hook=changed[0], archive=changed[1], relinked=changed[2],
               recompiled=log.read_text(errors="replace").count("Building CXX object"))
    print(row, flush=True)
    return row


def edits(state, src):
    trial, _, make, paths = state
    hook, archive, exe = paths
    manifest = trial / "project/generated"
    build = trial / "build"
    notes = {}

    def stamps():
        return [p.stat().st_mtime_ns if p.exists() else None for p in paths]

    def check(label, expected):
        before = stamps()
        run(make, trial / (label + ".log"))
        changed = [a != b for a, b in zip(before, stamps())]
        if changed != expected:
            raise ValueError(f"{label}: changed hook, import library and executable {changed}, expected {expected}")
        stage(build)
        for mode in (0, 1):
            run([exe], trial / f"{label}-gc{mode}.log", 100, dict(os.environ, DN2CPP_GC_INCREMENTAL=str(mode)))
        notes[label] = changed

    # The build must pick up an edit without an explicit -S invocation.
    with (manifest / "pinvoke-symbols.txt").open("a", encoding="utf8") as stream:
        stream.write("ArrayInterop\tBytes\n")
    check("symbols", [False, True, True])
    symbols = trial / "exports.log"
    run(["dumpbin", "/linkermember:1", archive], symbols)
    if b"Bytes" not in symbols.read_bytes():
        raise ValueError("new symbol missing from import library")

    # Windows DLL names are case-insensitive. Export names are not.
    with (manifest / "pinvoke-libs.txt").open("a", encoding="utf8") as stream:
        stream.write("arrayinterop\n")
    with (manifest / "pinvoke-symbols.txt").open("a", encoding="utf8") as stream:
        stream.write("arrayinterop\tNone\narrayinterop\tbytes\n")
    check("alias", [False, True, True])
    exports, = build.rglob("dn2cpp-delay-*.def")
    lines = exports.read_text(encoding="ascii").splitlines()[2:]
    if sorted(line.strip() for line in lines) != ["Bytes", "None", "bytes"]:
        raise ValueError(f"merged exports {lines}")

    # A rebuilt DLL with unchanged direct imports changes the hook's
    # generation but not the import archive or the managed program.
    package = trial / "replacement"
    package.mkdir()
    extra = package / "Extra.cpp"
    extra.write_text('extern "C" __declspec(dllexport) int Revision() { return 2; }\n', encoding="ascii")
    run(["cl", "/nologo", "/LD", "/O2", "/W4", "/WX", "/EHsc", src / "Native.cpp",
         extra, "/Fe:ArrayInterop.dll"], package / "cl.log")
    dll = package / "ArrayInterop.dll"
    (manifest / "native-assets.txt").write_text(dll.as_posix() + "\n", encoding="utf8")
    check("manifest", [True, False, True])
    shutil.copyfile(trial.parent / "seed/ArrayInterop.dll", dll)
    check("dll", [True, False, True])

    if not archive.resolve().is_relative_to(build.resolve()) or archive.is_symlink():
        raise ValueError("unexpected generated import library path")
    archive.unlink()
    check("missing", [False, True, True])
    check("stable", [False, False, False])
    return notes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("tools", type=Path, nargs="+")
    parser.add_argument("--verify-last", action="store_true", help="Check dependency edits in the final build tree")
    parser.add_argument("--jobs", type=int, default=4)
    parser.add_argument("--rounds", type=int, default=6)
    args = parser.parse_args()
    if os.environ.get("VSCMD_ARG_TGT_ARCH") != "x64" or min(args.jobs, args.rounds) < 1:
        parser.error("Requires x64 MSVC and positive jobs and rounds")
    src = Path(__file__).resolve().parent.parent / "ByRefArrays"
    root = args.root.resolve()
    seed = root / "seed"
    seed.mkdir(parents=True)
    run(["cl", "/nologo", "/LD", "/O2", "/W4", "/WX", "/EHsc", src / "Native.cpp",
         "/Fe:ArrayInterop.dll"], seed / "cl.log")
    run(["cl", "/nologo", "/c", "/O2", "/MT", "/W4", "/WX", "/EHsc",
         Path(__file__).resolve().with_name("DelayHost.cpp"), "/FoHost.obj"], seed / "host.log")
    run(["lib", "/nologo", "/out:Host.lib", "Host.obj"], seed / "lib.log")
    run(["dotnet", "build", src, "-c", "Release", "-o", seed, "--artifacts-path", root / "obj"],
        seed / "managed.log")
    run(["dotnet", seed / "ByRefArrays.dll"], seed / "coreclr.log", 100)
    states = [setup(t.resolve(), root, args.jobs) for t in args.tools]
    meta = dict(il=digest(seed / "ByRefArrays.dll"), dll=digest(seed / "ArrayInterop.dll"),
                host=digest(seed / "Host.lib"), jobs=args.jobs, samples=[])
    for i in range(args.rounds):
        for state in states[::1 if i % 2 == 0 else -1]:
            meta["samples"].append(rebuild(state, i + 1))
            (root / "delay.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf8")
    if args.verify_last:
        meta["checks"] = edits(states[-1], src)
        rows = [r for r in meta['samples'] if r['tool'] == states[-1][0].name]
        if any(r[k] for r in rows for k in ('hook', 'archive', 'relinked', 'recompiled')):
            raise ValueError("unchanged input rebuilt the native host")
        (root / "delay.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf8")
        print("Verified symbol edits, package replacement, DLL changes and missing import archive")


if __name__ == "__main__":
    main()
