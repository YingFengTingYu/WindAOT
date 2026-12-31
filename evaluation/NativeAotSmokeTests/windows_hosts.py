#!/usr/bin/env python3
"""Run the three pinned Windows x64 NativeAOT native hosts with both compilers."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import shutil
import tarfile

from check import ARCHIVE_SHA256, COMMIT, EXPECTED_EXIT, run, sha


# Relative to src/tests/nativeaot. The EXE hosts are outside SmokeTests.
PROJECTS = {
    "CustomMain": ("CustomMain", "CustomMainNative.cpp", "CustomMainNative.lib"),
    "CustomMainWithStubExe": ("CustomMainWithStubExe", "CustomMainWithStubExeNative.cpp",
                              "CustomMainWithStubExeNative.exe"),
    "SharedLibrary": ("SmokeTests/SharedLibrary", "SharedLibrary.cpp", "SharedLibraryDriver.exe"),
}


def extract(archive, src, projects):
    if sha(archive) != ARCHIVE_SHA256:
        raise ValueError("Wrong runtime archive digest")
    prefix = f"runtime-{COMMIT}/"
    paths = {prefix + n: n for n in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")}
    for name in projects:
        directory, driver, _ = PROJECTS[name]
        for f in (name + ".csproj", name + ".cs", "CMakeLists.txt", driver):
            paths[prefix + "src/tests/nativeaot/" + directory + "/" + f] = name + "/" + f

    hashes = {}
    with tarfile.open(archive, "r|gz") as data:
        for member in data:
            target = paths.pop(member.name, None)
            if target is None:
                continue
            if not member.isfile():
                raise ValueError(member.name)
            file = src / target
            file.parent.mkdir(exist_ok=True, parents=True)
            file.write_bytes(data.extractfile(member).read())
            hashes[target] = sha(file)
            if not paths:
                break
    if paths:
        raise ValueError(f"Missing original files {sorted(paths)}")
    return hashes


def execute(args, name, report):
    out = args.out / name
    src = args.out / "src" / name
    project = src / (name + ".csproj")
    for folder in ("host", "managed", "feed", "publish"):
        (out / folder).mkdir(parents=True)
    env = dict(os.environ, TargetFramework="net11.0", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_CLI_HOME=str(out / "home"), NUGET_PACKAGES=str(out / "packages"))
    env.pop("DN2CPP_GC_INCREMENTAL", None)

    def step(label, cmd, environment=env, expected=0):
        path = out / (label + ".log")
        status = run(cmd, path, environment, out, 180 if expected else 3600)
        report[label] = status
        if status["exit"] != expected:
            raise RuntimeError(f"{name} {label} exited {status['exit']}, expected {expected}. See {path} and .err")

    # These are the Win32 settings normally supplied by the parent CMake project.
    (out / "host/CMakeLists.txt").write_text(
        "cmake_minimum_required(VERSION 3.16)\nproject(NativeHost LANGUAGES CXX)\n"
        "set(CLR_CMAKE_HOST_WIN32 ON)\nset(CLR_CMAKE_TARGET_WIN32 ON)\n"
        "set(CMAKE_MSVC_RUNTIME_LIBRARY MultiThreaded)\nadd_compile_definitions(TARGET_WINDOWS)\n"
        f'add_subdirectory("../../src/{name}" native)\n', encoding="utf-8")
    release = ["-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release"]
    step("host-configure", ["cmake", "-S", "host", "-B", "companion", *release])
    step("host-build", ["cmake", "--build", "companion", "--parallel", args.jobs])
    driver = out / "companion/native" / PROJECTS[name][2]
    report["driver_sha256"] = sha(driver)

    common = ["-m:1", "-p:Configuration=Release", "-p:TargetArchitecture=x64", "-p:TargetsWindows=true",
              "-p:TargetOS=windows", "-p:LibFileExt=.lib", "-p:EnableDefaultCompileItems=false",
              "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
              "-p:AppendTargetFrameworkToOutputPath=false", "-p:AppendRuntimeIdentifierToOutputPath=false",
              "-p:NuGetAudit=false", "-p:EnableAggressiveTrimming=true", "-p:EmbedUntrackedSources=false",
              f"-p:PathMap={src}=/_/{name}", f"-p:RestoreSources={out / 'feed'}"]
    step("managed", ["dotnet", "msbuild", project, "-restore", "-t:Build", *common, "-p:PublishAot=false",
                     "-p:GenerateRuntimeConfigurationFiles=true", f"-p:OutputPath={out / 'managed'}/",
                     "-getProperty:CustomNativeMain,NativeLib,OutputType,StackTraceSupport",
                     "-getResultOutputFile:evaluated.json"])
    props = json.loads((out / "evaluated.json").read_bytes())["Properties"]
    custom = props["CustomNativeMain"].lower() == "true"
    shared = props["NativeLib"].lower() == "shared"
    if shared != (driver.suffix == ".exe") or custom != (props["OutputType"].lower() == "exe"):
        raise ValueError(f"Unexpected project settings {props}")
    options = ["--custom-native-main", "shared" if shared else "executable"] if custom else ["--windows-library"]
    if args.explicit_exports:
        options.extend(["--generateunmanagedentrypoints", name])
    if not shared:
        shutil.copyfile(driver, out / "publish" / driver.name)
    sdk = dict(env, NUGET_PACKAGES=str(args.nativeaot_packages))
    step("sdk-build", ["dotnet", "publish", project, *common, "-r", "win-x64", "-p:PublishAot=true",
                       "-p:RuntimeFrameworkVersion=11.0.1", "-p:IlcSingleThreaded=true",
                       f"-p:OutputPath={out / 'publish'}/", "-o", out / "sdk"], sdk)

    def run_host(label, directory):
        exe = directory / (name + ".exe")
        image = exe.with_suffix(".dll") if shared else exe
        report[label + "_sha256"] = sha(image)
        if shared:
            shutil.copyfile(driver, exe)
            if sha(exe) != report["driver_sha256"]:
                raise ValueError(f"Changed native driver {exe}")
        step(label + "-exports", ["dumpbin", "/exports", image])
        step(label, [exe], expected=EXPECTED_EXIT)
        if label == "wind":
            for mode in ("0", "1"):
                step("wind-gc" + mode, [exe], dict(env, DN2CPP_GC_INCREMENTAL=mode), EXPECTED_EXIT)

    run_host("sdk", out / "sdk")
    il = out / "managed" / (name + ".dll")
    report["il_sha256"] = sha(il)
    cli = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    step("export", [*cli, il, "--target", "x64", "--platform", "windows", "--runtime-pack", args.runtime_pack,
                    "--reflection-discovery", "retained", "--reflection-members", "roots",
                    "--jobs", args.jobs, *options, "-o", out / "generated"])
    manifest = json.loads((out / "generated/windaot.json").read_bytes())
    if (manifest["assemblies"][0]["Sha256"].lower() != report["il_sha256"]
            or manifest["runtimePack"]["rid"] != "win-x64"
            or manifest.get("customNativeMain") != (options[1] if custom else None)
            or manifest.get("unmanagedEntryPointAssemblies", []) != ([name] if args.explicit_exports else [])
            or not custom and (manifest.get("nativeLib") != "Shared" or manifest["stackTraceSupport"])):
        raise ValueError(f"Export settings mismatch for {name}")
    configure = ["cmake", "-S", "generated", "-B", "native", *release, "-DWINDAOT_BUILD_ARCH=x64"]
    if not shared:
        configure.append(f"-DWINDAOT_NATIVE_MAIN_LIBRARY:FILEPATH={driver}")
    step("native-configure", configure)
    step("native-build", ["cmake", "--build", "native", "--target", "app", "--parallel", args.jobs])
    run_host("wind", out / "native/bin")
    if sha(driver) != report["driver_sha256"] or sha(il) != report["il_sha256"]:
        raise ValueError("Build inputs changed during execution")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("archive", "tool", "runtime-pack", "nativeaot-packages", "out"):
        parser.add_argument("--" + key, type=lambda s: Path(s).resolve(), required=True)
    parser.add_argument("--project", choices=PROJECTS, action="append")
    parser.add_argument("--jobs", type=int, default=1)
    parser.add_argument("--explicit-exports", action="store_true", help="Select the main assembly for named exports")
    args = parser.parse_args()
    if os.name != "nt" or os.environ.get("VSCMD_ARG_TGT_ARCH") not in ("x64", "amd64"):
        parser.error("Use a Windows x64 VS developer shell")
    projects = args.project or list(PROJECTS)
    if args.jobs < 1 or len(set(projects)) != len(projects):
        parser.error("Use a positive job count and distinct projects")
    ctypes.windll.kernel32.SetErrorMode(3)
    args.out.mkdir(parents=True)
    src = args.out / "src"
    hashes = extract(args.archive, src, projects)
    report = dict(commit=COMMIT, archive_sha256=ARCHIVE_SHA256, sources=hashes, tool_sha256=sha(args.tool),
                  explicit_exports=args.explicit_exports, projects={})
    try:
        for name in projects:
            steps = report["projects"][name] = {}
            execute(args, name, steps)
            print(name, "SDK and WindAOT returned", EXPECTED_EXIT, flush=True)
    finally:
        report["sources_unchanged"] = all((src / n).is_file() and sha(src / n) == h for n, h in hashes.items())
        (args.out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if not report["sources_unchanged"]:
        raise ValueError("Original sources changed")


if __name__ == "__main__":
    main()
