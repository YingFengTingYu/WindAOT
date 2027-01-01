#!/usr/bin/env python3
"""Test Assembly.ExportedTypes through the same assembly as GetExportedTypes."""
import argparse, json, subprocess, shutil
from pathlib import Path
here = Path(__file__).resolve().parent
p = argparse.ArgumentParser()
p.add_argument("--work", type=Path, required=True)
p.add_argument("--tool", type=Path, required=True)
p.add_argument("--runtime-pack", type=Path, required=True)
p.add_argument("--jobs", type=int, default=2)
a = p.parse_args()
w = a.work.resolve()
w.mkdir(parents=True)
(w / "feed").mkdir()
for n in ("Probe.csproj", "Program.cs"):
    shutil.copyfile(here / n, w / n)
report = {}
def run(name, cmd, timeout=900):
    with (w / (name + ".log")).open("wb") as log:
        result = subprocess.run(list(map(str,cmd)), stdout=log, stderr=subprocess.STDOUT, timeout=timeout)
    report[name] = result.returncode
    (w / "report.json").write_text(json.dumps(report, indent=2) + "\n")
    if result.returncode != 0:
        raise SystemExit(result.returncode)
run("managed", ["dotnet","build",w/"Probe.csproj","-c","Release","--source",w/"feed","-o",w/"managed"])
il = w/"managed/AssemblyExportedTypes.dll"
run("reference", ["dotnet",il])
run("export", ["dotnet",a.tool.resolve(),il,"-o",w/"export","--platform","linux","--target","x64","--runtime-pack",a.runtime_pack.resolve(),"--jobs",a.jobs,"--invariant-globalization","true"])
run("configure",["cmake","-S",w/"export","-B",w/"native","-G","Ninja","-DCMAKE_BUILD_TYPE=Release"])
run("build",["cmake","--build",w/"native","-j",a.jobs],1800)
run("native",[w/"native/bin/AssemblyExportedTypes"])
assert (w/"native.log").read_bytes() == (w/"reference.log").read_bytes()
print("PASS exact CLR/native output")
