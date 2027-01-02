#!/usr/bin/env python3
"""Inspect Apple host objects, static libraries, linked macOS hosts or unsigned IPAs."""
import argparse
import json
import os
from pathlib import Path
import plistlib
import re
import shlex
import tempfile
import zipfile

from check import HERE, JOBS, require, run, version

IOS = {"armv6": ("ios-armv6", 32), "armv7": ("ios-arm", 32), "arm64": ("ios-arm64", 64)}
MAC = {"i386": ("osx-x86", 32), "arm64": ("osx-arm64", 64), "x86_64": ("osx-x64", 64)}


def hosts(opt, root, sdk, sdk_version):
    templates = HERE.parents[1] / "src/WindAOT/templates/apple"
    for name in ("UIKitConsole", "ManagedMain"):
        console = name == "UIKitConsole"
        obj = root / (name + ".o")
        arc = ["-fobjc-arc"] if console and version(opt.min_os) >= (5, 0, 0) else []
        run("xcrun", "clang", "-target", f"{opt.target}-apple-ios{opt.min_os}",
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


def check_archive(opt, build, rid, sdk_version, project):
    library = build / "bin" / f"lib{project.name}.a"
    require(run("xcrun", "lipo", "-archs", library).stdout.strip() == opt.target, "Wrong archive CPU")
    exports = set(run("xcrun", "nm", "-gjU", library).stdout.splitlines())
    require({"_Visit", "_VisitCount", "_Echo", "_GC_init", "_SystemNative_CreateAutoreleasePool",
             "_SystemNative_GetCryptographicallySecureRandomBytes"} <= exports, "Incomplete archive")
    imports = set(run("xcrun", "nm", "-uj", library).stdout.splitlines()) - exports
    require("_SystemNative_UninitializeTerminal" not in imports, "Unresolved terminal dependency")
    if rid == "ios-armv6":
        require("_VerifyArmv6Atomics" in exports, "Missing ARMv6 atomic checks")
        helpers = sorted(name for name in imports if name.startswith("___atomic_"))
        require(not helpers, f"Unresolved atomic helpers on early iOS: {helpers}")
    if "_SecRandomCopyBytes" in imports:
        require("-framework Security" in library.with_suffix(".rsp").read_text().splitlines(),
                "Missing framework for the legacy random provider")
    commands = run("xcrun", "otool", "-l", library).stdout
    objects = commands.count("Load command 0\n")
    mac = rid.startswith("osx-")
    system, names = ("MACOSX", "1|MACOS") if mac else ("IPHONEOS", "2|IOS")
    records = re.findall(rf"cmd LC_(?:VERSION_MIN_{system}\s+cmdsize \d+\s+version|"
                         rf"BUILD_VERSION\s+cmdsize \d+\s+platform (?:{names})\s+minos)"
                         r"\s+([\d.]+)\s+sdk (\S+)", commands)
    require(objects and len(records) == objects, "Wrong archive platform")
    # An external PAL can be built for an older deployment with a different
    # SDK. The generated project is checked separately before merging.
    minimum = version(opt.min_os)
    require(all((0, 0, 0) < version(v) <= minimum for v, _ in records),
            "Incorrect minimum in the archive")
    require(any(version(v) == minimum and re.fullmatch(r"[\d.]+", sdk) and version(sdk) == version(sdk_version)
                for v, sdk in records), "No object from the selected SDK and deployment")
    state = "unlinked archive only"
    if opt.run_host or opt.link_host:
        host = build / "native-host"
        includes = ["-nostdinc++", "-isystem", opt.libcxx.resolve()] if opt.libcxx else []
        # Keep the host and CMake's compiler checks on the same toolchain.
        # Newer Apple linkers can no longer produce an i386 executable.
        run("xcrun", "clang++", *shlex.split(os.environ.get("CXXFLAGS", "")),
            "-std=c++11", "-arch", opt.target, "-isysroot", opt.sysroot.absolute(),
            f"-mmacosx-version-min={opt.min_os}", *includes, *shlex.split(os.environ.get("LDFLAGS", "")),
            HERE / "NativeHost.cpp", library, "@" + str(library.with_suffix(".rsp")), "-o", host)
        run("cmake", f"-Dimage={host}", f"-Darch={opt.target}", "-Dplatform=1",
            f"-Dminimum={opt.min_os}", f"-Dsdk={sdk_version}",
            "-P", HERE.parents[1] / "src/WindAOT/templates/apple/CheckMachO.cmake")
        if opt.link_host:
            with opt.link_host.open("xb") as f:
                f.write(host.read_bytes())
            opt.link_host.chmod(0o755)
            state = "linked, saved for execution on another Mac"
    if opt.run_host:
        for gc in ("0", "1"):
            result = run("env", "DN2CPP_GC_INCREMENTAL=" + gc, host, timeout=60)
            require("PASS Apple native library" in result.stdout, "Native host failed")
        state = "linked, native host ran with both GC modes"
    print(f"PASS {rid}, {opt.min_os}, SDK {sdk_version}, {objects} objects, {state}")


def check(opt, root):
    # Some older linkers infer the SDK version from the versioned symlink.
    sdk = opt.sysroot.absolute()
    settings = sdk / "SDKSettings.json"
    metadata = (json.loads(settings.read_text()) if settings.is_file()
                else plistlib.loads((sdk / "SDKSettings.plist").read_bytes()))
    sdk_version = metadata["Version"]
    mac = metadata["CanonicalName"] == "macosx" + sdk_version
    name = "macosx" if mac else "iphoneos"
    targets = MAC if mac else IOS
    require(metadata["CanonicalName"] == name + sdk_version and opt.target in targets,
            f"Unsupported SDK or architecture: {metadata['CanonicalName']} / {opt.target}")
    library = opt.archive_only or opt.run_host or opt.link_host is not None
    require(not mac or library, "macOS requires --archive-only, --link-host or --run-host")
    require(mac or not (opt.run_host or opt.link_host), "A native host requires a macOS SDK")
    if opt.hosts_only:
        return hosts(opt, root, sdk, sdk_version)
    managed, src, build = root / "managed", root / "project", root / "build"
    project = HERE.parent / ("WindowsNativeLibrary" if library else "BclAbi")
    if library and opt.target == "armv6":
        project = HERE / "Armv6Atomics"
    run("dotnet", "build", project, "-c", "Release", "-o", managed,
        "-m:1", "-nr:false", "--artifacts-path", root / "msbuild", "-p:NuGetAudit=false")
    run(opt.tool.resolve(strict=True), managed / (project.name + ".dll"), "--platform", "macos" if mac else "ios",
        "--target", opt.target, "--abi", "macos" if mac else "device", "--apple-sdk", sdk_version,
        "--apple-output", "static" if library else "app",
        "--min-os", opt.min_os, "--external-runtime-pack", opt.external.resolve(strict=True),
        "--invariant-globalization", "true", "--apple-sign", "off", "--jobs", JOBS, "-o", src)
    manifest = json.loads((src / "windaot.json").read_text())
    profile = manifest["targetProfile"]
    rid, bits = targets[opt.target]
    require(profile["runtimeIdentifier"] == rid == manifest["runtimePack"]["rid"]
            and manifest["runtimePack"]["origin"] == "external" and profile["pointerBits"] == bits
            and profile["nativeArchitecture"] == opt.target and profile["machPlatform"] == (1 if mac else 2)
            and profile["sdk"] == name + sdk_version and not profile["simulator"],
            f"Wrong Apple ABI: {profile}")
    armv7_link = rid == "ios-arm" and not library
    for name in ("Armv7Init.cpp", "CheckArmv7.cmake"):
        require((src / "apple" / name).is_file() == armv7_link, f"Unexpected export of {name} for {rid}")
    flags = []
    if opt.libcxx:
        headers = opt.libcxx.resolve(strict=True)
        require((headers / "thread").is_file(), "Expected the libc++ include directory")
        cpp = "-nostdinc++ -isystem " + shlex.quote(str(headers))
        flags = [f"-DCMAKE_{lang}_FLAGS={os.environ.get(lang + 'FLAGS', '')} {cpp}" for lang in ("CXX", "OBJCXX")]
    if opt.archive_only:
        flags.append("-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY")
    run("cmake", "-S", src, "-B", build, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
        "-DCMAKE_OSX_SYSROOT=" + str(sdk), *flags)
    rules = (build / "build.ninja").read_text()
    require(("wind_armv7_check" in rules) == armv7_link, "Unexpected ARMv7 linker check configuration")
    if library:
        run("cmake", "--build", build, "--target", "app", "--parallel", JOBS)
        return check_archive(opt, build, rid, sdk_version, project)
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
    if armv7_link:
        probe = build / "native/runtime/armv7-check/wind_armv7_probe"
        require(probe.is_file(), "IPA build skipped the ARMv7 linker probe")
        # The section used by the stripped-image check must agree with the
        # compiler's independent Thumb annotation on the original symbol.
        objects = list(build.rglob("Armv7Init.cpp.o"))
        require(len(objects) == 1, "Expected one ARMv7 probe object")
        symbols = run("xcrun", "nm", "-m", objects[0]).stdout.splitlines()
        init = next((line for line in symbols if "wind_init" in line), "")
        section = "__wind_thumb" if "[Thumb]" in init else "__wind_arm"
        require(f"(__TEXT,{section})" in init, f"Wrong ARMv7 probe instruction set: {init}")
        require("sectname __wind_thumb" not in commands and "sectname __wind_arm" not in commands
                and not any(app.rglob(probe.name)), "ARMv7 linker probe leaked into the application")
    imports = run("xcrun", "nm", "-u", binary).stdout.splitlines()
    require("_UIApplicationMain" in imports, "Missing UIKit entry point")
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
    kind = parser.add_mutually_exclusive_group()
    kind.add_argument("--hosts-only", action="store_true", help="Compile the two Objective-C entries without linking.")
    kind.add_argument("--archive-only", action="store_true", help="Build a static library without a final link.")
    kind.add_argument("--link-host", type=Path, metavar="NEW_FILE", help="Link and save a macOS host without running it.")
    kind.add_argument("--run-host", action="store_true", help="Link and run the static library on this Mac.")
    parser.add_argument("--tool", type=Path)
    parser.add_argument("--external", type=Path)
    parser.add_argument("--sysroot", type=Path, required=True)
    parser.add_argument("--libcxx", type=Path, help="Override missing C++ headers, keeping the SDK's own libraries")
    parser.add_argument("--target", choices=IOS.keys() | MAC.keys(), required=True)
    parser.add_argument("--min-os", required=True)
    args = parser.parse_args()
    if not args.hosts_only and not (args.tool and args.external):
        parser.error("Building an IPA or archive requires --tool and --external")
    with tempfile.TemporaryDirectory(prefix="wind-apple-legacy-") as tmp:
        check(args, Path(tmp).resolve())
