#!/usr/bin/env python3
"""Verify the source-derived NativeAOT CodeBase contract, not regular CLR file URI."""
import argparse,json,subprocess,shutil
from pathlib import Path
p=argparse.ArgumentParser()
p.add_argument("--work",type=Path,required=True)
p.add_argument("--tool",type=Path,required=True)
p.add_argument("--runtime-pack",type=Path,required=True)
p.add_argument("--jobs",type=int,default=2)
a=p.parse_args(); here=Path(__file__).resolve().parent; w=a.work.resolve()
w.mkdir(parents=True)
(w/"feed").mkdir()
for d in ("base-control","native-source"):
    (w/d).mkdir()
    for n in ("Probe.csproj","Program.cs"):
        shutil.copyfile(here/n,w/d/n)
report={}
def run(name,cmd,timeout=900):
    with (w/(name+".log")).open("wb") as log:
        rc=subprocess.run(list(map(str,cmd)),stdout=log,stderr=subprocess.STDOUT,timeout=timeout).returncode
    report[name]=rc
    (w/"report.json").write_text(json.dumps(report,indent=2)+"\n")
    if rc: raise SystemExit(rc)
run("reference-build",["dotnet","build",w/"base-control/Probe.csproj","-c","Release","--source",w/"feed","-p:DefineConstants=MANAGED_BASE_CONTRACT","-o",w/"reference-managed"])
run("reference",["dotnet",w/"reference-managed/AssemblyCodeBase.dll"])
run("managed",["dotnet","build",w/"native-source/Probe.csproj","-c","Release","--source",w/"feed","-o",w/"managed"])
run("export",["dotnet",a.tool.resolve(),w/"managed/AssemblyCodeBase.dll","-o",w/"export","--platform","linux","--target","x64","--runtime-pack",a.runtime_pack.resolve(),"--jobs",a.jobs,"--invariant-globalization","true"])
run("configure",["cmake","-S",w/"export","-B",w/"native","-G","Ninja","-DCMAKE_BUILD_TYPE=Release"])
run("build",["cmake","--build",w/"native","-j",a.jobs],1800)
run("native",[w/"native/bin/AssemblyCodeBase"])
ref=(w/"reference.log").read_bytes(); native=(w/"native.log").read_bytes()
assert ref==native and native.count(b"PASS ")==3
print("PASS 3 source-derived NativeAOT contract checks (managed base control, WindAOT runtime assembly)")
