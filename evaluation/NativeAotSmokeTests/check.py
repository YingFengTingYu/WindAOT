#!/usr/bin/env python3
"""Standalone Linux harness for unchanged, pinned dotnet/runtime SmokeTests."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tarfile
import time

COMMIT = "ee358105ac01d75539f3b08a5afd8230664af4ff"
ARCHIVE_SHA256 = "ff91e86727a1ce1cf744b25797ef7ae2046dc4c652ff8211647022d1e254fa86"
PREFIX = f"runtime-{COMMIT}/src/tests/nativeaot/SmokeTests/"
# Explicitly supported project setup; never run a source with omitted requirements.
PROJECTS = {
    "FrameworkStrings/Baseline": ["FrameworkStrings/Baseline.csproj", "FrameworkStrings/Program.cs"],
    "FrameworkStrings/UseSystemResourceKeys": ["FrameworkStrings/UseSystemResourceKeys.csproj",
                                                "FrameworkStrings/Program.cs"],
    "HardwareIntrinsics/X64Baseline": ["HardwareIntrinsics/X64Baseline.csproj",
                                        "HardwareIntrinsics/Program.cs"],
    "AttributeTrimming/AttributeTrimming": ["AttributeTrimming/AttributeTrimming.csproj",
                                            "AttributeTrimming/AttributeTrimming.cs"],
    "DynamicGenerics/DynamicGenerics": ["DynamicGenerics/" + n for n in (
        'Assertion.cs',
        'B279085.cs',
        'B282745.cs',
        'DynamicGenerics.csproj',
        'DynamicGenerics.main.cs',
        'GenericVirtualMethods.cs',
        'GitHub21379.cs',
        'Github118072.cs',
        'Internal/ClassInfo.cs',
        'Internal/Runner.cs',
        'Internal/TestInfo.cs',
        'Logger.cs',
        'MetadataAttribs.cs',
        'TypeOfRepo.cs',
        'UniversalConstrainedCalls.cs',
        'activation.cs',
        'arrays.cs',
        'blockedtypes.cs',
        'constraints.cs',
        'dictionaries.cs',
        'expressions.cs',
        'fieldlayout.cs',
        'fieldreflection.cs',
        'genericmethods.cs',
        'interfaces.cs',
        'list.cs',
        'methodconstraints.cs',
        'partial_universal_generics.cs',
        'rd.xml',
        'rdexperience.cs',
        'statics.cs',
        'threadstatics.cs',
        'universal_generics.cs',
    )],
    "Exceptions/Exceptions": ["Exceptions/Exceptions.csproj", "Exceptions/Exceptions.cs"],
    "Reflection/Reflection": ["Reflection/Reflection.csproj", "Reflection/Reflection.cs"],
    "Reflection/Reflection_FromUsage": ["Reflection/Reflection_FromUsage.csproj",
                                         "Reflection/Reflection.cs"],
    "StackTraceMetadata/StackTraceMetadata": ["StackTraceMetadata/StackTraceMetadata.csproj",
                                               "StackTraceMetadata/StackTraceMetadata.cs",
                                               "StackTraceMetadata/BodyFoldingTest.cs"],
    "StackTraceMetadata/StackTraceMetadata_Stripped": ["StackTraceMetadata/StackTraceMetadata_Stripped.csproj",
                                                        "StackTraceMetadata/StackTraceMetadata.cs",
                                                        "StackTraceMetadata/BodyFoldingTest.cs"],
    "Preinitialization/Preinitialization": ["Preinitialization/Preinitialization.csproj",
                                              "Preinitialization/Preinitialization.cs"],
    "PInvoke/PInvoke": ["PInvoke/PInvoke.csproj", "PInvoke/PInvoke.cs",
                        "PInvoke/CMakeLists.txt", "PInvoke/PInvokeNative.cpp"],
    "UnitTests/UnitTests": ["UnitTests/" + n for n in (
        "UnitTests.csproj", "BasicThreading.cs", "Delegates.cs", "Devirtualization.cs",
        "Generics.cs", "Interfaces.cs", "MiscTests.cs", "Ordering.cs", "Threading.cs",
        "StackTraces.cs", "Main.cs", "order.txt")],
}
EXPECTED_EXIT = 100

def sha(path):
    with path.open("rb") as stream:
        # Apple's command-line tools may supply Python 3.9.
        digest = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
        return digest.hexdigest()

def run(args, log, env, cwd, timeout):
    started = time.monotonic()
    print(f"{log.name}: {' '.join(map(str, args))}", flush=True)
    with log.open("wb") as stdout, log.with_suffix(".err").open("wb") as stderr:
        try:
            p = subprocess.run([str(x) for x in args], stdout=stdout, stderr=stderr,
                               cwd=cwd, env=env, timeout=timeout, check=False)
            status = p.returncode
        except subprocess.TimeoutExpired:
            status = 124
    return {"exit": status, "seconds": round(time.monotonic()-started, 2)}

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", required=True, type=Path)
    parser.add_argument("--tool", required=True, type=Path)
    parser.add_argument("--runtime-pack", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--project", default="FrameworkStrings/Baseline", choices=PROJECTS)
    parser.add_argument("--jobs", default=4, type=int)
    args = parser.parse_args()
    for field in ("archive", "tool", "runtime_pack", "out"):
        setattr(args, field, getattr(args, field).resolve())
    if sha(args.archive) != ARCHIVE_SHA256:
        parser.error("archive SHA256 mismatch; use the pinned runtime source tarball")
    out = args.out
    out.mkdir(parents=True, exist_ok=False)
    source = out / "src"
    source.mkdir()
    # Read only selected exact upstream files, not arbitrary archive paths.
    provenance = {}
    paths = {PREFIX + relative: relative for relative in PROJECTS[args.project]}
    paths.update({f"runtime-{COMMIT}/{n}": n for n in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")})
    with tarfile.open(args.archive, "r|gz") as archive:
        for member in archive:
            relative = paths.pop(member.name, None)
            if relative is not None:
                target = source / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(archive.extractfile(member).read())
                provenance[relative] = sha(target)
                if not paths:
                    break
    if paths:
        raise ValueError(f"Missing pinned archive members: {paths}")
    project = source / (args.project + ".csproj")
    name = project.stem
    managed, generated, native = [out / item for item in ("managed", "generated", "native")]
    host = os.environ.copy()
    for label in ("host-home", "host-nuget", "empty-home", "empty-nuget", "empty-feed"):
        (out / label).mkdir()
    host.update(DOTNET_CLI_HOME=str(out/"host-home"), NUGET_PACKAGES=str(out/"host-nuget"),
                DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_USE_MSBUILD_SERVER="0")
    wind = host.copy()
    wind.update(HOME=str(out/"empty-home"), DOTNET_CLI_HOME=str(out/"empty-home"),
                NUGET_PACKAGES=str(out/"empty-nuget"))
    report = {"upstream_commit": COMMIT, "archive_sha256": ARCHIVE_SHA256,
              "project": args.project, "source_sha256": provenance, "expected_exit": EXPECTED_EXIT,
              "tool_sha256": sha(args.tool), "target": "linux-x64", "steps": {}}
    props = ["-p:TargetFramework=net11.0", "-p:EnableDefaultCompileItems=false",
             "-p:EnableAggressiveTrimming=true", "-p:PublishAot=false", "-p:NuGetAudit=false"]
    def step(label, command, environment=host, timeout=1800):
        result = run(command, out/(label+".log"), environment, out, timeout)
        report["steps"][label] = result
        return result["exit"]
    def finish(result):
        report["classification"] = result
        current = {p: sha(source/p) for p in provenance}
        report["original_sources_unchanged"] = current == provenance
        (out/"report.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
        print(result, flush=True)
        return 0 if result == "pass" and current == provenance else 1
    if step("restore", ["dotnet", "restore", project, *props, "--source", out/"empty-feed"]):
        return finish("managed-restore-failed")
    if step("build", ["dotnet", "build", project, *props, "-c", "Release", "--no-restore",
                      "-o", managed, "-m:1", "-nodeReuse:false"]):
        return finish("managed-build-failed")
    dll = managed/(name+".dll")
    report["managed_sha256"] = sha(dll)
    if args.project == "PInvoke/PInvoke":
        companion = out / "companion"
        # Preserve the original native CMake project; standalone SDK lacks the repo-level CMake runner.
        wrapper = out / "companion-wrapper"
        wrapper.mkdir()
        (wrapper/"CMakeLists.txt").write_text(
            'cmake_minimum_required(VERSION 3.16)\nproject(NativeAotSmokeCompanion LANGUAGES CXX)\n'
            'add_subdirectory("../src/PInvoke" native)\n', encoding="utf-8")
        if step("companion-configure", ["cmake", "-S", wrapper, "-B", companion,
                                       "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release"]):
            return finish("native-companion-configure-failed")
        if step("companion-build", ["cmake", "--build", companion,
                                   "--target", "PInvokeNative", "--parallel", args.jobs]):
            return finish("native-companion-build-failed")
        library = companion/"native"/"libPInvokeNative.so"
        report["native_companion_sha256"] = sha(library)
        for env in (host, wind):
            existing = env.get("LD_LIBRARY_PATH")
            env["LD_LIBRARY_PATH"] = str(library.parent) + (os.pathsep+existing if existing else "")
    # NativeAOT SmokeTests' success convention is 100, not shell exit 0.
    report["coreclr_matches_expected"] = step("coreclr", ["dotnet", dll], timeout=120) == EXPECTED_EXIT
    if args.project == "DynamicGenerics/DynamicGenerics":
        # Official rd.xml includes closed generic method instantiations, not just type roots.
        # There is no verified equivalent in WindAOT's reflection-root CLI. Preserve the
        # file intact and record the unsupported contract rather than run a weakened test.
        return finish("nativeaot-rdxml-contract-not-mapped")
    if args.project == "FrameworkStrings/UseSystemResourceKeys":
        # The locked BCL is the ordinary resource-bearing pack, not Microsoft’s
        # special resource-key build. Folding a switch cannot establish that its
        # resource manifest is empty.
        return finish("nativeaot-resource-key-pack-not-available")
    if args.project == "StackTraceMetadata/StackTraceMetadata_Stripped":
        # The project deliberately disables stack-trace support; no corresponding
        # tested WindAOT option exists. Keep the original assertion and stop here.
        return finish("nativeaot-stacktrace-stripping-contract-not-mapped")
    converter_options = []
    if args.project == "HardwareIntrinsics/X64Baseline":
        report["configuration_warning"] = (
            "The original NativeAOT baseline and file-size bounds are not the "
            "WindAOT portable x86-64 instruction policy: this run is a policy contrast "
            "and converter diagnostic, not equivalent compiler configuration.")
    if args.project in ("Reflection/Reflection_FromUsage", "Preinitialization/Preinitialization"):
        # Their original project disables ILC metadata trimming. Use the corresponding
        # WindAOT reflection-metadata policy, not an assertion/source change.
        converter_options.extend(["--reflection-trim-level", "none"])
    report["converter_options"] = converter_options
    if step("export", [args.tool, dll, "--platform", "linux", "--target", "x64",
                       "--runtime-pack", args.runtime_pack, "--jobs", args.jobs,
                       *converter_options, "-o", generated], wind, 7200):
        return finish("windaot-export-failed")
    emitted = json.loads((generated/"windaot.json").read_text())
    report["runtime_pack"] = emitted["runtimePack"]
    report["target_profile"] = emitted["targetProfile"]
    report["generated_translation_units"] = emitted["translationUnits"]
    if step("configure", ["cmake", "-S", generated, "-B", native, "-G", "Ninja",
                          "-DCMAKE_BUILD_TYPE=Release"], wind):
        return finish("native-configure-failed")
    if step("compile", ["cmake", "--build", native, "--target", "app", "--parallel", args.jobs], wind, 14400):
        return finish("native-compile-failed")
    exe = native/"bin"/name
    report["native_sha256"] = sha(exe)
    report["native_bytes"] = exe.stat().st_size
    result = step("native", [exe], wind, 120)
    report["native_matches_expected"] = result == EXPECTED_EXIT
    if args.project == "HardwareIntrinsics/X64Baseline" and result == EXPECTED_EXIT:
        return finish("native-policy-contrast-passed-not-equivalent")
    if args.project == "Exceptions/Exceptions" and result == 42:
        return finish("native-server-gc-prerequisite-unavailable")
    return finish("pass" if result == EXPECTED_EXIT else "native-execution-failed")

if __name__ == "__main__":
    import resource
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    raise SystemExit(main())
