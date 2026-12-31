#!/usr/bin/env python3
"""Build and run the pinned TrimmingBehaviors project on Windows x64."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import shutil
import tarfile

from check import ARCHIVE_SHA256, COMMIT, EXPECTED_EXIT, run, sha


APP = "TrimmingBehaviors"
LIBRARIES = ("Library", "ShimLibrary", "TestLibrary")
ENTRIES = ("Dataflow", "DeadCodeElimination", "FeatureSwitches", "ILLinkDescriptor",
           "DependencyInjectionPattern", "UnmanagedCallersOnlyAssociatedSourceType")
FEATURE = "System.Reflection.NullabilityInfoContext.IsSupported"
RESOURCES = {
    "ILLink.LinkAttributes.xml": "ILLink.LinkAttributes.xml",
    "ILLink.Substitutions.xml": "ILLink.Substitutions.xml",
    "ILLink.Descriptors.xml": "ILLink.Descriptors.xml",
    "Dataflow.cs": "RemovedResource1", "DeadCodeElimination.cs": "RemovedResource2",
    "FeatureSwitches.cs": "RemovedResource3", "Main.cs": "KeptResource",
}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def extract(archive, src):
    record = json.loads(Path(__file__).with_name("windows").joinpath("trimming-controls.json").read_bytes())
    hashes = record["source_sha256"]
    require(record["upstream_commit"] == COMMIT and len(hashes) == 32
            and sha(archive) == record["archive_sha256"] == ARCHIVE_SHA256, "Wrong source pin or archive")
    files = {f"runtime-{COMMIT}/{n}": n for n in (*hashes, "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")}
    with tarfile.open(archive, "r|gz") as stream:
        for member in stream:
            name = files.pop(member.name, None)
            if name is None:
                continue
            path = (src / name).resolve()
            require(member.isfile() and path.is_relative_to(src), f"Invalid source {member.name}")
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(stream.extractfile(member).read())
            if name in hashes:
                require(sha(path) == hashes[name], f"Source mismatch for {name}")
            if not files:
                break
    require(not files, f"Missing source files {sorted(files)}")
    return hashes


def read_results(log, status):
    # Check the complete, ordered transcript. A partial run or a duplicate success
    # banner must not stand in for any of the six calls in the original Main.
    lines = log.read_text(encoding="utf-8-sig", errors="replace").splitlines()
    markers = [s for s in lines if s.startswith("===== ")]
    outcomes = {}
    expected = []
    for name in ENTRIES:
        start = f"===== Running test {name}.Run ====="
        good = f"===== Test {name}.Run succeeded ====="
        bad = f"===== Test {name}.Run failed ====="
        outcomes[name] = "pass" if good in markers else "fail" if bad in markers else "missing"
        expected.extend([start, good if good in markers else bad])
    count = list(outcomes.values()).count("pass")
    status.update(entries=outcomes, passed=count, complete=markers == expected,
                  success=markers == expected and count == len(ENTRIES) and status["exit"] == EXPECTED_EXIT,
                  frames=[s.strip() for s in lines if ".cs:line " in s])
    print(f"{log.stem} {count}/{len(ENTRIES)}, exit {status['exit']}, complete={status['complete']}", flush=True)


def project_inputs(evaluated, directory):
    props, items = evaluated["Properties"], evaluated["Items"]
    require(props["TargetFramework"] == "net11.0" and props["Configuration"] == "Release"
            and "DEBUG" not in props["DefineConstants"].split(";") and props["Optimize"].lower() == "true"
            and props["IlcExportUnmanagedEntrypoints"].lower() == "true"
            and props["NullabilityInfoContextSupport"].lower() == "false", f"Unexpected project settings {props}")
    resources = {x["Identity"]: x["LogicalName"] for x in items["EmbeddedResource"]}
    require(resources == RESOURCES and len(items["EmbeddedResource"]) == len(RESOURCES),
            "The seven original embedded resource mappings are required")
    references = {Path(x["Identity"]).stem for x in items["ProjectReference"]}
    require(references == {"ShimLibrary", "Library", "CoreCLRTestLibrary"}, "Incomplete project graph")
    descriptor = [(directory / x["Identity"]).resolve() for x in items["TrimmerRootDescriptor"]]
    substitutions = [Path(x["Identity"].removeprefix("--substitution:")).resolve() for x in items["IlcArg"]]
    require(descriptor == [directory / "NonEmbedded.ILLink.Descriptor.xml"]
            and substitutions == [directory / f"NonEmbedded.ILLink.Substitutions{i}.xml" for i in (1, 2)],
            "Unexpected descriptor or substitution order")
    return descriptor, substitutions


def check_sdk(rsp, descriptors, substitutions):
    flags = [s.strip().replace('"', '') for s in rsp.read_text(encoding="utf-8-sig").splitlines()]
    for key, expected in (("--descriptor:", descriptors), ("--substitution:", substitutions)):
        actual = [Path(s[len(key):]).resolve() for s in flags if s.startswith(key)]
        require(actual == expected, f"SDK {key} inputs differ from evaluated project")
    references = {Path(s[3:]).stem for s in flags if s.startswith("-r:")}
    require(set(LIBRARIES) <= references, "Missing SDK library references")
    required = {"-O", "--export-unmanaged-entrypoints", "--scanreflection", f"--feature:{FEATURE}=false"}
    require(required <= set(flags) and not {"--nopreinitstatics", "--multifile", "--reflectiondata:all"} & set(flags),
            "Unexpected SDK optimization, export, feature or reflection policy")


def check_export(args, report, descriptors, substitutions):
    emitted = json.loads((args.out / "generated/windaot.json").read_bytes())
    pack = report["runtime_pack"] = emitted["runtimePack"]
    require(pack["rid"] == "win-x64" and pack["runtimeCommit"] == COMMIT and pack["baseVersion"] == "11.0.1"
            and pack["manifestSha256"].lower() == sha(args.runtime_pack / "windaot-runtime.json"),
            "Wrong locked runtime pack")
    assemblies = {x["Name"]: x["Sha256"].lower() for x in emitted["assemblies"]}
    require(assemblies == {name: report["managed_sha256"][name + ".dll"] for name in (APP, *LIBRARIES)},
            "WindAOT assembly mismatch")
    for key, inputs in (("trimmerRootDescriptors", descriptors), ("substitutions", substitutions)):
        require(emitted[key] == [{"name": file.name, "sha256": sha(file)} for file in inputs],
                f"Unexpected WindAOT {key}")
    settings = {"reflectionDiscovery": "retained", "reflectionMembers": "roots",
                "platform": "windows", "target": "x64", "featureSwitches": {FEATURE: False},
                "unmanagedEntryPointAssemblies": [APP], "preinitializeStatics": args.preinitstatics,
                "stackTraceSupport": True, "stackTraceLineNumbers": args.stack_trace_line_numbers}
    require(all(emitted.get(k) == v for k, v in settings.items()), "Unexpected WindAOT settings")
    report["wind_settings"] = settings


def execute(args, report):
    out = args.out
    tests = out / "src/src/tests"
    directory = tests / "nativeaot/SmokeTests" / APP
    project = directory / (APP + ".csproj")
    testlib = tests / "Common/CoreCLRTestLibrary/CoreCLRTestLibrary.csproj"
    env = dict(os.environ, DOTNET_CLI_HOME=str(out / "home"), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_NOLOGO="1", DOTNET_CLI_UI_LANGUAGE="en-US", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               TargetFramework="net11.0", NUGET_PACKAGES=str(out / "packages"), IlcUseEnvironmentalTools="true")
    env.pop("DN2CPP_GC_INCREMENTAL", None)
    env.pop("DN2CPP_GC_STATS", None)
    build = dict(env, DOTNET_PROCESSOR_COUNT="1")

    def step(label, command, runtime=None):
        log = out / (label + ".log")
        status = run(command, log, runtime if runtime is not None else build, out, 180 if runtime else 7200)
        report["steps"][label] = dict(status, command=list(map(str, command)))
        if runtime is not None:
            read_results(log, report["steps"][label])
        elif status["exit"]:
            raise RuntimeError(f"{label} exited {status['exit']}. See {log} and .err")

    step("sdk-version", ["dotnet", "--version"])
    common = ["-m:1", "-nr:false", "-p:Configuration=Release", "-p:NetCoreAppToolCurrent=net11.0",
              "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
              "-p:EnableDefaultCompileItems=false", "-p:EmbedUntrackedSources=false",
              "-p:EnableAggressiveTrimming=true", "-p:TargetArchitecture=x64", "-p:TargetOS=windows",
              "-p:TargetsWindows=true", "-p:NuGetAudit=false", "-p:XUnitVersion=2.9.3",
              f"-p:TestLibraryProjectPath={testlib}", f"-p:PathMap={tests}=/_/tests",
              f"-p:ArtifactsPath={out / 'out'}", "-p:LangVersion=preview", "-p:AllowUnsafeBlocks=true"]
    sources = ["--source", args.nativeaot_packages]
    if args.xunit_packages:
        sources += ["--source", args.xunit_packages]
    step("restore", ["dotnet", "restore", project, *common, *sources, "--disable-parallel"])
    step("build", ["dotnet", "msbuild", project, *common, "-t:Build", "-p:PublishAot=false",
                   "-getProperty:TargetPath,TargetFramework,Configuration,Optimize,DefineConstants,"
                   "IlcExportUnmanagedEntrypoints,IlcTrimMetadata,NullabilityInfoContextSupport",
                   "-getItem:Compile,ProjectReference,EmbeddedResource,TrimmerRootDescriptor,IlcArg",
                   f"-getResultOutputFile:{out / 'evaluated.json'}"])
    evaluated = json.loads((out / "evaluated.json").read_bytes())
    props = report["managed_properties"] = evaluated["Properties"]
    descriptors, substitutions = project_inputs(evaluated, directory)
    managed = out / "managed"
    managed.mkdir()
    for file in Path(props["TargetPath"]).parent.iterdir():
        if file.is_file():
            shutil.copyfile(file, managed / file.name)
    hashes = report["managed_sha256"] = {p.name: sha(p) for p in managed.iterdir()}
    require(all(name + ext in hashes for name in (APP, *LIBRARIES) for ext in (".dll", ".pdb")),
            "Missing original project DLL or matching portable PDB")
    config = json.loads((managed / (APP + ".runtimeconfig.json")).read_bytes())
    require(config["runtimeOptions"]["configProperties"].get(FEATURE) is False, "Missing nullability switch")
    step("coreclr", [managed / (APP + ".exe")], env)

    sdk = out / "sdk"
    step("publish", ["dotnet", "publish", project, *common, "-p:PublishAot=true", "-r", "win-x64",
                     "-p:RuntimeFrameworkVersion=11.0.1", "-p:IlcSingleThreaded=true", *sources, "-o", sdk])
    rsp = out / "out/obj" / APP / "release_win-x64/native" / (APP + ".ilc.rsp")
    report["ilc_rsp_sha256"] = sha(rsp)
    check_sdk(rsp, descriptors, substitutions)
    report["packages"] = sorted(p.relative_to(out / "packages").as_posix()
                                for p in (out / "packages").glob("*/*") if p.is_dir())
    image = sdk / (APP + ".exe")
    report["sdk_sha256"] = sha(image)
    step("sdk", [image], env)

    cli = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    options = ["--platform", "windows", "--target", "x64", "--runtime-pack", args.runtime_pack,
               "--jobs", args.jobs, "--reflection-discovery", "retained", "--reflection-members", "roots",
               "--generateunmanagedentrypoints", APP, "--feature", FEATURE, "false"]
    if args.preinitstatics:
        options.append("--preinitstatics")
    if args.stack_trace_line_numbers:
        options.append("--stack-trace-line-numbers")
    for library in LIBRARIES:
        options.extend(["-r", managed / (library + ".dll")])
    for flag, paths in (("--descriptor", descriptors), ("--substitution", substitutions)):
        for file in paths:
            options.extend([flag, file])
    step("export", [*cli, managed / (APP + ".dll"), *options, "-o", "generated"])
    check_export(args, report, descriptors, substitutions)
    step("configure", ["cmake", "-S", "generated", "-B", "native", "-G", "Ninja",
                       "-DCMAKE_BUILD_TYPE=Release", "-DWINDAOT_BUILD_ARCH=x64"])
    step("compile", ["cmake", "--build", "native", "--target", "app", "--parallel", args.jobs])
    image = out / "native/bin" / (APP + ".exe")
    report["wind_sha256"] = sha(image)
    step("wind", [image], env)
    for mode in ("0", "1"):
        step("wind-gc" + mode, [image], dict(env, DN2CPP_GC_INCREMENTAL=mode, DN2CPP_GC_STATS="1"))
    require(all(sha(managed / name) == digest for name, digest in hashes.items()), "Managed controls changed")
    require(sha(image) == report["wind_sha256"], "WindAOT executable changed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("archive", "tool", "runtime-pack", "nativeaot-packages", "xunit-packages", "out"):
        parser.add_argument("--" + key, type=lambda s: Path(s).resolve(), required=key != "xunit-packages")
    parser.add_argument("-j", "--jobs", type=int, default=1)
    parser.add_argument("--preinitstatics", action=argparse.BooleanOptionalAction, default=True,
                        help="Follow SDK single-module -O static preinitialization (default on)")
    parser.add_argument("--stack-trace-line-numbers", action=argparse.BooleanOptionalAction, default=True,
                        help="Use matching portable PDBs for WindAOT failure locations (default on)")
    args = parser.parse_args()
    if os.name != "nt" or os.environ.get("VSCMD_ARG_TGT_ARCH") not in ("x64", "amd64"):
        parser.error("Use a Windows x64 Visual Studio developer shell")
    if args.jobs < 1 or args.out.exists() and (not args.out.is_dir() or any(args.out.iterdir())):
        parser.error("Use a positive job count and a new or empty output directory")
    ctypes.windll.kernel32.SetErrorMode(3)
    args.out.mkdir(parents=True, exist_ok=True)
    src = args.out / "src"
    inputs = extract(args.archive, src)
    report = dict(commit=COMMIT, archive_sha256=ARCHIVE_SHA256, source_sha256=inputs, tool_sha256=sha(args.tool),
                  steps={}, success=False)
    try:
        execute(args, report)
        steps = report["steps"]
        # CoreCLR has no trimming or native exports. Record its original failure
        # independently, including whether the untrimmed control finished Main.
        core = steps["coreclr"]
        report["coreclr_baseline"] = (core["complete"] and core["exit"] == 1 and core["passed"] == 1
                                      and core["entries"]["DependencyInjectionPattern"] == "pass")
        report["success"] = report["coreclr_baseline"] and all(
            steps[n]["success"] for n in ("sdk", "wind", "wind-gc0", "wind-gc1"))
    finally:
        report["sources_unchanged"] = all((src / n).is_file() and sha(src / n) == h for n, h in inputs.items())
        report["success"] &= report["sources_unchanged"]
        (args.out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return 0 if report["success"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
