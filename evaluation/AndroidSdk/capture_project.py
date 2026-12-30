"""Capture one RID of a trusted, isolated .NET 11 Android application copy."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import sys

from capture import ABIS, require


TOOLS = Path(__file__).resolve().parent
RIDS = {"android-" + arch: abi for abi, (arch, _, _) in ABIS.items()}
# The response-only target, build mode and RID must survive both invocations.
# Accept individual configuration values, never a free-form MSBuild command.
PROPERTIES = {key.casefold(): key for key in (
    "AndroidSdkBuildToolsVersion", "AndroidSdkBuildToolsVersionForCompile",
    "TargetPlatformVersion", "SupportedOSPlatformVersion", "JavaMaximumHeapSize",
    "Aapt2DaemonMaxInstanceCount", "AppSettingsDirectory", "UseSharedCompilation",
    "RestoreConfigFile", "RestoreSources", "RestorePackagesPath", "RestoreDisableParallel",
    "NuGetAudit",
)}


def arguments(argv):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--project-copy", required=True, type=Path,
                        help="Copied application .csproj. MSBuild writes bin/obj in the copy and its references.")
    parser.add_argument("--rid", required=True, action="append", choices=RIDS)
    parser.add_argument("--framework", help="Explicit Android TFM for a multi-target application")
    parser.add_argument("--obj", type=Path, help="Actual RID-specific intermediate directory for a custom layout")
    parser.add_argument("--sdk", type=Path, help="Android SDK directory")
    parser.add_argument("--ndk", type=Path, help="Android NDK directory")
    parser.add_argument("--jdk", type=Path, help="Java SDK directory")
    parser.add_argument("-p", "--property", action="append", default=[], metavar="KEY=VALUE",
                        help="Repeat for individual MSBuild properties: " + ", ".join(PROPERTIES.values()))
    parser.add_argument("--no-restore", action="store_true", help="Reuse a matching restored application copy")
    parser.add_argument("--windaot", type=Path, help="Path to the WindAOT executable or windaot.dll")
    parser.add_argument("--runtime-pack", type=Path, help="Version directory of the target CoreCLR pack for WindAOT")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--android-project", type=Path, help="Export a fresh Gradle project after capture")
    mode.add_argument("--check", action="store_true", help="Run WindAOT analysis after capture")
    parser.add_argument("output", type=Path, help="Fresh SDK capture directory outside the application")
    args = parser.parse_args(argv)
    if len(args.rid) != 1:
        parser.error("Choose exactly one --rid per capture")
    args.rid = args.rid[0]
    return args


def fresh(path, *other):
    require(not os.path.lexists(path), f"Output path already exists: {path}")
    result = path.resolve()
    require(not result.exists(), f"Output path already exists: {result}")
    for p in other:
        require(not result.is_relative_to(p) and not p.is_relative_to(result),
                f"Keep the application, capture and export directories separate: {path}")
    return result


def property_arg(key, value):
    # MSBuild splits property lists even when subprocess receives one argv item.
    require(str(value).strip() and not re.search(r'[,;"\r\n\x00]', str(value)),
            f"Expected one MSBuild value for {key}")
    return f"-p:{key}={value}"


def plan(args):
    project = args.project_copy.resolve(strict=True)
    require(project.is_file() and project.suffix == ".csproj", "Expected an isolated application .csproj")
    output = fresh(args.output, project.parent)
    require(bool(args.windaot) == bool(args.android_project or args.check),
            "Use --windaot together with --android-project or --check")
    require(not args.runtime_pack or args.windaot, "--runtime-pack requires --windaot")
    framework = "net11.0-android" if args.framework is None else args.framework
    require(re.fullmatch(r"net11\.0-android(?:[0-9]+(?:\.[0-9]+)?)?", framework),
            "Expected a .NET 11 Android target framework")
    obj = args.obj or project.parent / "obj" / "Release" / framework / args.rid
    obj = obj.resolve()
    require(not output.is_relative_to(obj) and not obj.is_relative_to(output),
            "Keep the intermediate and capture directories separate")
    options = [
        "dotnet", "msbuild", str(project), "-m:1", "-nr:false", "-nologo",
        "-p:Configuration=Release", "-p:BuildInParallel=false", "-p:PublishAot=true",
        f"-p:RuntimeIdentifier={args.rid}", f"-p:RuntimeIdentifiers={args.rid}",
        "-p:AndroidPackageFormats=apk", "-p:StripSymbols=false",
        "-p:AndroidEnableSdkDownload=false", "-p:AcceptAndroidSdkLicenses=false",
        property_arg("CustomAfterMicrosoftCommonTargets", TOOLS / "Capture.targets"),
        "-p:_AndroidRunNativeCompileDependsOn=WriteIlcRspFileForCompilation",
        "-p:_ComputeFilesToPublishDependsOn=ComputeResolvedFilesToPublishList",
        "-p:_AndroidTrimmableTypemapTrimJavaCode=false",
    ]
    if args.framework:
        options.append(property_arg("TargetFramework", framework))
    for key, directory in (("AndroidSdkDirectory", args.sdk), ("AndroidNdkDirectory", args.ndk),
                           ("JavaSdkDirectory", args.jdk)):
        if directory:
            require(directory.is_dir(), f"Missing {key}: {directory}")
            options.append(property_arg(key, directory.resolve()))
    seen = set()
    for text in args.property:
        name, _, value = text.partition("=")
        key = PROPERTIES.get(name.casefold())
        require(key and key not in seen, f"Unsupported or repeated MSBuild property: {name}")
        seen.add(key)
        options.append(property_arg(key, value))

    steps = []
    if not args.no_restore:
        steps.append(("Restore", options + ["-t:Restore"]))
    steps.append(("SDK input generation", options + ["-t:WindAOTCaptureAndroid"]))
    steps.append(("Input verification", [
        sys.executable, "-B", str(TOOLS / "capture.py"), "--abi", RIDS[args.rid], "--project", str(project),
        "--obj", str(obj), str(output),
    ]))
    if args.windaot:
        tool = args.windaot.resolve(strict=True)
        require(tool.is_file() and tool.suffix.lower() not in (".cmd", ".bat"), "Expected a WindAOT executable or DLL")
        command = ["dotnet", str(tool)] if tool.suffix.lower() == ".dll" else [str(tool)]
        command.extend(["--android-sdk", str(output)])
        if args.runtime_pack:
            pack = args.runtime_pack.resolve(strict=True)
            require(pack.is_dir(), "--runtime-pack requires a directory")
            command.extend(["--runtime-pack", str(pack)])
        if args.android_project:
            export = fresh(args.android_project, project.parent, output, obj)
            command.extend(["--android-project", str(export)])
        else:
            command.append("--check")
        steps.append(("WindAOT", command))
    return project.parent, steps


def main(argv=None):
    args = arguments(argv)
    stage = "Configuration"
    try:
        cwd, steps = plan(args)
        for stage, command in steps:
            print(f"== {stage} ({args.rid}) ==", flush=True)
            result = subprocess.run(command, cwd=cwd)
            if result.returncode:
                print(f"{stage} failed with exit code {result.returncode}", file=sys.stderr)
                return result.returncode
    except (OSError, ValueError) as error:
        print(f"{stage} failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
