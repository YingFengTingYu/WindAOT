#!/usr/bin/env python3
"""Build pinned applications from local, trusted dotnet/runtime and dotnet/macios repos."""
import argparse
import os
from pathlib import Path
import plistlib
import subprocess
import tempfile

from check import ROOT, call, require_booted, simulator

RUNTIME = "deae2e32bf0e018e09d64597b7c59b62b73bb3ce"
MACIOS = "34b3b25d471c22f2a62c36ec0971b021d0a0e000"
RESOURCES = "AppWithOnDemandResources"
MOBILE = "MobileSmokeTest"


def extract(repo, revision, destination, paths):
    """Read only pinned files. Leave both checkouts and their build trees untouched."""
    for path in paths:
        output = destination / path
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_bytes(subprocess.check_output(
            ["git", "-C", repo, "cat-file", "blob", revision + ":" + path]))


def mobile(repo, work):
    tests = work / "src/tests"
    base = "src/tests/nativeaot/MobileSmokeTest/MobileSmokeTest"
    extract(repo, RUNTIME, work, ["src/tests/MergedTestRunner.targets", base + ".csproj", base + ".cs"])
    # Provide the test harness's outer properties without building the runtime tree.
    (tests / "Directory.Build.props").write_text("""<Project>
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <TestSourceDir>$(MSBuildThisFileDirectory)</TestSourceDir>
    <TargetsAppleMobile>true</TargetsAppleMobile>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  </PropertyGroup>
</Project>
""")
    managed = work / "managed"
    call("dotnet", "build", work / (base + ".csproj"), "-c", "Release", "-m:1", "--artifacts-path", managed)
    return [managed / "bin/MobileSmokeTest/release/MobileSmokeTest.dll", "--apple-entry", "managed"]


def resources(repo, work, env):
    app = "tests/dotnet/AppWithOnDemandResources/"
    project = app + "iOS/AppWithOnDemandResources.csproj"
    extract(repo, MACIOS, work, [
        project, app + "shared.csproj", app + "Main.cs", app + "AppDelegate.cs",
        app + "SceneDelegate.cs", app + "SoundBank.bin", "tests/common/shared-dotnet.csproj",
        "tests/common/SupportedOSPlatformVersions.targets", "tests/common/GlobalUsings.cs",
        "tests/common/test-variations.csproj", "tests/common/shared-dotnet.plist",
        "tests/ComputeRegistrarConstant.targets", "src/rsp/dotnet/ios-defines-dotnet.rsp"])
    env.update(ExcludeNUnitLiteReference="true", ExcludeTouchUnitReference="true",
               RootTestsDirectory=str(work / "tests"), EnableOnDemandResources="true")
    return ["--apple-sdk-project", work / project, "--apple-tfm", "net11.0-ios"]


def check(args, work):
    if args.simulator:
        require_booted(args.simulator)
    env = os.environ.copy()
    env["DOTNET_PROCESSOR_COUNT"] = "2"
    inputs = mobile(args.source, work) if args.app == MOBILE else resources(args.source, work, env)
    tool = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    project = work / "export"
    build = project / "build"
    command = [*tool, *inputs, "--platform", "ios", "--abi", "simulator", "--target", args.arch,
               "--jobs", "2", "-o", project]
    if args.pack:
        command.extend(["--runtime-pack", args.pack])
    print("+", *command, flush=True)
    subprocess.run(command, check=True, env=env)
    call("cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
    call("cmake", "--build", build, "--target", "app", "--parallel", "2")
    bundle = build / "bin" / (args.app + ".app")
    call("codesign", "--verify", "--strict", bundle)
    manifest = plistlib.loads((bundle / "Info.plist").read_bytes())
    if args.app == MOBILE:
        if args.simulator:
            process = subprocess.run(["xcrun", "simctl", "spawn", args.simulator,
                                      bundle / manifest["CFBundleExecutable"]], timeout=30)
            if process.returncode != 100:
                raise RuntimeError(f"MobileSmokeTest returned {process.returncode}, expected 100.")
            print("MobileSmokeTest returned 100")
        return

    source = work / "tests/dotnet/AppWithOnDemandResources/SoundBank.bin"
    assets = list((bundle / "OnDemandResources").glob("*.assetpack/SoundBank.bin"))
    if len(assets) != 1 or assets[0].read_bytes() != source.read_bytes() or (bundle / "SoundBank.bin").exists():
        raise RuntimeError("The on-demand resource was not placed in its asset pack.")
    for name in ("OnDemandResources.plist", "AssetPackManifest.plist"):
        plistlib.loads((bundle / name).read_bytes())
    if args.simulator:
        simulator(args.simulator, bundle, manifest["CFBundleIdentifier"], work / "launch.log",
                  "Accessing the on-demand resources completed. Error: none Success: True")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", choices=[MOBILE, RESOURCES])
    parser.add_argument("--source", type=Path, required=True, help="Local git repo with the pinned commit.")
    parser.add_argument("--tool", type=Path, default=ROOT / "src/WindAOT/bin/Release/net11.0/windaot.dll")
    parser.add_argument("--pack", type=Path)
    parser.add_argument("--arch", choices=["arm64", "x64"], default="arm64")
    parser.add_argument("--simulator", metavar="UDID", help="Run on this already booted simulator.")
    with tempfile.TemporaryDirectory(prefix="WindAOT-Upstream-") as temp:
        check(parser.parse_args(), Path(temp).resolve())
