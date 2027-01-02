#!/usr/bin/env python3
"""Exercise Apple exports. Only --libraries-only --simulator auto boots a temporary simulator."""
import argparse
from contextlib import nullcontext
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import subprocess
import tempfile
import time
import uuid
import zipfile

HERE = Path(__file__).resolve().parent
JOBS = os.environ.get("CMAKE_BUILD_PARALLEL_LEVEL") or "2"
PLATFORMS = {
    "osx": ("macosx", "MACOS", 1, "14.0", "macOS"),
    "ios": ("iphoneos", "IOS", 2, "15.0", "iOS"),
    "iossimulator": ("iphonesimulator", "IOSSIMULATOR", 7, "15.0", "iOS Simulator"),
    "maccatalyst": ("macosx", "MACCATALYST", 6, "17.0", "macOS,variant=Mac Catalyst"),
    "tvos": ("appletvos", "TVOS", 3, "15.0", "tvOS"),
    "tvossimulator": ("appletvsimulator", "TVOSSIMULATOR", 8, "15.0", "tvOS Simulator"),
    "visionos": ("xros", "VISIONOS", 11, "1.0", "visionOS"),
    "visionossimulator": ("xrsimulator", "VISIONOSSIMULATOR", 12, "1.0", "visionOS Simulator"),
    "watchos": ("watchos", "WATCHOS", 4, "9.0", "watchOS"),
    "watchossimulator": ("watchsimulator", "WATCHOSSIMULATOR", 9, "9.0", "watchOS Simulator"),
}
RIDS = ("osx-arm64", "osx-x64", "ios-arm64", "iossimulator-arm64", "iossimulator-x64")
LIBRARY_RIDS = ("maccatalyst-arm64", "maccatalyst-x64", "tvos-arm64", "tvossimulator-arm64",
                "tvossimulator-x64", "visionos-arm64", "visionossimulator-arm64", "watchos-arm64_32",
                "watchos-arm64", "watchossimulator-arm64", "watchossimulator-x64")
ARGUMENTS = ["two words", "雪"]
LIBRARY = "AppleLibrary"


def require(value, message):
    if not value:
        raise RuntimeError(message)


def run(*args, expect_error=None, timeout=1200):
    command = list(map(str, args))
    print("+", *command, flush=True)
    result = subprocess.run(command, capture_output=True, text=True, timeout=timeout)
    if expect_error is not None:
        require(result.returncode != 0 and expect_error in result.stdout + result.stderr,
                f"Expected rejection containing {expect_error!r}.\n{result.stdout[-2000:]}\n{result.stderr[-2000:]}")
    elif result.returncode:
        raise RuntimeError(f"{command[0]} exited with {result.returncode}.\n"
                           f"{result.stdout[-4000:]}\n{result.stderr[-4000:]}")
    return result


def version(text):
    return tuple(map(int, (text + ".0.0").split(".")[:3]))


def simulator(udid):
    devices = json.loads(run("xcrun", "simctl", "list", "devices", "booted", "-j").stdout)["devices"]
    booted = [(runtime, d["udid"]) for runtime, rows in devices.items() for d in rows if d["state"] == "Booted"]
    require(len(booted) == 1 and booted[0][1] == udid and ".iOS-" in booted[0][0],
            "Supply the UDID of the only booted iOS simulator.")


def check_streams(stdout, stderr):
    require("PASS Apple bundle" in stdout and "Apple stderr" in stderr and "Apple stderr" not in stdout
            and "PASS Apple bundle" not in stderr, f"Console check failed.\nstdout={stdout}\nstderr={stderr}")


def launch(bundle, identifier, udid, root):
    simulator(udid)
    stdout, stderr = root / "stdout", root / "stderr"
    cmd = ("xcrun", "simctl")
    run(*cmd, "install", udid, bundle)
    try:
        run(*cmd, "launch", f"--stdout={stdout}", f"--stderr={stderr}", udid, identifier, *ARGUMENTS)
        deadline = time.monotonic() + 45
        while time.monotonic() < deadline:
            if (stderr.exists() and "Main returned 0" in stderr.read_text(errors="replace")
                    and stdout.exists() and "PASS Apple bundle" in stdout.read_text(errors="replace")):
                check_streams(stdout.read_text(), stderr.read_text())
                return
            time.sleep(0.2)
        raise RuntimeError("The simulator did not report a successful managed return.\n" +
                           "\n".join(f"{f.name}: {f.read_text(errors='replace')[-2000:]}"
                                     for f in (stdout, stderr) if f.exists()))
    finally:
        # A unique app id is generated for each invocation.
        run(*cmd, "uninstall", udid, identifier)


class Slice:
    def __init__(self, options, root):
        self.options = options
        self.root = root
        self.os, cpu = options.rid.split("-")
        self.arch = "x86_64" if cpu == "x64" else cpu
        sdk, self.platform, self.mach, minimum, self.destination = PLATFORMS[self.os]
        if options.rid == "watchos-arm64":
            minimum = "26.0"
        self.minimum = options.min_os or minimum
        self.sdk = sdk + (options.sdk or "")
        self.sdk_version = run("xcrun", "--sdk", self.sdk, "--show-sdk-version").stdout.strip()
        if options.sdk:
            require(version(self.sdk_version) == version(options.sdk), "SDK version mismatch")
        self.image_sdk = self.sdk_version
        if self.os == "maccatalyst":
            root_sdk = Path(run("xcrun", "--sdk", self.sdk, "--show-sdk-path").stdout.strip())
            settings = json.loads((root_sdk / "SDKSettings.json").read_bytes())
            self.image_sdk = settings["VersionMap"]["macOS_iOSMac"][self.sdk_version]
        self.xcode = options.xcode
        self.pack = (options.pack or options.external).resolve(strict=True)
        self.tool = options.tool.resolve(strict=True)
        self.report = {"rid": options.rid, "arch": self.arch, "sdk": self.sdk,
                       "version": self.sdk_version, "minimum": self.minimum,
                       "generator": "Xcode" if self.xcode else "Ninja", "products": {}}

    def check(self, project):
        info = json.loads((project / "windaot.json").read_text())
        profile, pack = info["targetProfile"], info["runtimePack"]
        require(pack["rid"] == self.options.rid == profile["runtimeIdentifier"] and
                profile["nativeArchitecture"] == self.arch and profile["machPlatform"] == self.mach and
                profile["sdk"] == self.sdk and version(profile["minOS"]) == version(self.minimum),
                f"Wrong export contract: {profile}")
        self.report.update(compiler=info["version"], bcl=pack["origin"], abi=profile["abi"])
        if self.xcode:
            require((project / "xcode/WindApplication.xcodeproj/project.pbxproj").is_file(), "Missing .xcodeproj")
        return project / ("xcode" if self.xcode else "build")

    def image(self, binary):
        require(run("xcrun", "lipo", "-archs", binary).stdout.strip() == self.arch, "Wrong slice")
        output = run("xcrun", "vtool", "-show-build", binary).stdout
        require(re.search(r"\bplatform\s+" + self.platform + r"\b", output)
                and version(re.search(r"\bminos\s+([\d.]+)", output)[1]) == version(self.minimum)
                and version(re.search(r"\bsdk\s+([\d.]+)", output)[1]) == version(self.image_sdk), output)

    def build(self, project, configure=True, target="app"):
        build = self.check(project)
        if self.xcode:
            mode = (["-scheme", "program", "-derivedDataPath", build / "DerivedData"]
                    if target == "app" else ["-target", target])
            result = run("xcodebuild", "-project", build / "WindApplication.xcodeproj", *mode, "-jobs", JOBS,
                         "-configuration", "Release", "-destination", "generic/platform=" + self.destination, "build")
            require("User supplied UIDeviceFamily" not in result.stdout + result.stderr,
                    "Xcode should own the device family setting")
            return build / "bin/Release"
        if configure:
            options = ["-DDN2CPP_HAS_APPLE_THREAD_LOCAL=OFF"] if self.options.pthread_tls else []
            run("cmake", "-S", project, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", *options)
            if options:
                require("-DDN2CPP_PTHREAD_TLS" in (build / "build.ninja").read_text(),
                        "Missing pthread thread storage fallback")
                self.report["threadStorage"] = "pthread"
        run("cmake", "--build", build, "--target", target, "--parallel", JOBS)
        return build / "bin"

    def conflict_checks(self, project):
        wrong_sdk = "iphonesimulator" if self.os == "ios" else "iphoneos"
        other_cpu = "x86_64" if self.arch == "arm64" else "arm64"
        for setting, value in (("CMAKE_OSX_ARCHITECTURES", other_cpu),
                               ("CMAKE_OSX_SYSROOT", wrong_sdk),
                               ("CMAKE_OSX_DEPLOYMENT_TARGET", str(version(self.minimum)[0] + 1) + ".0")):
            run("cmake", "-S", project, "-B", self.root / setting, "-G", "Ninja",
                f"-D{setting}={value}", expect_error=setting)
        self.report["conflictChecks"] = True

    def bundle(self):
        project = self.root / "Bundle Project"
        identifier = "org.windaot.bundle." + uuid.uuid4().hex
        flags = {
            "Configuration": "Release", "NuGetAudit": "false", "ArtifactsPath": self.root / "msbuild",
            "CustomAfterMicrosoftCommonTargets": self.tool.with_name("WindAOT.targets"),
            "WindAOTPlatform": self.os, "WindAOTAbi": self.options.rid, "WindAOTMinOS": self.minimum,
            "WindAOTApplicationId": identifier,
            "WindAOTXcodeProject" if self.xcode else "WindAOTOutput": project,
            "WindAOTRuntimePack" if self.options.pack else "WindAOTExternalRuntimePack": self.pack,
        }
        if self.options.sdk:
            flags["WindAOTAppleSdk"] = self.options.sdk
        run("dotnet", "msbuild", HERE / "Bundle/Bundle.csproj", "-restore", "-m:1", "-nr:false",
            "-t:WindAOT", *[f"-p:{key}={value}" for key, value in flags.items()])
        output = self.build(project)
        self.conflict_checks(project)
        bundle = output / "Bundle.app"
        mac = self.os == "osx"
        device = self.os == "ios"
        content = bundle / "Contents" if mac else bundle
        image = content / ("MacOS/Bundle" if mac else "Bundle")
        resources = content / "Resources" if mac else content
        asset = "Assets/Read Me.txt"
        metadata = plistlib.loads((content / "Info.plist").read_bytes())
        require(metadata["CFBundleIdentifier"] == identifier and metadata["CFBundleExecutable"] == "Bundle"
                and metadata["WindParameters"] == {"String": "Wind @HOME@ ${HOME} & 雪", "Flag": True},
                "Application metadata was not preserved")
        if not mac:
            require("UIDeviceFamily" not in plistlib.loads((project / "apple/Info.plist").read_bytes()),
                    "Device family must come from the validated target")
            require(metadata["UIDeviceFamily"] == [1], "iPhone-only device family was changed")
        key = "LSMinimumSystemVersion" if mac else "MinimumOSVersion"
        require(version(metadata[key]) == version(self.minimum), "Deployment mismatch in Info.plist")
        self.image(image)
        require((resources / asset).read_bytes() == (HERE / "Bundle" / asset).read_bytes(), "Missing resource")
        result = self.report["products"]["app"] = {"linked": True, "ran": False}
        plist = project / "apple/Info.plist"
        original_plist = plist.read_bytes()
        plist.write_bytes(original_plist.replace(b"WindParameters", b"WindUpdated"))
        self.build(project, configure=False)
        updated = plistlib.loads((content / "Info.plist").read_bytes())
        require(updated.get("WindUpdated") == metadata["WindParameters"] and "WindParameters" not in updated,
                "The active build still uses a stale Info.plist")
        if not mac:
            require(updated["UIDeviceFamily"] == [1], "Plist-only rebuild lost the device family")
        if not device:
            run("codesign", "--verify", "--strict", bundle)
        # Restore the key that the native bundle reader uses at launch.
        plist.write_bytes(original_plist)
        self.build(project, configure=False)
        restored = plistlib.loads((content / "Info.plist").read_bytes())
        require(restored.get("WindParameters") == metadata["WindParameters"] and "WindUpdated" not in restored,
                "The active build failed to restore the original Info.plist")
        # Resource deletion alone must invalidate the signed bundle. A stale
        # file would otherwise also ship in an unsigned device IPA.
        extra = "Assets/文 件.txt"
        source = project / "runfiles" / extra
        source.write_bytes(b"temporary")
        self.build(project, configure=False)
        require((resources / extra).read_bytes() == b"temporary", "Resource was not added")
        renamed = "Assets/改名.dat"
        source = source.rename(project / "runfiles" / renamed)
        self.build(project, configure=False)
        require(not (resources / extra).exists() and (resources / renamed).read_bytes() == b"temporary",
                "Resource rename left stale contents")
        if not device:
            run("codesign", "--verify", "--strict", bundle)
        source.unlink()
        self.build(project, configure=False)
        require(not (resources / renamed).exists() and image.is_file() and
                (resources / asset).is_file(), "Resource removal changed the wrong files")
        result["resourceRemoval"] = True
        if not device:
            run("codesign", "--verify", "--strict", bundle)
            # Resource-only changes must invalidate the old signature.
            changed = (resources / asset).read_bytes() + b"\n"
            (project / "runfiles" / asset).write_bytes(changed)
            self.build(project, configure=False)
            require((resources / asset).read_bytes() == changed, "Resource was not updated")
            run("codesign", "--verify", "--strict", bundle)
            result["signature"] = "ad-hoc"
        if self.xcode:
            manifest = (resources / "WindResources.sha256").read_text().splitlines()
            line = hashlib.sha256((resources / asset).read_bytes()).hexdigest() + "  " + asset
            require(line in manifest and not any(entry.endswith((extra, renamed)) for entry in manifest),
                    "Stale Xcode resource manifest")
        if device:
            build = self.check(project)
            sentinel = build / "ipa/Release/Payload/keep"
            sentinel.parent.mkdir(parents=True, exist_ok=True)
            sentinel.write_text("unrelated")
            self.build(project, configure=False, target="ipa")
            require(sentinel.read_text() == "unrelated", "IPA staging mutated an unrelated Payload")
            with zipfile.ZipFile(build / "ipa/Release/Bundle.ipa") as ipa:
                require(not ipa.testzip(), "Corrupt IPA")
                require(all("Payload/Bundle.app/" + name not in ipa.namelist() for name in (extra, renamed)),
                        "Deleted resource in IPA")
                for path in (asset, "Info.plist", "Bundle"):
                    require(ipa.read("Payload/Bundle.app/" + path) == (bundle / path).read_bytes(),
                            f"Incorrect IPA payload: {path}")
            result["ipa"] = "unprovisioned"
        elif self.options.simulator:
            launch(bundle, identifier, self.options.simulator, self.root)
            result["ran"] = True
        elif self.options.run:
            process = run(image, *ARGUMENTS)
            check_streams(process.stdout, process.stderr)
            result["ran"] = True

    def libraries(self):
        managed = self.root / "managed"
        run("dotnet", "build", HERE / "Library" / (LIBRARY + ".csproj"), "-o", managed,
            "-c", "Release", "-m:1", "-nr:false", "-p:NuGetAudit=false",
            "--artifacts-path", self.root / "msbuild")
        family = self.os.removesuffix("simulator")
        system = {"osx": "macos", "maccatalyst": "ios", "visionos": "xros"}.get(family, family)
        suffix = "-simulator" if self.os.endswith("simulator") else "-macabi" if family == "maccatalyst" else ""
        slice_flags = ["-target", f"{self.arch}-apple-{system}{self.minimum}{suffix}"]
        clients = []
        native = self.root / "libPlatform.a"
        compile_c = ("xcrun", "--sdk", self.sdk, "clang", *slice_flags, "-c", HERE / "Library/Platform.c",
                     "-o", self.root / "Platform.o")
        run(*compile_c)
        run("xcrun", "libtool", "-static", "-o", native, self.root / "Platform.o")
        for product, extension in (("static", "a"), ("dylib", "dylib")):
            project = self.root / product
            run(self.tool, managed / (LIBRARY + ".dll"), "--platform", self.os, "--abi", self.options.rid,
                "--min-os", self.minimum, "--jobs", JOBS, "--apple-output", product,
                "--apple-native", native, "--direct-pinvoke", "Platform!ApplePlatform",
                "--runtime-pack" if self.options.pack else "--external-runtime-pack", self.pack,
                *(["--apple-sdk", self.options.sdk] if self.options.sdk else []),
                "--xcode-project" if self.xcode else "-o", project)
            library = self.build(project) / ("lib" + LIBRARY + "." + extension)
            require(run("xcrun", "lipo", "-archs", library).stdout.strip() == self.arch,
                    "Wrong library slice")
            flags = [library, "@" + str(library.with_suffix(".rsp"))]
            if product == "static":
                require("-lPlatform" not in library.with_suffix(".rsp").read_text().splitlines(),
                        "Bundled archive leaked into the static client's link requirements")
                # Only a dependent archive changed. The generated objects
                # remain up to date, but the delivered .a must be repacked.
                replacement = project / "apple/native" / native.name
                run(*compile_c, "-DWIND_ARCHIVE_UPDATED")
                run("xcrun", "libtool", "-static", "-o", replacement, self.root / "Platform.o")
                self.build(project, configure=False)
                names = run("xcrun", "nm", "-gUj", library).stdout.splitlines()
                require("_AppleArchiveUpdated" in names, "Static library kept stale native objects")
            else:
                self.image(library)
                names = set(run("xcrun", "nm", "-gUj", library).stdout.splitlines())
                require(names == {"_Visit", "_VisitCount", "_Echo", "_VerifyPlatform", "_VerifyThread"},
                        f"Unexpected exports: {names}")
                flags = ["-DWIND_DYNAMIC"]
            host = self.root / ("host-" + product)
            compiler = ["xcrun", "--sdk", self.sdk, "clang++", "-std=c++11", *slice_flags,
                        f"-DWIND_EXPECT_PLATFORM={self.mach}", HERE / "NativeHost.cpp"]
            run(*compiler, *flags, "-o", host)
            self.image(host)
            if product == "dylib":
                client = self.root / "host-linked"
                rpath = "@executable_path/" + str(library.parent.relative_to(self.root))
                run(*compiler, library, "-Wl,-rpath," + rpath, "-o", client)
                self.image(client)
                require("@rpath/" + library.name in run("xcrun", "otool", "-L", client).stdout,
                        "The dynamic client did not link via @rpath")
            result = self.report["products"][product] = {"linked": True, "ran": False}
            clients.append((result, [[host, library], [client]] if product == "dylib" else [[host]]))
        if not (self.options.simulator or self.options.run):
            return
        if self.options.simulator == "auto":
            from run_app import simulator as temporary_simulator
            device = temporary_simulator(self.mach, self.options.rid.split("-")[1], None, None)
        else:
            device = nullcontext(self.options.simulator)
        with device as udid:
            if udid and self.options.simulator != "auto":
                simulator(udid)
            prefix = ["xcrun", "simctl", "spawn", udid] if udid else []
            for result, commands in clients:
                for cmd in commands:
                    require("PASS Apple native library" in run(*prefix, *cmd, timeout=60).stdout, "Host failed")
                result["ran"] = True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    packs = parser.add_mutually_exclusive_group(required=True)
    packs.add_argument("--pack", type=Path)
    packs.add_argument("--external", type=Path)
    parser.add_argument("--rid", choices=RIDS + LIBRARY_RIDS, required=True)
    parser.add_argument("--xcode", action="store_true")
    parser.add_argument("--pthread-tls", action="store_true", help="Exercise legacy thread storage with Ninja.")
    parser.add_argument("--min-os")
    parser.add_argument("--sdk")
    products = parser.add_mutually_exclusive_group()
    products.add_argument("--libraries", action="store_true", help="Also build the static and dynamic library fixtures.")
    products.add_argument("--libraries-only", action="store_true", help="Build the native-library hosts only.")
    parser.add_argument("--report", type=Path)
    runtime = parser.add_mutually_exclusive_group()
    runtime.add_argument("--run", action="store_true", help="Run the matching Mac binaries.")
    runtime.add_argument("--simulator", metavar="UDID|auto", help="Use the booted iOS device or auto for library hosts.")
    args = parser.parse_args()
    if args.xcode and args.pthread_tls:
        parser.error("--pthread-tls uses the Ninja generator")
    if args.rid in LIBRARY_RIDS and not args.libraries_only:
        parser.error("Use --libraries-only for this RID or check_probe.py for app tests.")
    if args.run and not args.rid.startswith(("osx-", "maccatalyst-")):
        parser.error("--run requires a macOS or Mac Catalyst RID")
    if args.simulator == "auto":
        if not args.libraries_only or "simulator-" not in args.rid:
            parser.error("--simulator auto requires --libraries-only and a simulator RID")
    elif args.simulator:
        if not args.rid.startswith("iossimulator-"):
            parser.error("--simulator requires a simulator RID")
        simulator(args.simulator)
    if platform.system() != "Darwin":
        parser.error("Native validation requires Xcode on macOS")
    os.environ.setdefault("DOTNET_PROCESSOR_COUNT", "2")
    # CoreSimulator maps /private/var/... (including the host TMPDIR) inside
    # the simulated filesystem for --stdout and --stderr. Use a shared path.
    with tempfile.TemporaryDirectory(prefix=".wind-apple-", dir=Path.home() if args.simulator else None) as tmp:
        target = Slice(args, Path(tmp).resolve())
        if not args.libraries_only:
            target.bundle()
        if args.libraries or args.libraries_only:
            target.libraries()
        text = json.dumps(target.report, ensure_ascii=False, indent=2) + "\n"
        if args.report:
            args.report.write_text(text, encoding="utf-8")
        print(text, end="")


if __name__ == "__main__":
    main()
