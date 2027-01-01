#!/usr/bin/env python3
"""Exercise unchanged NativeAOT SmokeTests using the Windows SDK and WindAOT CLI."""
import argparse
import ctypes
import json
import os
from pathlib import Path
import re
import shutil
import tarfile

from check import ARCHIVE_SHA256, COMMIT, EXPECTED_EXIT, PREFIX, PROJECTS, run, sha

SMOKE = {**PROJECTS, "Win32Resources/Win32Resources":
         ["Win32Resources/" + n for n in ("Win32Resources.csproj", "Win32Resources.cs", "test.res")]}
FACTS = {"GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints":
         ["GenerateUnmanagedEntryPoints/" + path + suffix
          for path in ("GenerateUnmanagedEntryPoints", "ReferencedAssembly1/ReferencedAssembly1",
                       "ReferencedAssembly2/ReferencedAssembly2") for suffix in (".csproj", ".cs")]}
RUNNER = ["XUnitWrapperGenerator/" + name for name in (
    "CodeBuilder.cs", "Descriptors.cs", "ImmutableDictionaryValueComparer.cs", "ITestInfo.cs",
    "OptionsHelper.cs", "RoslynUtils.cs", "RuntimeConfiguration.cs", "RuntimeTestModes.cs",
    "SymbolExtensions.cs", "TargetFrameworkMonikers.cs", "TestPlatforms.cs", "TestRuntimes.cs",
    "XUnitWrapperGenerator.cs", "XUnitWrapperGenerator.props")] + ["XUnitWrapperLibrary/TestFilter.cs"]
PROPERTIES = ("AssemblyName", "TargetFramework", "TargetArchitecture", "TargetsWindows",
              "CLRTestTargetUnsupported", "DefineConstants", "AllowUnsafeBlocks", "Features",
              "ServerGarbageCollection", "UseSystemResourceKeys", "InvariantGlobalization",
              "IlcTrimMetadata", "StackTraceSupport", "StackTraceLineNumberSupport",
              "IlcOrderFile", "Win32Resource", "EnableAggressiveTrimming", "Optimize",
              "EmbedUntrackedSources", "DebugType", "IlcExportUnmanagedEntrypoints")
ITEMS = ("Compile", "CMakeProjectReference", "RdXmlFile", "IlcArg", "UnmanagedEntryPointsAssembly")


def read_sources(archive, names):
    if sha(archive) != ARCHIVE_SHA256:
        raise ValueError("Wrong runtime archive digest")
    paths = {PREFIX + item: item for name in names for item in SMOKE.get(name, ())}
    if any(name in FACTS for name in names):
        paths.update({f"runtime-{COMMIT}/src/tests/nativeaot/{item}": item
                      for name in names for item in FACTS.get(name, ())})
        paths.update({f"runtime-{COMMIT}/src/tests/Common/{item}": "Common/" + item for item in RUNNER})
    paths.update({f"runtime-{COMMIT}/{n}": n for n in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")})
    files = {}
    with tarfile.open(archive, "r|gz") as stream:
        for member in stream:
            key = paths.pop(member.name, None)
            if key:
                if not member.isfile():
                    raise ValueError(member.name)
                files[key] = stream.extractfile(member).read()
                if not paths:
                    break
    if paths:
        raise ValueError(f"Missing original inputs: {sorted(paths)}")
    return files


def build_fact_generator(out, step):
    # Use the upstream standalone generator with the selected SDK's Roslyn.
    # It discovers the Facts and owns Main, exception handling and exit codes.
    generator = out / "Generator.csproj"
    generator.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <AssemblyName>XUnitWrapperGenerator</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <Nullable>enable</Nullable>
    <IsRoslynComponent>true</IsRoslynComponent>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Microsoft.CodeAnalysis" HintPath="$(RoslynTargetsPath)/bincore/Microsoft.CodeAnalysis.dll" Private="false" />
    <Reference Include="Microsoft.CodeAnalysis.CSharp" HintPath="$(RoslynTargetsPath)/bincore/Microsoft.CodeAnalysis.CSharp.dll" Private="false" />
    <Compile Include="src/Common/XUnitWrapperGenerator/*.cs" />
    <Compile Include="src/Common/XUnitWrapperLibrary/TestFilter.cs" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    (out / "src/Directory.Build.targets").write_text("""<Project>
  <PropertyGroup>
    <TestBinDir>$(MSBuildThisFileDirectory)bin</TestBinDir>
    <BuildAsStandalone>true</BuildAsStandalone>
    <RuntimeFlavor>coreclr</RuntimeFlavor>
  </PropertyGroup>
  <ItemGroup Condition="'$(OutputType)' == 'Exe'">
    <PackageReference Include="xunit.v3.assert" Version="4.0.2" />
    <PackageReference Include="xunit.v3.extensibility.core" Version="4.0.2" />
    <Analyzer Include="$(MSBuildThisFileDirectory)../generator/XUnitWrapperGenerator.dll" />
  </ItemGroup>
  <Import Project="$(MSBuildThisFileDirectory)Common/XUnitWrapperGenerator/XUnitWrapperGenerator.props" />
</Project>
""", encoding="utf-8")
    return step("generator", ["dotnet", "build", generator, "-c", "Release", "-m:1",
                              "--source", out / "feed", "-p:NuGetAudit=false", "-o", out / "generator",
                              "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false"])


def execute(args, key, files):
    out = args.out / Path(key).name
    out.mkdir()
    folders = ("src", "managed", "host", "packages", "feed", "empty-home", "empty-packages")
    for d in folders:
        (out / d).mkdir()
    src, managed = out / "src", out / "managed"
    project = src / (key + ".csproj")
    inputs = {}
    sources = [*FACTS[key], *("Common/" + n for n in RUNNER)] if key in FACTS else SMOKE[key]
    for name in [*sources, "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]:
        source = src / name
        source.parent.mkdir(parents=True, exist_ok=True)
        source.write_bytes(files[name])
        inputs[name] = sha(source)
    report = dict(upstream_commit=COMMIT, archive_sha256=ARCHIVE_SHA256, project=key,
                  expected_exit=EXPECTED_EXIT, source_sha256=inputs, target="win-" + args.arch,
                  tool_sha256=sha(args.tool), steps={})
    if args.tool.with_suffix(".dll").is_file():
        report["compiler_assembly_sha256"] = sha(args.tool.with_suffix(".dll"))
    host = dict(os.environ, DOTNET_CLI_HOME=str(out / "host"), NUGET_PACKAGES=str(out / "packages"),
                DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_UI_LANGUAGE="en-US", DOTNET_NOLOGO="1",
                DOTNET_CLI_USE_MSBUILD_SERVER="0", VSLANG="1033")
    wind = dict(host, DOTNET_CLI_HOME=str(out / "empty-home"), NUGET_PACKAGES=str(out / "empty-packages"))

    def step(label, command, env=host, timeout=900):
        status = run(command, out / (label + ".log"), env, out, timeout)
        report["steps"][label] = status
        return status["exit"]

    def finish(result):
        report["original_sources_unchanged"] = all((src / n).is_file() and sha(src / n) == h
                                                    for n, h in inputs.items())
        if not report["original_sources_unchanged"]:
            result = "upstream-input-changed"
        report["classification"] = result
        (out / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(key, result, flush=True)
        return result

    # Standalone replacements for missing repository-wide build infrastructure.
    # Evaluate Compile Include/Remove, flags, descriptors and resources in the original csproj.
    # A checkout containing the scratch directory otherwise asks Roslyn to
    # embed even virtual #line documents. Preserve the portable PDB mappings.
    common = ["-p:TargetFramework=net11.0", "-p:EnableDefaultCompileItems=false",
              "-p:EmbedUntrackedSources=false", f"-p:PathMap={src}=/_/SmokeTests",
              "-p:EnableAggressiveTrimming=true", "-p:NuGetAudit=false", "-p:Configuration=Release",
              "-p:TargetArchitecture=" + args.arch, "-p:TargetsWindows=true", "-p:TargetOS=windows",
              "-p:ImportDirectoryBuildProps=false"]
    if key in FACTS:
        if build_fact_generator(out, step):
            return finish("fact-generator-build-failed")
        host["NUGET_PACKAGES"] = str(args.nativeaot_packages or os.environ.get("NUGET_PACKAGES")
                                     or Path.home() / ".nuget/packages")
        host["TargetFramework"] = "net11.0"
        common.extend(["-p:EmitCompilerGeneratedFiles=true",
                       "-p:DirectoryBuildTargetsPath=" + str(src / "Directory.Build.targets")])
    else:
        common.append("-p:ImportDirectoryBuildTargets=false")
    props = [*common, "-p:PublishAot=false"]
    if step("restore", ["dotnet", "restore", project, *props, "--source", out / "feed"]):
        return finish("managed-restore-failed")
    evaluated = out / "evaluated.json"
    if step("build", ["dotnet", "msbuild", project, *props, "-t:Build", "-m:1", "-nr:false",
                      "-p:OutputPath=" + str(managed), "-p:AppendTargetFrameworkToOutputPath=false",
                      "-getProperty:" + ",".join(PROPERTIES), "-getItem:" + ",".join(ITEMS),
                      "-getResultOutputFile:" + str(evaluated)]):
        return finish("managed-build-failed")
    evaluation = json.loads(evaluated.read_bytes())
    if key in FACTS:
        runners = list((project.parent / "obj").rglob("SimpleRunner.g.cs"))
        if len(runners) != 1:
            return finish("missing-standalone-runner")
        # Reject an empty or filtered runner even if its generated Main returns 100.
        tests = project.with_suffix(".cs").read_text(encoding="utf-8-sig")
        facts = re.findall(r"\[Fact\]\s+public\s+void\s+(\w+)\(\)", tests)
        generated = runners[0].read_text(encoding="utf-8-sig")
        if not facts or len(facts) != tests.count("[Fact]") or any(
                generated.count(f".{name}();") != 1 for name in facts):
            return finish("incomplete-fact-discovery")
        report["facts"] = facts
        report["generated_runner_sha256"] = sha(runners[0])
        report["generator_sha256"] = sha(out / "generator/XUnitWrapperGenerator.dll")
    cfg = report["properties"] = evaluation["Properties"]
    items = report["items"] = {k: [v["Identity"] for v in evaluation["Items"][k]] for k in ITEMS}
    if cfg["CLRTestTargetUnsupported"].lower() == "true":
        return finish("unsupported-upstream-target")
    name = cfg["AssemblyName"]
    dll = managed / (name + ".dll")
    report["managed_sha256"] = sha(dll)
    runtime_config = managed / (name + ".runtimeconfig.json")
    report["runtime_config"] = json.loads(runtime_config.read_bytes())["runtimeOptions"]
    if items["CMakeProjectReference"]:
        wrapper = out / "companion-wrapper"
        wrapper.mkdir()
        # The upstream native test host provides these two platform definitions.
        original = project.parent / items["CMakeProjectReference"][0]
        if len(items["CMakeProjectReference"]) != 1 or original.name != "CMakeLists.txt":
            return finish("unsupported-native-companion")
        (wrapper / "CMakeLists.txt").write_text(
            "cmake_minimum_required(VERSION 3.16)\nproject(SmokeCompanion LANGUAGES CXX)\n"
            "set(CLR_CMAKE_HOST_WIN32 ON)\nadd_compile_definitions(TARGET_WINDOWS)\n"
            'add_subdirectory("' + original.parent.as_posix() + '" native)\n', encoding="utf-8")
        dep = out / "companion"
        companion_flags = []
        if args.min_os or args.export_only:
            # Use the selected PE floor on both sides of the interop test.
            # Keep the upstream source and its CMake project untouched.
            companion_flags.extend(["-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded",
                                    "-DCMAKE_SHARED_LINKER_FLAGS=/SUBSYSTEM:WINDOWS," + (args.min_os or "6.1")])
        if key == "PInvoke/PInvoke" and args.arch == "x86":
            # The unannotated CheckString callback is used as StringFuncPtr
            # (__stdcall). The convention is significant on x86 only.
            companion_flags.append("-DCMAKE_CXX_FLAGS=/Gz")
        if step("companion-configure", ["cmake", "-G", "Ninja", "-S", wrapper, "-B", dep,
                                        "-DCMAKE_BUILD_TYPE=Release", *companion_flags]):
            return finish("native-companion-configure-failed")
        if step("companion-build", ["cmake", "--build", dep, "--parallel", args.jobs]):
            return finish("native-companion-build-failed")
        libs = sorted((dep / "native").glob("*.dll"))
        if not libs:
            return finish("native-companion-missing")
        report["companion"] = {p.name: sha(p) for p in libs}
        for env in (host, wind):
            env["PATH"] = str(dep / "native") + os.pathsep + env["PATH"]

    # The apphost (not dotnet.exe) owns the main module's Win32 resources.
    control_command = [managed / (name + ".exe")]
    if args.arch == "x86" and report.get("companion"):
        # TargetArchitecture alone leaves the standalone SDK apphost at the
        # host bitness. A 64-bit control cannot load the x86 companion.
        root = os.environ.get("DOTNET_ROOT_X86")
        if not root and os.environ.get("ProgramFiles(x86)"):
            root = Path(os.environ["ProgramFiles(x86)"]) / "dotnet"
        if root and (Path(root) / "dotnet.exe").is_file():
            control_command = [Path(root) / "dotnet.exe", dll]
    code = step("coreclr", control_command, timeout=180)
    report["coreclr_matches_expected"] = code == EXPECTED_EXIT
    if args.nativeaot_packages:
        # The SDK removes the global TargetFramework property while evaluating
        # the outer restore graph. The runtime repo normally supplies its TFM
        # from Directory.Build.props. Supply the same default for that graph.
        sdk = dict(host, NUGET_PACKAGES=str(args.nativeaot_packages), TargetFramework="net11.0")
        sdk_props = [p for p in common if not p.startswith("-p:TargetFramework=")]
        control = out / "sdk-control"
        if not step("nativeaot-build", ["dotnet", "publish", project, *sdk_props, "-p:PublishAot=true",
                                         "-p:RuntimeFrameworkVersion=11.0.1", "-r", report["target"], "-m:1",
                                         "--source", out / "feed", "-o", control], sdk, timeout=3600):
            if key in FACTS:
                generated = list((project.parent / "obj").rglob("SimpleRunner.g.cs"))
                if not generated or any(sha(p) != report["generated_runner_sha256"] for p in generated):
                    return finish("fact-runner-mismatch")
            image = control / (name + ".exe")
            report["nativeaot_sha256"] = sha(image)
            code = step("nativeaot", [image], sdk, 180)
            report["nativeaot_matches_expected"] = code == EXPECTED_EXIT
    if args.controls_only:
        expected = "nativeaot_matches_expected" if args.nativeaot_packages else "coreclr_matches_expected"
        return finish("controls-only" if report.get(expected) else "control-failed")

    # NativeAOT discovers the surviving rows. WindAOT normally diagnoses
    # incomplete discovery. Apply the same policy to every original project.
    options = report["converter_options"] = ["--reflection-discovery", args.reflection_discovery]
    members = "usage" if cfg["IlcTrimMetadata"].lower() == "false" else "roots"
    if args.reflection_members != "project":
        members = args.reflection_members
    options.extend(["--reflection-members", members])
    export_assemblies = items["UnmanagedEntryPointsAssembly"]
    if export_assemblies and cfg["IlcExportUnmanagedEntrypoints"].lower() != "true":
        return finish("unsupported-native-export-policy")
    for assembly in export_assemblies:
        options.extend(["--generateunmanagedentrypoints", assembly])
    preinit = "--preinitstatics" in items["IlcArg"] and "--nopreinitstatics" not in items["IlcArg"]
    if preinit:
        options.append("--preinitstatics")
    line_numbers = cfg["StackTraceLineNumberSupport"].lower() == "true" and cfg["StackTraceSupport"].lower() != "false"
    if line_numbers:
        options.append("--stack-trace-line-numbers")
    order_hash = None
    if cfg["IlcOrderFile"]:
        order = (project.parent / cfg["IlcOrderFile"]).resolve()
        if not order.is_relative_to(src) or inputs.get(order.relative_to(src).as_posix()) != sha(order):
            return finish("method-order-input-mismatch")
        order_hash = sha(order)
        options.extend(["--order", str(order)])
    directives = []
    for item in items["RdXmlFile"]:
        path = (project.parent / item).resolve()
        if not path.is_relative_to(src) or inputs.get(path.relative_to(src).as_posix()) != sha(path):
            return finish("rdxml-input-mismatch")
        options.extend(["--rdxml", str(path)])
        directives.append(sha(path))
    if "BASELINE_INTRINSICS" in cfg["DefineConstants"].split(";"):
        report["configuration_warning"] = "ILC executable size and instruction set policy contrast"
    cli = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    gen, native = out / "generated", out / "native"
    if args.min_os:
        options.extend(["--min-os", args.min_os])
    if step("export", [*cli, dll, "--platform", "windows", "--target", args.arch,
                       "--runtime-pack", args.runtime_pack, "--jobs", args.jobs, *options, "-o", gen], wind, 3600):
        return finish("windaot-export-failed")
    emitted = json.loads((gen / "windaot.json").read_bytes())
    if emitted.get("unmanagedEntryPointAssemblies", []) != export_assemblies:
        return finish("native-export-policy-mismatch")
    report["method_order"] = emitted.get("methodOrder")
    if (report["method_order"] or {}).get("sha256") != order_hash:
        return finish("method-order-input-mismatch")
    report["runtime_directives"] = emitted.get("runtimeDirectives", [])
    if [f["sha256"] for f in report["runtime_directives"]] != directives:
        return finish("rdxml-input-mismatch")
    report["reflection_discovery"] = emitted.get("reflectionDiscovery")
    if report["reflection_discovery"] != args.reflection_discovery:
        return finish("reflection-discovery-policy-mismatch")
    report["reflection_members"] = emitted.get("reflectionMembers")
    if report["reflection_members"] != members:
        return finish("reflection-member-policy-mismatch")
    report["preinitialize_statics"] = emitted.get("preinitializeStatics", False)
    if report["preinitialize_statics"] != preinit:
        return finish("preinitialization-policy-mismatch")
    report["stack_trace_support"] = emitted.get("stackTraceSupport")
    report["stack_trace_line_numbers"] = emitted.get("stackTraceLineNumbers", False)
    if report["stack_trace_line_numbers"] != line_numbers:
        return finish("stack-trace-line-number-policy-mismatch")
    report["use_system_resource_keys"] = emitted.get("useSystemResourceKeys")
    if cfg["UseSystemResourceKeys"].lower() == "true" and (
            report["runtime_config"].get("configProperties", {}).get("System.Resources.UseSystemResourceKeys") is not True
            or report["use_system_resource_keys"] is not True):
        return finish("nativeaot-resource-key-policy-mismatch")
    if cfg["StackTraceSupport"].lower() == "false" and (
            report["runtime_config"].get("configProperties", {}).get("System.Diagnostics.StackTrace.IsSupported") is not False
            or report["stack_trace_support"] is not False):
        return finish("nativeaot-stacktrace-stripping-contract-not-mapped")
    report.update(runtime_pack=emitted["runtimePack"], target_profile=emitted["targetProfile"],
                  tool_version=emitted["version"], generated_translation_units=emitted["translationUnits"])
    if (emitted["assemblies"][0]["Sha256"].lower() != report["managed_sha256"] or
            report["runtime_pack"]["manifestSha256"].lower() != sha(args.runtime_pack / "windaot-runtime.json") or
            report["runtime_pack"]["rid"] != report["target"] or
            (args.min_os and report["target_profile"]["minOS"] != args.min_os)):
        return finish("windaot-input-mismatch")
    if args.export_only:
        return finish("export-only")
    if step("configure", ["cmake", "-S", gen, "-B", native, "-G", "Ninja",
                          "-DCMAKE_BUILD_TYPE=Release", "-DWINDAOT_BUILD_ARCH=" + args.arch], wind):
        return finish("native-configure-failed")
    if step("compile", ["cmake", "--build", native, "--target", "app", "--parallel", args.jobs], wind, 7200):
        return finish("native-compile-failed")
    exe = native / "bin" / (name + ".exe")
    report.update(native_sha256=sha(exe), native_bytes=exe.stat().st_size)
    result = step("native", [exe], wind, 180)
    report["native_matches_expected"] = result == EXPECTED_EXIT
    if cfg["ServerGarbageCollection"].lower() == "true" and result == 42:
        return finish("native-server-gc-prerequisite-unavailable")
    if "configuration_warning" in report:
        return finish("native-policy-contrast")
    return finish("pass" if result == EXPECTED_EXIT else "native-execution-failed")


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    for key in ("archive", "tool", "runtime-pack", "out"):
        ap.add_argument("--" + key, type=Path, required=True)
    ap.add_argument("--nativeaot-packages", type=Path, help="Offline .NET 11.0.1 SDK NativeAOT control cache")
    ap.add_argument("--jobs", type=int, default=3)
    ap.add_argument("--arch", choices=("x64", "x86"), default="x64")
    ap.add_argument("--min-os", choices=("5.1", "5.2", "6.0", "6.1", "6.2", "6.3", "10.0"),
                    help="Windows deployment target for the WindAOT export and its native companion")
    ap.add_argument("--reflection-discovery", choices=("strict", "retained"), default="retained")
    ap.add_argument("--reflection-members", choices=("project", "default", "roots", "usage"), default="project",
                    help="Map IlcTrimMetadata for every project or use an explicit comparison policy")
    ap.add_argument("--project", action="append", choices=[*SMOKE, *FACTS],
                    help="Run a selected project. By default run the SmokeTests projects only.")
    modes = ap.add_mutually_exclusive_group()
    modes.add_argument("--export-only", action="store_true")
    modes.add_argument("--controls-only", action="store_true")
    args = ap.parse_args()
    if os.name != "nt" or os.environ.get("VSCMD_ARG_TGT_ARCH") not in (
            ("x64", "amd64") if args.arch == "x64" else ("x86",)):
        ap.error(f"Use a Windows {args.arch} VS developer shell")
    if not 1 <= args.jobs <= 64:
        ap.error("--jobs must be between 1 and 64")
    for key in ("archive", "tool", "runtime_pack", "out", "nativeaot_packages"):
        if path := getattr(args, key):
            setattr(args, key, path.resolve())
    keys = args.project or list(SMOKE)
    if len(keys) != len(set(keys)):
        ap.error("Duplicate project selection")
    args.out.mkdir(parents=True)
    ctypes.windll.kernel32.SetErrorMode(0x0001 | 0x0002)  # no interactive crash dialogs for child tests
    files = read_sources(args.archive, keys)
    summary = {}
    for key in keys:
        summary[key] = execute(args, key, files)
        (args.out / "results.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    expected = "controls-only" if args.controls_only else "export-only" if args.export_only else "pass"
    return 0 if all(v == expected for v in summary.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
