#!/usr/bin/env python3
"""Inspect iPhoneOS host objects or an unsigned IPA built with a standalone SDK."""
import argparse
import json
from pathlib import Path
import plistlib
import re
import shlex
import tempfile
import zipfile

from check import HERE, JOBS, require, run, version

TARGETS = {"armv6": ("ios-armv6", 32), "armv7": ("ios-arm", 32), "arm64": ("ios-arm64", 64)}


def hosts(opt, root, sdk, sdk_version):
    templates = HERE.parents[1] / "src/WindAOT/templates/apple"
    for name in ("UIKitConsole", "ManagedMain"):
        console = name == "UIKitConsole"
        obj = root / (name + ".o")
        arc = ["-fobjc-arc"] if console and version(opt.min_os) >= (5, 0, 0) else []
        run("xcrun", "--sdk", "iphoneos", "clang", "-target", f"{opt.target}-apple-ios{opt.min_os}",
            "-isysroot", sdk, "-Werror=unguarded-availability", *arc, "-c", templates / (name + ".m"), "-o", obj)
        run("cmake", f"-Dimage={obj}", f"-Darch={opt.target}", "-Dplatform=2",
            f"-Dminimum={opt.min_os}", f"-Dsdk={sdk_version}", "-P", templates / "CheckMachO.cmake")
        imports = run("xcrun", "nm", "-uj", obj).stdout.splitlines()
        require("___managed__Main" in imports and ("_UIApplicationMain" in imports) == console,
                f"Wrong entry point in {name}")
        if version(opt.min_os) < (4, 0, 0):
            require(not any(symbol.startswith(("_dispatch_", "__Block_")) for symbol in imports),
                    f"{name} depends on blocks or GCD")
    print(f"PASS {opt.target}, iOS {opt.min_os}, SDK {sdk_version}, both entry objects only")


def check(opt, root):
    sdk = opt.sysroot.resolve(strict=True)
    settings = sdk / "SDKSettings.json"
    metadata = (json.loads(settings.read_text()) if settings.is_file()
                else plistlib.loads((sdk / "SDKSettings.plist").read_bytes()))
    sdk_version = metadata["Version"]
    require(metadata["CanonicalName"] == "iphoneos" + sdk_version, "Expected a device SDK")
    if opt.hosts_only:
        return hosts(opt, root, sdk, sdk_version)
    managed, src, build = root / "managed", root / "project", root / "build"
    run("dotnet", "build", HERE.parent / "BclAbi", "-c", "Release", "-o", managed,
        "-m:1", "-nr:false", "--artifacts-path", root / "msbuild", "-p:NuGetAudit=false")
    run(opt.tool.resolve(strict=True), managed / "BclAbi.dll", "--platform", "ios",
        "--target", opt.target, "--abi", "device", "--apple-sdk", sdk_version,
        "--min-os", opt.min_os, "--external-runtime-pack", opt.external.resolve(strict=True),
        "--invariant-globalization", "true", "--apple-sign", "off", "--jobs", JOBS, "-o", src)
    manifest = json.loads((src / "windaot.json").read_text())
    profile = manifest["targetProfile"]
    rid, bits = TARGETS[opt.target]
    require(profile["runtimeIdentifier"] == rid == manifest["runtimePack"]["rid"]
            and manifest["runtimePack"]["origin"] == "external" and profile["pointerBits"] == bits
            and profile["nativeArchitecture"] == opt.target and profile["machPlatform"] == 2
            and profile["sdk"] == "iphoneos" + sdk_version and not profile["simulator"],
            f"Wrong device ABI: {profile}")
    flags = []
    if opt.libcxx:
        headers = opt.libcxx.resolve(strict=True)
        require((headers / "thread").is_file(), "Expected the libc++ include directory")
        cpp = "-nostdinc++ -isystem " + shlex.quote(str(headers))
        flags = [f"-DCMAKE_{lang}_FLAGS={cpp}" for lang in ("CXX", "OBJCXX")]
    run("cmake", "-S", src, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
        "-DCMAKE_OSX_SYSROOT=" + str(sdk), *flags)
    run("cmake", "--build", build, "--target", "ipa", "--parallel", JOBS)
    app = build / "bin/BclAbi.app"
    plist = plistlib.loads((app / "Info.plist").read_bytes())
    require(plist["CFBundleSupportedPlatforms"] == ["iPhoneOS"] and
            version(plist["MinimumOSVersion"]) == version(opt.min_os), "Wrong deployment metadata")
    if version(sdk_version) < (13, 0, 0):
        require("UIApplicationSceneManifest" not in plist, "Missing UIScene class was advertised")
    binary = app / plist["CFBundleExecutable"]
    arch = run("xcrun", "lipo", "-archs", binary).stdout.strip()
    require(arch == opt.target, f"Unexpected Mach-O architecture: {arch}")
    commands = run("xcrun", "otool", "-l", binary).stdout
    imports = run("xcrun", "nm", "-u", binary).stdout.splitlines()
    require("_UIApplicationMain" in imports, "Missing UIKit entry point")
    rules = (build / "build.ninja").read_text()
    if "-DDN2CPP_PTHREAD_TLS" in rules:
        require("-DUSE_PTHREAD_SPECIFIC" in rules and "sectname __thread" not in commands and
                all(name in imports for name in ("_pthread_key_create", "_pthread_setspecific",
                                                 "_pthread_getspecific")), "Unexpected thread storage")
    match = re.search(r"cmd LC_VERSION_MIN_IPHONEOS\s+cmdsize \d+\s+version ([\d.]+)\s+sdk ([\d.]+)", commands)
    if not match:
        match = re.search(r"cmd LC_BUILD_VERSION\s+cmdsize \d+\s+platform (?:IOS|2)\s+minos ([\d.]+)\s+sdk ([\d.]+)", commands)
    require(match and version(match[1]) == version(opt.min_os) and version(match[2]) == version(sdk_version),
            "Incorrect platform, SDK or deployment target")
    if match[0].startswith("cmd LC_VERSION_MIN_") and arch == "arm64":
        # There were no ARM simulators before LC_BUILD_VERSION.
        run("cmake", "-Dimage=" + str(binary), "-Darch=arm64", "-Dplatform=7",
            "-Dminimum=" + opt.min_os, "-Dsdk=" + sdk_version, "-P", src / "apple/CheckMachO.cmake",
            expect_error="Wrong deployment command")
    with zipfile.ZipFile(build / "ipa/Release/BclAbi.ipa") as archive:
        require(archive.testzip() is None and "Payload/BclAbi.app/embedded.mobileprovision" not in archive.namelist(),
                "Invalid or provisioned IPA")
        for item in (binary, app / "Info.plist"):
            require(archive.read("Payload/BclAbi.app/" + item.name) == item.read_bytes(), "IPA payload changed")
    storage = "pthread" if "-DDN2CPP_PTHREAD_TLS" in rules else "native"
    print(f"PASS {rid}, iOS {opt.min_os}, SDK {sdk_version}, {storage} thread storage, unsigned IPA only")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--hosts-only", action="store_true", help="Compile the two Objective-C entries without linking.")
    parser.add_argument("--tool", type=Path)
    parser.add_argument("--external", type=Path)
    parser.add_argument("--sysroot", type=Path, required=True)
    parser.add_argument("--libcxx", type=Path, help="Override missing C++ headers, keeping the SDK's own libraries")
    parser.add_argument("--target", choices=TARGETS, required=True)
    parser.add_argument("--min-os", required=True)
    args = parser.parse_args()
    if not args.hosts_only and not (args.tool and args.external):
        parser.error("IPA validation requires --tool and --external")
    with tempfile.TemporaryDirectory(prefix="wind-apple-legacy-") as tmp:
        check(args, Path(tmp).resolve())
