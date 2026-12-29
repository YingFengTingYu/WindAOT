#!/usr/bin/env python3
"""Exercise the packaged MSBuild target with a framework-dependent .NET 11 app."""
import argparse
import json
import os
from pathlib import Path
import platform
import shutil
import sys

from check_linux import ROOT, check_run, digest, require, run


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", required=True, type=Path, help="Published WindAOT tool next to WindAOT.targets")
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--build-native", action="store_true", help="Compile with CMake/Ninja and compare three runs")
    parser.add_argument("--runtime-export", type=Path, help="Matching x64 runtime for the optional native build")
    parser.add_argument("--jobs", type=int, default=2, choices=range(1, 17))
    options = parser.parse_args()
    require(sys.platform in ("win32", "linux") and platform.machine().lower() in ("amd64", "x86_64"),
            "Run on x64 Windows or Linux")
    targets = options.tool.resolve(strict=True).with_name("WindAOT.targets")
    require(targets.is_file(), f"Missing {targets}")
    out = options.out.resolve()
    out.mkdir(parents=True)
    source = out / "配置 app"
    source.mkdir()
    for file in ("ConfigReload.csproj", "Program.cs"):
        shutil.copy2(ROOT / "ConfigReload" / file, source)
    project = out / "native project"

    def build(stage, target, *flags):
        run(out, stage, ["dotnet", "msbuild", source / "ConfigReload.csproj", "-nologo", "-m:1", "-nr:false",
                        "-p:Configuration=Release", "-p:NuGetAudit=false", "-p:UseSharedCompilation=false",
                        f"-p:CustomAfterMicrosoftCommonTargets={targets}", f"-p:WindAOTOutput={project}",
                        "-getProperty:TargetPath,_WindAOTReference", f"-t:{target}", *flags])
        return json.loads((out / (stage + ".log")).read_text(encoding="utf-8-sig"))["Properties"]

    managed = build("managed", "Build", "-restore")
    require(not project.exists() and not managed["_WindAOTReference"], "Build must remain opt-in")
    for arch in ("x86", "arm64"):
        cross = build(arch, "Build;_WindAOTResolveFramework", f"-p:WindAOTTarget={arch}")
        require(not cross["_WindAOTReference"], f"Borrowed the host framework for {arch}")
    app = Path(managed["TargetPath"])
    before = digest(app)
    trace = out / "host.trace"
    reference = check_run(out, "CoreCLR", ["dotnet", app], env=dict(
        os.environ, DOTNET_HOST_TRACE="1", DOTNET_HOST_TRACEFILE=str(trace), DOTNET_HOST_TRACE_VERBOSITY="4"))
    selected = build("export", "WindAOT", "-p:WindAOTTarget=x64")
    require(selected["_WindAOTReference"] and before == digest(app), "Missing framework or input changed")
    shared = Path(selected["_WindAOTReference"]).resolve(strict=True)
    prefix = "Property TRUSTED_PLATFORM_ASSEMBLIES = "
    paths = next((s[len(prefix):] for s in trace.read_text(encoding="utf-8-sig").splitlines()
                  if s.startswith(prefix)), "")
    bound = {p.stem: p for p in map(Path, paths.split(os.pathsep)) if p.parent == shared}
    deps = {entry["Name"]: entry["Sha256"].lower()
            for entry in json.loads((project / "windaot.json").read_bytes())["assemblies"]}
    require(deps.pop("ConfigReload") == before and len(deps) == 5, "Unexpected application closure")
    require(all(name in bound and digest(bound[name]) == sha for name, sha in deps.items()),
            "The exported dependencies do not match CoreCLR's implementation assemblies")
    report = {"input": before, "references": deps, "manifest": digest(project / "SHA256SUMS")}
    if options.build_native:
        native = out / "build"
        flags = ["-DCMAKE_BUILD_TYPE=Release"]
        if options.runtime_export:
            flags.append(f"-DDN2CPP_RUNTIME_EXPORT={options.runtime_export.resolve(strict=True)}")
        if sys.platform == "linux":
            flags.extend(["-DDN2CPP_PORTABLE_WIDE=ON", "-DCMAKE_CXX_FLAGS=-pedantic-errors"])
        run(out, "configure", ["cmake", "-S", project, "-B", native, "-G", "Ninja", *flags])
        run(out, "compile", ["cmake", "--build", native, "--target", "app", "--parallel", str(options.jobs)])
        image = native / "bin" / ("ConfigReload.exe" if sys.platform == "win32" else "ConfigReload")
        for i in range(3):
            check_run(out, f"native-{i}", [image], reference)
        report["image"] = digest(image)
    (out / "result.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print("PASS framework-dependent MSBuild export", before)


if __name__ == "__main__":
    main()
