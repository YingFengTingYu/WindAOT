#!/usr/bin/env python3
"""Build pinned applications from local, trusted dotnet/runtime and dotnet/macios repos."""
import argparse
import os
from pathlib import Path
import plistlib
import subprocess
import tempfile

from check import JOBS, ROOT, call, require_booted, simulator

RUNTIME = "deae2e32bf0e018e09d64597b7c59b62b73bb3ce"
MACIOS = "34b3b25d471c22f2a62c36ec0971b021d0a0e000"
RESOURCES = "AppWithOnDemandResources"
DESKTOP = "AppWithResources"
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


def resources(repo, work, env, name):
    mac = name == DESKTOP
    platform = "macOS" if mac else "iOS"
    app = f"tests/dotnet/{name}/"
    project = app + f"{platform}/{name}.csproj"
    files = subprocess.check_output(["git", "-C", repo, "ls-tree", "-r", "--name-only", MACIOS, app],
                                    text=True).splitlines()
    inputs = [f for f in files if f[len(app):].split("/")[0] not in
              {"macOS", "iOS", "MacCatalyst", "tvOS", "watchOS"} - {platform}]
    extract(repo, MACIOS, work, [*inputs, "tests/common/shared-dotnet.csproj",
        "tests/common/SupportedOSPlatformVersions.targets", "tests/common/GlobalUsings.cs",
        "tests/common/test-variations.csproj", "tests/common/shared-dotnet.plist",
        "tests/ComputeRegistrarConstant.targets", f"src/rsp/dotnet/{platform.lower()}-defines-dotnet.rsp"])
    env.update(ExcludeNUnitLiteReference="true", ExcludeTouchUnitReference="true",
               RootTestsDirectory=str(work / "tests"))
    if not mac:
        env["EnableOnDemandResources"] = "true"
    return ["--apple-sdk-project", work / project, "--apple-tfm", f"net11.0-{platform.lower()}"]


def check_desktop(args, project, bundle):
    content = bundle / "Contents"
    manifest = plistlib.loads((content / "Info.plist").read_bytes())
    resources = content / "Resources"
    for name in ("Assets.car", "Main.storyboardc", "SqueezeNet.mlmodelc", "Archer_Attack.atlasc",
                 "art.scnassets", "B.otf", args.arch + ".txt"):
        if not (resources / name).exists():
            raise RuntimeError("Missing " + name)
    for source in (project / "runfiles").rglob("*"):
        dest = resources / source.relative_to(project / "runfiles")
        if source.is_file() and dest.read_bytes() != source.read_bytes():
            raise RuntimeError(f"Resource changed after SDK capture: {dest}")
    if args.run:
        marker = "Resources loaded 你好"
        binary = content / "MacOS" / manifest["CFBundleExecutable"]
        output = subprocess.check_output([binary], env=dict(os.environ, MAGIC_WORD=marker), timeout=30, text=True)
        if marker not in output.splitlines():
            raise RuntimeError("The original application did not echo MAGIC_WORD.")
        print(marker)


def check(args, work):
    if args.simulator:
        require_booted(args.simulator)
    env = os.environ.copy()
    env.setdefault("DOTNET_PROCESSOR_COUNT", JOBS)
    mac = args.app == DESKTOP
    inputs = mobile(args.source, work) if args.app == MOBILE else resources(args.source, work, env, args.app)
    tool = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    project = work / "export"
    build = project / ("xcode" if args.xcode else "build")
    target = ["--platform", "macos"] if mac else ["--platform", "ios", "--abi", "simulator"]
    command = [*tool, *inputs, *target, "--target", args.arch,
               "--jobs", JOBS, "--xcode-project" if args.xcode else "-o", project]
    if args.pack:
        command.extend(["--runtime-pack", args.pack])
    print("+", *command, flush=True)
    subprocess.run(command, check=True, env=env)
    if args.xcode:
        destination = "macOS" if mac else "iOS Simulator"
        call("xcodebuild", "-project", build / "WindApplication.xcodeproj", "-scheme", "program",
             "-derivedDataPath", work / "derived", "-jobs", JOBS, "-configuration", "Release",
             "-destination", "generic/platform=" + destination, "build")
    else:
        call("cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
        call("cmake", "--build", build, "--target", "app", "--parallel", JOBS)
    bundle = build / ("bin/Release" if args.xcode else "bin") / (args.app + ".app")
    call("codesign", "--verify", "--strict", bundle)
    if mac:
        return check_desktop(args, project, bundle)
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
    parser.add_argument("app", choices=[MOBILE, RESOURCES, DESKTOP])
    parser.add_argument("--source", type=Path, required=True, help="Local git repo with the pinned commit.")
    parser.add_argument("--tool", type=Path, default=ROOT / "src/WindAOT/bin/Release/net11.0/windaot.dll")
    parser.add_argument("--pack", type=Path)
    parser.add_argument("--arch", choices=["arm64", "x64"], default="arm64")
    parser.add_argument("--xcode", action="store_true", help="Export and build the Xcode project.")
    parser.add_argument("--run", action="store_true", help="Run the macOS app.")
    parser.add_argument("--simulator", metavar="UDID", help="Run on this already booted simulator.")
    args = parser.parse_args()
    if args.run and args.app != DESKTOP or args.simulator and args.app == DESKTOP:
        parser.error("Use --run for macOS or --simulator UDID for iOS.")
    with tempfile.TemporaryDirectory(prefix="WindAOT-Upstream-") as temp:
        check(args, Path(temp).resolve())
