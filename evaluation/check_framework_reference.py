#!/usr/bin/env python3
"""Check MSBuild's framework resolution against the .NET 11 host and runtime packs."""
import argparse
import json
import os
from pathlib import Path
import platform
import shutil
import sys

from check_linux import CONFIG_ASPNET, CONFIG_NETCORE, ROOT, check_run, digest, require, run


def verify_pack(assets, rid, shared, deps):
    # Self-contained applications bind app-local copies. Require the MSBuild
    # implementation assets, the files used by the host and the export to agree.
    files = {}
    for item in assets:
        if item["AssetType"] != "runtime" or item["Extension"] != ".dll":
            continue
        file = Path(item["FullPath"]).resolve(strict=True)
        require(item["RuntimeIdentifier"] == rid and file.stem not in files, f"Unexpected asset {file}")
        files[file.stem] = file
    required = CONFIG_ASPNET | CONFIG_NETCORE | {"System.Private.CoreLib"}
    require(required <= deps.keys() < files.keys(), "Unexpected runtime pack closure")
    for name, sha in deps.items():
        file = files[name]
        require(digest(file) == sha, f"Runtime pack mismatch for {name}")
        require((file.parent == shared) == (name in CONFIG_ASPNET), f"Wrong implementation directory for {name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", required=True, type=Path, help="Published WindAOT tool next to WindAOT.targets")
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--self-contained", action="store_true",
                        help="Check app-local copies from the host RID's runtime packs")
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
    rid = "win-x64" if sys.platform == "win32" else "linux-x64"
    runtime = [f"-p:RuntimeIdentifier={rid}", "-p:SelfContained=true"] if options.self_contained else []

    def build(stage, target, *flags):
        run(out, stage, ["dotnet", "msbuild", source / "ConfigReload.csproj", "-nologo", "-m:1", "-nr:false",
                        "-p:Configuration=Release", "-p:NuGetAudit=false", "-p:UseSharedCompilation=false",
                        f"-p:CustomAfterMicrosoftCommonTargets={targets}", f"-p:WindAOTOutput={project}",
                        "-getProperty:TargetPath,_WindAOTReference,SelfContained", f"-t:{target}", *runtime, *flags])
        return json.loads((out / (stage + ".log")).read_text(encoding="utf-8-sig"))

    managed = build("managed", "Build", "-restore")["Properties"]
    require((managed["SelfContained"] == "true") == options.self_contained, "Wrong deployment mode")
    require(not project.exists() and not managed["_WindAOTReference"], "Build must remain opt-in")
    for arch in ("x86", "arm64"):
        cross = build(arch, "Build;_WindAOTResolveFramework", f"-p:WindAOTTarget={arch}")["Properties"]
        require(not cross["_WindAOTReference"], f"Borrowed the host framework for {arch}")
    app = Path(managed["TargetPath"])
    before = digest(app)
    trace = out / "host.trace"
    host = [app.with_suffix(".exe" if sys.platform == "win32" else "")] if options.self_contained else ["dotnet", app]
    reference = check_run(out, "CoreCLR", host, env=dict(
        os.environ, DOTNET_HOST_TRACE="1", DOTNET_HOST_TRACEFILE=str(trace), DOTNET_HOST_TRACE_VERBOSITY="4"))
    export = build("export", "WindAOT", "-p:WindAOTTarget=x64", "-getItem:RuntimePackAsset")
    selected = export["Properties"]
    require(selected["_WindAOTReference"] and before == digest(app), "Missing framework or input changed")
    shared = Path(selected["_WindAOTReference"]).resolve(strict=True)
    prefix = "Property TRUSTED_PLATFORM_ASSEMBLIES = "
    paths = next((s[len(prefix):] for s in trace.read_text(encoding="utf-8-sig").splitlines()
                  if s.startswith(prefix)), "")
    directory = app.parent if options.self_contained else shared
    bound = {}
    for path in map(Path, filter(None, paths.split(os.pathsep))):
        if path.parent == directory:
            require(bound.setdefault(path.stem, path) == path, f"Conflicting bindings for {path.stem}")
    entries = json.loads((project / "windaot.json").read_bytes())["assemblies"]
    deps = {entry["Name"]: entry["Sha256"].lower() for entry in entries}
    require(len(deps) == len(entries) and deps.pop("ConfigReload", None) == before, "Unexpected application input")
    if options.self_contained:
        require(bound.get("ConfigReload") == app, "Wrong apphost input")
        verify_pack(export["Items"]["RuntimePackAsset"], rid, shared, deps)
    else:
        require(deps.keys() == CONFIG_ASPNET, "Unexpected shared framework closure")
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
    print("PASS", "self-contained" if options.self_contained else "framework-dependent", "MSBuild export", before)


if __name__ == "__main__":
    main()
