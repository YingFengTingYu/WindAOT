#!/usr/bin/env python3
"""Check Apple export contracts without contacting a signing service or booting a device."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import tempfile
from check import HERE, JOBS, require, run


def archive(root, sdk, arch, version="15.0"):
    deployment = "iphoneos" if sdk == "iphoneos" else "ios-simulator"
    stem = root / f"code-{sdk}-{arch}-{version.replace('.', '_')}"
    source, obj, lib = [stem.with_suffix(suffix) for suffix in (".c", ".o", ".a")]
    source.write_text("int get_value(void) { return 41; }\n")
    run("xcrun", "--sdk", sdk, "clang", "-arch", arch, f"-m{deployment}-version-min={version}",
        "-c", source, "-o", obj)
    run("xcrun", "libtool", "-static", "-o", lib, obj)
    return lib


def check_members(root, sdk_version, device, arm, x64, newer):
    # A native dependency can be replaced after export. The archive's CPU
    # alone cannot distinguish two arm64 targets or their deployment floors.
    inputs, output = root / "native inputs.txt", root / "delivered.a"
    script = HERE.parents[1] / "src/WindAOT/templates/apple/StaticLibrary.cmake"

    def merge(project, dependency, minimum, error=None):
        inputs.write_text(f"{project}\n{dependency}\n")
        run("cmake", "-Dxcrun=/usr/bin/xcrun", "-Darch=arm64", "-Dplatform=7",
            f"-Dminimum={minimum}", f"-Dsdk={sdk_version}", f"-Dinputs={inputs}",
            f"-Doutput={output}", "-P", script, expect_error=error)

    merge(newer, arm, "16.0")
    valid = output.read_bytes()
    merge(arm, device, "15.0", "Wrong deployment command")
    merge(arm, newer, "15.0", "Deployment target")
    merge(arm, x64, "15.0", "Missing arm64 slice")
    merge(arm, newer, "16.0", "Deployment target")
    require(output.read_bytes() == valid, "A failed merge replaced the delivered library")


def check_optional_pal(tool, pack, root, application, newer):
    # A valid pack can support two deployment floors. Repack a real PAL
    # with a final object compiled for iOS 16, keeping the remaining native
    # modules, managed files and symbols identical.
    producer = root / "producer"
    run("dotnet", "build", HERE.parents[1] / "tools/Bcl/External", "-c", "Release", "-o", producer,
        "-m:1", "-nr:false", "--artifacts-path", root / "msbuild", "-p:NuGetAudit=false")
    external = root / "external"
    rid = "iossimulator-arm64"
    command = ["dotnet", producer / "External.dll"]
    run(*command, "stage", pack, external, rid)
    pal = external / "targets" / rid / "native/libSystem.Globalization.Native.a"
    merged = root / "mixed.a"
    run("xcrun", "libtool", "-static", "-o", merged, pal, newer)
    merged.replace(pal)
    version = json.loads((pack / "windaot-runtime.json").read_bytes())["version"]
    run(*command, "seal", external, "apple-mixed-floor", version)
    args = [tool, application, "--external-runtime-pack", external, "--jobs", JOBS,
            "--platform", "ios", "--abi", rid, "--check"]
    run(*args, "--min-os", "15.0", "--invariant-globalization", "true")
    run(*args, "--min-os", "15.0", "--invariant-globalization", "false",
        expect_error="libSystem.Globalization.Native.a requires --min-os 16.0")
    run(*args, "--min-os", "16.0", "--invariant-globalization", "false")


def check_resources(project, root):
    bundle = root / "test.app"
    bundle.mkdir()
    (bundle / "keep").write_bytes(b"not a resource")
    source, previous = root / "live-assets", root / "previous"
    source.mkdir()
    command = ["cmake", f"-Dbundle={bundle}", "-Dfolder=", f"-Dsource={source}",
               "-Dexecutable=Fixture", f"-Dprevious={previous}", "-P", project / "apple/SyncResources.cmake"]
    (source / "obsolete").write_bytes(b"old asset")
    run(*command)
    require((bundle / "obsolete").read_bytes() == b"old asset", "Missing new resource")
    previous, = root.glob("previous.*")
    (source / "obsolete").rename(source / "新 文件")
    # Xcode Archive can use the same configuration as a regular Build while
    # producing its own .app. It must not change the first product's history.
    archive = root / "staging/test.app"
    archive.mkdir(parents=True)
    run("cmake", f"-Dbundle={archive}", *command[2:])
    require((archive / "新 文件").is_file() and (bundle / "obsolete").is_file(),
            "Archive touched the original product")
    run(*command)
    require((bundle / "新 文件").read_bytes() == b"old asset" and not (bundle / "obsolete").exists(),
            "Stale file after renaming a resource")
    (source / "新 文件").unlink()
    run(*command)
    run("cmake", f"-Dbundle={archive}", *command[2:])
    require(not (archive / "新 文件").exists(), "Archive retained a deleted resource")
    require((bundle / "keep").read_bytes() == b"not a resource" and not (bundle / "新 文件").exists(),
            "Bundle cleanup must only remove previously copied resources")
    changing = source / "entry"
    changing.write_bytes(b"original")
    run(*command)
    changing.rename(source / "Entry")
    run(*command)
    require("Entry" in os.listdir(bundle) and "entry" not in os.listdir(bundle), "Case-only rename lost")
    (source / "Media/Icons").mkdir(parents=True)
    (source / "Media/Icons/icon").write_bytes(b"data")
    run(*command)
    (source / "Media").rename(source / "media")
    (source / "media/Icons").rename(source / "media/icons")
    run(*command)
    require("media" in os.listdir(bundle) and "Media" not in os.listdir(bundle)
            and "icons" in os.listdir(bundle / "media") and "Icons" not in os.listdir(bundle / "media")
            and (bundle / "media/icons/icon").read_bytes() == b"data", "Directory case was not updated")
    (source / "Entry").unlink()
    changing.mkdir()
    (changing / "nested").write_bytes(b"nested")
    run(*command)
    require((bundle / "entry/nested").read_bytes() == b"nested", "File to directory transition failed")
    (changing / "nested").unlink()
    changing.rmdir()
    changing.write_bytes(b"new")
    (bundle / "entry/other").write_bytes(b"unrelated")
    run(*command, expect_error="collides with a directory")
    require((bundle / "entry/other").read_bytes() == b"unrelated", "Cleanup removed an unrelated file")
    (bundle / "entry/other").unlink()
    run(*command)
    require((bundle / "entry").read_bytes() == b"new", "Directory to file transition failed")
    for name in ["info.PLIST", "Fixture", "_CodeSignature", "WindResources.sha256"]:
        (source / name).write_bytes(b"reserved")
        run(*command, expect_error="Reserved bundle resource path")
        (source / name).unlink()
    (source / "source-link").symlink_to(root, target_is_directory=True)
    run(*command, expect_error="Unexpected bundle resource path")
    (source / "source-link").unlink()
    marker = bundle / "WindResources.sha256"
    marker.symlink_to(previous)
    run("cmake", "-Dxcode=1", *command[1:], expect_error="Unexpected bundle resource path")
    marker.unlink()
    # Replacing a resource directory with a symlink must not let cleanup
    # follow the link and remove an unrelated file outside the bundle.
    (bundle / "redirect").symlink_to(root, target_is_directory=True)
    (source / "redirect").mkdir()
    (source / "redirect/new").write_bytes(b"no")
    run(*command, expect_error="Unexpected bundle resource path")
    require(not (root / "new").exists(), "Copy followed a symlink")
    (source / "redirect/new").unlink()
    (source / "redirect").rmdir()
    previous.write_text("redirect/previous")
    run(*command, expect_error="Unexpected bundle resource path")
    require(previous.is_file(), "Bundle cleanup followed a symlink")


def check_portable_roots(tool, pack, root):
    for name, key, files in (("GenericReflectionCalls", "runtimeDirectives", ["rd.xml"]),
                             ("DescriptorRoots", "trimmerRootDescriptors", ["roots.xml", "forwarder.xml"])):
        source = HERE.parent / name
        output = root / name
        run("dotnet", "msbuild", source / f"{name}.csproj", "-restore", "-m:1", "-nr:false", "-t:WindAOT",
            "-p:Configuration=Release", "-p:NuGetAudit=false", f"-p:ArtifactsPath={root / 'msbuild'}",
            f"-p:CustomAfterMicrosoftCommonTargets={tool.with_name('WindAOT.targets')}",
            "-p:WindAOTPlatform=ios", "-p:WindAOTAbi=iossimulator-arm64",
            f"-p:WindAOTRuntimePack={pack}", f"-p:WindAOTOutput={output}")
        report = json.loads((output / "windaot.json").read_bytes())
        require([(item["name"], item["sha256"]) for item in report.get(key, [])] ==
                [(f, hashlib.sha256((source / f).read_bytes()).hexdigest()) for f in files],
                f"{name} did not retain its reflection inputs")


def check_watch(tool, assembly, pack, root):
    """Check exported plist ownership without signing or using an old linker."""
    def export(name, cpu, settings, error=None):
        source = root / (name + ".plist")
        source.write_bytes(plistlib.dumps(settings))
        output = root / name
        run(tool, assembly, "--platform", "watchos", "--target", cpu, "--external-runtime-pack", pack,
            "--apple-plist", source, "--invariant-globalization", "true", "--jobs", JOBS,
            "-o", output, expect_error=error)
        if error:
            return
        app = plistlib.loads((output / "apple/Info.plist").read_bytes())
        if cpu == "armv7k":
            return app, plistlib.loads((output / "apple/Extension.plist").read_bytes())
        return app

    companion = "org.windaot.phone"
    paired = {"WKCompanionAppBundleIdentifier": companion}
    app = export("Paired", "arm64_32", paired)
    require(app["WKApplication"] and app["CFBundleIdentifier"] == companion + ".watchkitapp"
            and app["WKCompanionAppBundleIdentifier"] == companion and "WKWatchOnly" not in app,
            "Companion and watch-only settings must not overlap")
    export("Conflict", "arm64_32", dict(paired, WKWatchOnly=True), "WKWatchOnly requires")
    export("Prefix", "arm64_32", dict(paired, CFBundleIdentifier="org.other.watch"),
           "must start with WKCompanionAppBundleIdentifier")
    shell, extension = export("WatchOnly", "armv7k", {})
    require(shell["WKWatchKitApp"] and extension["WKWatchOnly"] and "WKWatchOnly" not in shell
            and "WKCompanionAppBundleIdentifier" not in shell, "Wrong watch-only extension settings")
    shell, extension = export("Independent", "armv7k", dict(paired, WKRunsIndependentlyOfCompanionApp=True))
    require(shell["WKCompanionAppBundleIdentifier"] == companion and "WKCompanionAppBundleIdentifier" not in extension
            and extension["WKRunsIndependentlyOfCompanionApp"] and "WKRunsIndependentlyOfCompanionApp" not in shell
            and "WKWatchOnly" not in extension, "Wrong paired extension settings")


def check(tool, pack, root, watch_pack=None):
    check_portable_roots(tool, pack, root)
    managed = root / "managed"
    run("dotnet", "build", HERE.parent / "BclAbi", "-c", "Release", "-o", managed,
        "-m:1", "-nr:false", "--artifacts-path", root / "msbuild", "-p:NuGetAudit=false")
    if watch_pack:
        check_watch(tool, managed / "BclAbi.dll", watch_pack, root)
    cli = [tool, managed / "BclAbi.dll", "--runtime-pack", pack, "--jobs", JOBS]
    ios = [*cli, "--platform", "ios"]
    sim = [*ios, "--abi", "iossimulator-arm64"]
    entitlements = root / "Network Client.plist"
    entitlements.write_bytes(plistlib.dumps({"com.apple.security.network.client": True}))

    for platform in ("visionos", "visionossimulator", "watchos", "watchossimulator"):
        run(tool, "--apple-sdk-project", HERE.parent / "AppleSdk/AppleUI/AppleUI.csproj", "--platform", platform,
            "--check", expect_error="portable net11.0 assembly and native host")
    for command, message in (
            ([*cli, "--platform", "maccatalyst", "--abi", "device"], "no device/simulator ABI"),
            ([*cli, "--platform", "tvos", "--abi", "ios-arm64"], "Invalid ABI"),
            ([*cli, "--platform", "tvossimulator", "--abi", "tvos-arm64"], "device or simulator"),
            ([*cli, "--platform", "visionos", "--abi", "simulator", "--target", "x64"], "Unsupported visionos"),
            ([*cli, "--platform", "watchossimulator", "--target", "arm64_32"], "Unsupported watchos"),
            ([*cli, "--platform", "watchos", "--abi", "watchos-arm64_32", "--target", "arm64"],
             "must select the same CPU"),
            ([*cli, "--platform", "watchos", "--target", "armv7k", "--apple-team", "ABCDE12345"],
             "separate signing settings"),
            ([*ios, "--abi", "device", "--target", "x64"], "Unsupported ios target"),
            ([*sim, "--target", "x64"], "must select the same CPU"),
            ([*sim, "--apple-sdk", "14.0", "--min-os", "15.0"], "older than the deployment target"),
            ([*sim, "--apple-output", "executable"], "--apple-output"),
            ([*sim, "--apple-provision", "Development"], "simulator app"),
            ([*ios, "--apple-team", "invalid"], "ten-character"),
            ([*ios, "--apple-sign", "automatic"], "needs a team"),
            ([*ios, "--apple-sign", "off", "--apple-entitlements", entitlements], "Unsigned builds"),
            ([*ios, "--apple-framework", "Foo.framework"], "system framework"),
            ([*cli, "--platform", "macos", "--apple-entry", "console"], "--apple-entry"),
            ([*cli, "--platform", "linux", "--apple-output", "app"], "Apple options")):
        run(*command, "--check", expect_error=message)

    device = archive(root, "iphoneos", "arm64")
    arm = archive(root, "iphonesimulator", "arm64")
    x64 = archive(root, "iphonesimulator", "x86_64")
    newer = archive(root, "iphonesimulator", "arm64", "16.0")
    fat = root / "simulators.a"
    run("xcrun", "lipo", "-create", arm, x64, "-output", fat)
    run(*sim, "--apple-native", device, "--check", expect_error="Mach-O ABI")
    run(*sim, "--apple-native", newer, "--check", expect_error="requires --min-os")
    run(*ios, "--abi", "device", "--apple-native", fat, "--check", expect_error="Mach-O ABI")
    run(*sim, "--apple-native", fat, "--check")
    run(*ios, "--abi", "iossimulator-x64", "--apple-native", fat, "--check")

    # A standalone sysroot with an explicit SDK version is resolved from
    # its settings. Even on the same CPU, a device SDK must be rejected.
    source = root / "standalone"
    version = run("xcrun", "--sdk", "iphonesimulator", "--show-sdk-version").stdout.strip()
    check_members(root, version, device, arm, x64, newer)
    check_optional_pal(tool, pack, root, managed / "BclAbi.dll", newer)
    run(*sim, "--apple-sdk", version, "-o", source)
    check_resources(source, root)
    for sdk in ("iphonesimulator", "iphoneos"):
        sdk_path = run("xcrun", "--sdk", sdk, "--show-sdk-path").stdout.strip()
        run("cmake", "-S", source, "-B", root / sdk, "-G", "Ninja",
            "-DCMAKE_OSX_SYSROOT=" + sdk_path,
            expect_error="CMAKE_OSX_SYSROOT" if sdk == "iphoneos" else None)
    # Paths supplied by users may contain the other ABI's name. Select
    # the PAL using the checked target, even under a misleading parent.
    sdk = Path(run("xcrun", "--sdk", "iphoneos", "--show-sdk-path").stdout.strip())
    alias = root / "iPhoneSimulator backup" / sdk.name
    alias.parent.mkdir()
    alias.symlink_to(sdk, target_is_directory=True)
    device_version = run("xcrun", "--sdk", "iphoneos", "--show-sdk-version").stdout.strip()
    run(*ios, "--abi", "ios-arm64", "--apple-sdk", device_version, "-o", root / "device")
    run("cmake", "-S", root / "device", "-B", root / "device-build", "-G", "Ninja",
        f"-DCMAKE_OSX_SYSROOT={alias}")

    for name in ("Resources", "Frameworks"):
        assets = root / name
        assets.mkdir()
        (assets / "text").write_text("flat iOS bundle")
        run(*sim, "--content", assets, "-o", root / "reserved", expect_error="Reserved bundle resource")
        require(not (root / "reserved").exists(), "A rejected project was committed to the destination")

    # Configure Xcode with placeholder values only. Building a device profile
    # or invoking -allowProvisioningUpdates would have external side effects.
    for automatic in (True, False):
        project = root / ("Automatic" if automatic else "Manual")
        flags = ["--apple-team", "AAAAAAAAAA", "--apple-entitlements", entitlements]
        if not automatic:
            flags += ["--apple-sign", "Apple Development", "--apple-provision", "Local Profile"]
        run(*ios, "--abi", "device", *flags, "--xcode-project", project)
        settings = (project / "xcode/WindApplication.xcodeproj/project.pbxproj").read_text()
        style = "Automatic" if automatic else "Manual"
        require(f"CODE_SIGN_STYLE = {style};" in settings and "DEVELOPMENT_TEAM = AAAAAAAAAA;" in settings
                and "CODE_SIGN_ENTITLEMENTS" in settings and "Entitlements.plist" in settings, style)
        if not automatic:
            require('PROVISIONING_PROFILE_SPECIFIER = "Local Profile";' in settings and
                    'CODE_SIGN_IDENTITY = "Apple Development";' in settings, "Manual signing settings dropped")
        require((project / "apple/Entitlements.plist").read_bytes() == entitlements.read_bytes(),
                "Entitlements changed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--watch-pack", type=Path, help="Also check an external pack with watchos-armv7k and watchos-arm64_32.")
    parser.add_argument("--pack", type=Path, required=True, help="Locked pack containing all three modern iOS RIDs")
    args = parser.parse_args()
    os.environ.setdefault("DOTNET_PROCESSOR_COUNT", "2")
    with tempfile.TemporaryDirectory(prefix="wind-apple-settings-") as tmp:
        check(args.tool.resolve(strict=True), args.pack.resolve(strict=True), Path(tmp).resolve(),
              args.watch_pack.resolve(strict=True) if args.watch_pack else None)
    print("PASS target, product, archive, resource and signing contracts")
