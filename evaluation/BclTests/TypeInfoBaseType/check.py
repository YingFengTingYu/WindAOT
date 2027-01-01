#!/usr/bin/env python3
"""Build a legacy TypeInfo MemberRef fixture and run identical CLR/WindAOT IL."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent


def invoke(args, work, name, timeout=900):
    with (work / (name + ".log")).open("wb") as log:
        result = subprocess.run(list(map(str, args)), stdout=log, stderr=subprocess.STDOUT, timeout=timeout)
    return result.returncode


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--work", type=Path, required=True)
    p.add_argument("--tool", type=Path, required=True)
    p.add_argument("--runtime-pack", type=Path, required=True)
    p.add_argument("--cecil", type=Path, required=True)
    p.add_argument("--jobs", type=int, default=2)
    a = p.parse_args()
    work = a.work.resolve()
    if work.exists():
        raise ValueError("choose a new work directory")
    work.mkdir(parents=True)
    (work / "feed").mkdir()
    # Copy projects into the work directory to avoid modifying the checkout.
    for name in ("Probe", "Rewrite"):
        shutil.copytree(HERE / name, work / name)
    r = {}
    def run(label, args, timeout=900):
        code = invoke(args, work, label, timeout)
        r[label] = code
        (work / "report.json").write_text(json.dumps(r, indent=2) + "\n")
        return code
    for name in ("Probe", "Rewrite"):
        assert run("build-" + name, ["dotnet", "build", work / name / (name + ".csproj"),
                  "-c", "Release", "--source", work / "feed", "-o", work / (name + "-managed"),
                   "-p:CecilPath=" + str(a.cecil.resolve())]) == 0
    rewritten = work / "rewritten"
    shutil.copytree(work / "Probe-managed", rewritten)
    il = rewritten / "TypeInfoBaseType.dll"
    assert run("rewrite", ["dotnet", work / "Rewrite-managed/Rewrite.dll", work / "Probe-managed/TypeInfoBaseType.dll", il]) == 0
    assert run("reference", ["dotnet", il], 30) == 0
    if run("export", ["dotnet", a.tool.resolve(), il, "-o", work / "export", "--platform", "linux",
                      "--target", "x64", "--runtime-pack", a.runtime_pack.resolve(),
                      "--jobs", a.jobs, "--invariant-globalization", "true"]):
        return 1
    if run("configure", ["cmake", "-S", work / "export", "-B", work / "native", "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release"]):
        return 1
    if run("build", ["cmake", "--build", work / "native", "-j", a.jobs], 1800):
        return 1
    if run("native", [work / "native/bin/TypeInfoBaseType"], 30):
        return 1
    ref = (work / "reference.log").read_bytes()
    native = (work / "native.log").read_bytes()
    assert ref == native and native.count(b"PASS ") == 8, (ref, native)
    print("PASS 8 exact BaseType cases (Type + TypeInfo MemberRef)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
