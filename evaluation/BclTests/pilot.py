#!/usr/bin/env python3
"""Direct invocation pilot for five unchanged dotnet/runtime BCL Fact tests.

No in-native reflection discovery, no mock assertions, no altered upstream body.
This is a pilot adapter, not the complete upstream xUnit runner.
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tarfile
import time
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
MANIFEST = json.loads((HERE / "pilot.json").read_text(encoding="utf-8"))


def digest(data):
    return hashlib.sha256(data).hexdigest()


def checked(data, sha, name):
    actual = digest(data)
    if actual != sha:
        raise ValueError(f"{name} content changed: {actual} != {sha}")
    return data


def read_sources(source, src):
    entries = {x["path"]: x for x in MANIFEST["sources"]}
    if source.is_dir():
        blobs = {k: (source / k).read_bytes() for k in entries}
    else:
        blobs = {}
        with tarfile.open(source, "r|*") as archive:
            for member in archive:
                path = member.name.partition("/")[2]
                if member.isfile() and path in entries:
                    blobs[path] = archive.extractfile(member).read()
    for path, entry in entries.items():
        (src / Path(path).name).write_bytes(checked(blobs[path], entry["sha256"], path))


def stage(source, packages, work, invariant):
    src = work / "src"
    deps = work / "deps"
    src.mkdir(parents=True)
    deps.mkdir()
    (work / "empty-feed").mkdir()
    read_sources(source, src)
    refs = []
    for package in MANIFEST["packages"]:
        nupkg = packages / package["name"]
        checked(nupkg.read_bytes(), package["sha256"], nupkg.name)
        with ZipFile(nupkg) as z:
            name = Path(package["entry"]).name
            (deps / name).write_bytes(z.read(package["entry"]))
        refs.append(f'<Reference Include="{Path(name).stem}"><HintPath>../deps/{name}</HintPath></Reference>')
    project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><InvariantGlobalization>' + str(invariant).lower() + '</InvariantGlobalization><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup>' + "".join(refs) + '</ItemGroup></Project>\n'
    (src / "BclPilot.csproj").write_text(project, encoding="utf-8")
    calls = []
    for case in MANIFEST["cases"]:
        target = case["type"] if case["static"] else f'new {case["type"]}()'
        calls.append(f'case "{case["id"]}": {target}.{case["id"]}(); break;')
    runner = """class Program { static int Main(string[] args) {
        if (args.Length != 1) return 2; string id=args[0];
        try { switch (id) {
        """ + "\n".join(calls) + """
        default: Console.WriteLine("UNKNOWN "+id); return 2;
        } Console.WriteLine("PASS "+id); return 0; }
        catch (Exception e) { Console.WriteLine("FAIL "+id+" "+e.GetType().FullName+" "+e.Message); return 1; }
    } }\n"""
    (src / "Program.cs").write_text(runner, encoding="utf-8")


def invoke(argv, work, label, timeout):
    argv = list(map(str, argv))
    start = time.monotonic()
    log = work / (label + ".log")
    try:
        run = subprocess.run(argv, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=timeout)
        data, status = run.stdout, run.returncode
        outcome = "exit"
    except subprocess.TimeoutExpired as error:
        data, status, outcome = error.stdout or b"", None, "timeout"
    log.write_bytes(data)
    return {"command": argv, "exit_code": status, "outcome": outcome,
            "elapsed_seconds": round(time.monotonic() - start, 3), "log": log.name}


def cases(argv, work, prefix, timeout):
    result = {}
    for case in MANIFEST["cases"]:
        id = case["id"]
        status = invoke([*argv, id], work, f"{prefix}-{id}", timeout)
        lines = (work / status["log"]).read_text(errors="replace").splitlines()
        status["pass"] = status["exit_code"] == 0 and f"PASS {id}" in lines
        result[id] = status
    return result


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--source", type=Path, required=True)
    ap.add_argument("--packages", type=Path, required=True, help="Directory of pinned nupkg files")
    ap.add_argument("--work", type=Path, required=True, help="New directory; preserves all logs")
    ap.add_argument("--dotnet", default="dotnet")
    ap.add_argument("--tool", type=Path, help="WindAOT managed CLI DLL; omit for reference-only")
    ap.add_argument("--runtime-pack", type=Path)
    ap.add_argument("--jobs", type=int, default=2)
    ap.add_argument("--invariant", action="store_true")
    ap.add_argument("--min-os")
    ap.add_argument("--cmake-toolchain", type=Path)
    ap.add_argument("--stage-only", action="store_true")
    args = ap.parse_args()
    work = args.work.resolve()
    if work.exists():
        raise ValueError(f"work directory must not exist: {work}")
    stage(args.source, args.packages, work, args.invariant)
    report = {
        "schema": 1, "revision": MANIFEST["revision"], "library": MANIFEST["library"],
        "adapter": "explicit-direct-facts", "discovered_selected": len(MANIFEST["cases"]),
        "invariant": args.invariant, "references": MANIFEST["sources"], "results": {}
    }
    result_path = work / "report.json"
    def save():
        result_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    save()
    if args.stage_only:
        return
    managed = invoke([args.dotnet, "build", work / "src/BclPilot.csproj", "-c", "Release",
                      "--source", work / "empty-feed", "-o", work / "managed"], work, "managed-build", 300)
    report["managed_build"] = managed
    save()
    if managed["exit_code"] != 0:
        raise SystemExit("Managed test staging failed")
    dll = work / "managed/BclPilot.dll"
    report["reference"] = cases([args.dotnet, dll], work, "reference", 30)
    save()
    if not args.tool:
        return
    if not args.runtime_pack:
        ap.error("--runtime-pack is required for WindAOT")
    export = [args.dotnet, args.tool, dll, "-o", work / "export", "--platform", "linux",
              "--target", "x64", "--runtime-pack", args.runtime_pack, "--jobs", args.jobs,
              "--invariant-globalization", str(args.invariant).lower()]
    if args.min_os:
        export += ["--min-os", args.min_os]
    report["export"] = invoke(export, work, "wind-export", 900)
    save()
    if report["export"]["exit_code"] != 0:
        return
    configure = ["cmake", "-S", work / "export", "-B", work / "build", "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release"]
    if args.cmake_toolchain:
        configure += ["-DCMAKE_TOOLCHAIN_FILE=" + str(args.cmake_toolchain.resolve())]
    report["configure"] = invoke(configure, work, "wind-configure", 300)
    save()
    if report["configure"]["exit_code"] != 0:
        return
    report["build"] = invoke(["cmake", "--build", work / "build", "-j", args.jobs], work, "wind-build", 1800)
    save()
    if report["build"]["exit_code"] != 0:
        return
    report["results"] = cases([work / "build/bin/BclPilot"], work, "wind", 30)
    save()


if __name__ == "__main__":
    main()
