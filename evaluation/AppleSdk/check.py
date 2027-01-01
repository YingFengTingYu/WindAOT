#!/usr/bin/env python3
"""Build real macios projects. Only --simulator auto boots a temporary device."""
import argparse
from contextlib import nullcontext
import json
import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import time
import zipfile

HERE = Path(__file__).resolve().parent
JOBS = os.environ.get("CMAKE_BUILD_PARALLEL_LEVEL") or "2"
ROOT = HERE.parents[1]
MARKER = "Palette selected Tide"


def destination(args, platform):
    if args.simulator != "auto":
        return nullcontext(args.simulator)
    # Share the single-device guard, runtime selection and teardown with
    # the portable probe. Boot only after the app has passed inspection.
    sys.path.insert(0, str(HERE.parent / "Apple"))
    from run_app import simulator as temporary_simulator
    return temporary_simulator(8 if platform == "tvos" else 7, args.arch, None, None)


def call(*args):
    print("+", *args, flush=True)
    subprocess.run(args, check=True)


def launch(command, logfile, stop=None, marker=MARKER, env=None):
    # UIKit/AppKit continue running after the UI callback. When stdout goes
    # to a file, observe that line without waiting for application exit.
    if stop is None:
        env = dict(os.environ if env is None else env, NSUnbufferedIO="YES")
    with logfile.open("wb") as log:
        child = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT, env=env)
        try:
            deadline = time.monotonic() + 30
            while child.poll() is None and time.monotonic() < deadline:
                if marker in logfile.read_text(errors="replace"):
                    print(marker, flush=True)
                    return
                time.sleep(0.2)
            raise RuntimeError("Native UI callback failed.\n" + logfile.read_text(errors="replace"))
        finally:
            if stop:
                subprocess.run(stop, check=False)
            elif child.poll() is None:
                child.terminate()
            try:
                child.wait(timeout=5)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()


def require_booted(udid, family="iOS"):
    command = ["xcrun", "simctl"]
    devices = json.loads(subprocess.check_output([*command, "list", "devices", "booted", "--json"]))["devices"]
    active = [(runtime, d["udid"]) for runtime, group in devices.items() for d in group if d["state"] == "Booted"]
    if len(active) != 1 or active[0][1] != udid or f".{family}-" not in active[0][0]:
        raise RuntimeError(f"Select the UDID of the only booted {family} simulator.")


def simulator(udid, bundle, identifier, log, marker=MARKER, env=None, family="iOS"):
    command = ["xcrun", "simctl"]
    require_booted(udid, family)
    present = subprocess.run([*command, "get_app_container", udid, identifier],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if present.returncode == 0:
        raise RuntimeError("Refusing to replace an existing application with bundle ID " + identifier)
    call(*command, "install", udid, bundle)
    try:
        launch([*command, "launch", "--console-pty", udid, identifier], log,
               [*command, "terminate", udid, identifier], marker, env)
    finally:
        call(*command, "uninstall", udid, identifier)


def run_tracker(image, udid=None):
    if udid:
        require_booted(udid)
    command = ["xcrun", "simctl", "spawn", udid, image] if udid else [image]
    variable = ("SIMCTL_CHILD_" if udid else "") + "DN2CPP_GC_INCREMENTAL"
    for incremental in ("0", "1"):
        subprocess.run(command, check=True, timeout=30, env={**os.environ, variable: incremental})


def check(args, work):
    tracker = args.target.startswith("tracker")
    sim = args.target.endswith("simulator")
    if args.target.startswith("tvos"):
        platform, name = "tvos", "AppleUI"
    elif args.target == "maccatalyst":
        platform, name = "maccatalyst", "AppleUI"
    elif args.target in ("macos", "tracker"):
        platform, name = "macos", "Desk"
    else:
        platform, name = "ios", "Mobile"
    mac = platform in ("macos", "maccatalyst")
    project = work / ("Tracker" if tracker else name)
    entry = HERE / name / (name + ".csproj")
    tfm = "net11.0-" + platform
    rid = ("osx" if platform == "macos" else platform + ("simulator" if sim else "")) + "-" + args.arch
    tool = ["dotnet", args.tool] if args.tool.suffix == ".dll" else [args.tool]
    options = ["--platform", platform, "--target", args.arch, "--jobs", JOBS,
               "--xcode-project" if args.xcode else "-o", project]
    if tracker:
        managed = work / "managed"
        call("dotnet", "build", HERE / "Tracker/Tracker.csproj", "-m:1", "--artifacts-path", managed, "-c", "Release")
        options = [managed / "bin/Tracker/release/Tracker.dll", "--apple-native", HERE / "Tracker/tracker.cpp", *options]
        options.extend(["--apple-entry", "managed"])
    else:
        options.extend(["--apple-sdk-project", entry, "--apple-tfm", tfm])
    if not mac:
        options.extend(["--abi", "simulator" if sim else "device"])
    if args.pack:
        options.extend(["--runtime-pack", args.pack])
    if args.sdk:
        options.extend(["--apple-sdk", args.sdk])
    if args.msbuild:
        # Let the shipped targets infer the platform and ABI from the
        # project's actual TargetFramework and RuntimeIdentifier.
        settings = {
            "Configuration": "Release", "ArtifactsPath": work / "msbuild",
            "CustomAfterMicrosoftCommonTargets": args.tool.resolve().with_name("WindAOT.targets"),
            "TargetFramework": tfm, "RuntimeIdentifier": rid, "WindAOTAppleSdk": args.sdk,
            "WindAOTXcodeProject" if args.xcode else "WindAOTOutput": project,
            "WindAOTRuntimePack": args.pack.resolve() if args.pack else None,
        }
        call("dotnet", "msbuild", entry, "-m:1", "-nr:false", "-t:WindAOT",
             *[f"-p:{k}={v}" for k, v in settings.items() if v is not None])
    else:
        call(*tool, *options)
    target = json.loads((project / "windaot.json").read_text())
    if target["targetProfile"]["runtimeIdentifier"] != rid or target["apple"]["entry"] != ("managed" if tracker else "sdk"):
        raise RuntimeError("Unexpected SDK host or ABI.")
    if args.sdk and target["targetProfile"]["sdkVersion"] != args.sdk:
        raise RuntimeError("The selected SDK was not propagated to the export.")
    if any(project.rglob("*.dll")):
        raise RuntimeError("Managed intermediate leaked into native export.")
    build = project / ("xcode" if args.xcode else "build")
    if not args.xcode:
        call("cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release")
    call("cmake", "--build", build, "--config", "Release", "--target",
         "app" if mac or sim else "ipa", "--parallel", JOBS)
    product = build / "bin" / ("Release" if args.xcode else "")
    if tracker:
        image = product / "Tracker" if mac else product / "Tracker.app/Tracker"
        if mac or sim:
            call("codesign", "--verify", "--strict", image if mac else image.parent)
        else:
            with zipfile.ZipFile(build / "ipa/Release/Tracker.ipa") as archive:
                if archive.read("Payload/Tracker.app/Tracker") != image.read_bytes():
                    raise RuntimeError("Tracker IPA does not contain the linked device image.")
        if args.run or args.simulator:
            with destination(args, platform) as udid:
                run_tracker(image, udid)
        return
    bundle = product / (name + ".app")
    contents = bundle / "Contents" if mac else bundle
    manifest = plistlib.loads((contents / "Info.plist").read_bytes())
    resource = contents / ("Resources" if mac else "") / "Palette.txt"
    if resource.read_bytes() != (HERE / "Palette.txt").read_bytes():
        raise RuntimeError("The SDK resource changed.")
    if mac or sim:
        call("codesign", "--verify", "--strict", bundle)
    else:
        with zipfile.ZipFile(build / f"ipa/Release/{name}.ipa") as archive:
            archive.getinfo(f"Payload/{name}.app/{name}")
            archive.getinfo(f"Payload/{name}.app/Palette.txt")
            if archive.testzip() is not None:
                raise RuntimeError("Damaged IPA archive.")
        print("Unsigned IPA verified. No device installation requested.")
    if args.run:
        launch([contents / "MacOS" / manifest["CFBundleExecutable"]], work / "launch.log")
    elif args.simulator:
        with destination(args, platform) as udid:
            simulator(udid, bundle, manifest["CFBundleIdentifier"], work / "launch.log",
                      family="tvOS" if platform == "tvos" else "iOS")
    if name == "AppleUI" and (args.run or args.simulator):
        expected = f"Apple SDK target {tfm}/{rid} runtime {rid}"
        if expected not in (work / "launch.log").read_text(errors="replace"):
            raise RuntimeError(f"The SDK project and running process must agree on the target: {expected}")
        print(expected)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", choices=["macos", "simulator", "device", "maccatalyst", "tvos-simulator",
                                           "tvos-device", "tracker", "tracker-simulator", "tracker-device"])
    parser.add_argument("--tool", type=Path, default=ROOT / "src/WindAOT/bin/Release/net11.0/windaot.dll")
    parser.add_argument("--pack", type=Path)
    parser.add_argument("--arch", choices=["arm64", "x64"], default="arm64")
    parser.add_argument("--sdk", help="Version of the selected Apple SDK, macOS for Mac Catalyst.")
    parser.add_argument("--msbuild", action="store_true", help="Use the project's WindAOT MSBuild target.")
    parser.add_argument("--xcode", action="store_true", help="Use --xcode-project and xcodebuild.")
    parser.add_argument("--run", action="store_true", help="Launch an app that runs on this Mac.")
    parser.add_argument("--simulator", metavar="UDID|auto",
                        help="Use the only booted simulator, or 'auto' to boot and remove one temporary device.")
    args = parser.parse_args()
    if args.msbuild and args.target.startswith("tracker"):
        parser.error("--msbuild exercises a platform TFM. Tracker uses portable net11.0.")
    if args.target.endswith("device") and args.arch != "arm64":
        parser.error("The iOS and tvOS device ABI is arm64.")
    if (args.run and args.target not in ("macos", "maccatalyst", "tracker")) or (args.simulator and not args.target.endswith("simulator")):
        parser.error("Use --run for macOS or Mac Catalyst targets or --simulator UDID for simulator targets.")
    with tempfile.TemporaryDirectory(prefix="WindAOT-SDK-") as temp:
        check(args, Path(temp).resolve())


if __name__ == "__main__":
    main()
