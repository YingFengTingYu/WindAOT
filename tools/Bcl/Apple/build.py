"""Build the pinned .NET Apple PAL, optionally sealing an external WindAOT BCL."""
import argparse
from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import shlex
import shutil
import subprocess
import sys
import tarfile
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from pack import APPLE, FORMAT, HEADER, LOCK as LOCK_PATH, NOTICES, read, require
import minimal

LOCK = read(LOCK_PATH)
ARCHIVE = read(HERE.parent / "CoreLib/toolchain.json")["archive"]


@dataclass(frozen=True)
class Platform:
    sdk: str
    system: str
    os: str
    mach: int
    suffix: str = ""

    def triple(self, arch, minimum):
        return f"{arch}-apple-{self.os}{minimum}{self.suffix}"


# Keys match SDKSettings.SupportedTargets, not necessarily the SDK filename.
PLATFORMS = {
    "macosx": Platform("macosx", "Darwin", "macos", 1),
    "iosmac": Platform("macosx", "Darwin", "ios", 6, "-macabi"),
    "iphoneos": Platform("iphoneos", "iOS", "ios", 2),
    "iphonesimulator": Platform("iphonesimulator", "iOS", "ios", 7, "-simulator"),
    "appletvos": Platform("appletvos", "tvOS", "tvos", 3),
    "appletvsimulator": Platform("appletvsimulator", "tvOS", "tvos", 8, "-simulator"),
    "xros": Platform("xros", "visionOS", "xros", 11),
    "xrsimulator": Platform("xrsimulator", "visionOS", "xros", 12, "-simulator"),
    "watchos": Platform("watchos", "watchOS", "watchos", 4),
    "watchsimulator": Platform("watchsimulator", "watchOS", "watchos", 9, "-simulator"),
}
TARGETS = {
    "osx-arm64": ("macosx", "arm64", "11.0"),
    "osx-x64": ("macosx", "x86_64", "10.5"),
    "ios-arm64": ("iphoneos", "arm64", "7.0"),
    "iossimulator-arm64": ("iphonesimulator", "arm64", "14.0"),
    "iossimulator-x64": ("iphonesimulator", "x86_64", "7.0"),
    "maccatalyst-x64": ("iosmac", "x86_64", "13.1"),
    "maccatalyst-arm64": ("iosmac", "arm64", "14.0"),
    "tvos-arm64": ("appletvos", "arm64", "9.0"),
    "tvossimulator-arm64": ("appletvsimulator", "arm64", "14.0"),
    "tvossimulator-x64": ("appletvsimulator", "x86_64", "9.0"),
    "visionos-arm64": ("xros", "arm64", "1.0"),
    "visionossimulator-arm64": ("xrsimulator", "arm64", "1.0"),
    "watchos-arm64_32": ("watchos", "arm64_32", "5.0"),
    "watchos-arm64": ("watchos", "arm64", "26.0"),
    "watchossimulator-arm64": ("watchsimulator", "arm64", "7.0"),
    "watchossimulator-x64": ("watchsimulator", "x86_64", "2.0"),
}
# Keep historical targets separate from the full .NET CMake platform list.
HISTORICAL = {
    "ios-armv6": ("iphoneos", "armv6", "3.0"),
    "ios-arm": ("iphoneos", "armv7", "3.0"),
    "osx-x86": ("macosx", "i386", "10.7"),
    "watchos-armv7k": ("watchos", "armv7k", "2.0"),
    "watchossimulator-x86": ("watchsimulator", "i386", "2.0"),
}
ALL_TARGETS = {**TARGETS, **HISTORICAL}
LIBS = tuple(name[3:-2] for name in APPLE if name != "libaotminipal.a")


def version(text):
    require(re.fullmatch(r"[0-9]+\.[0-9]+(?:\.[0-9]+)?", text), f"Invalid Apple version {text!r}")
    return (tuple(map(int, text.split("."))) + (0,))[:3]


def xcrun_args(sdk):
    # Standalone SDKs supply their own headers and metadata. Only ask the
    # active toolchain for its tools, without resolving a registered SDK.
    return ["xcrun", "--sdk", sdk] if sdk else ["xcrun"]


def xcrun(sdk, *command):
    return subprocess.check_output([*xcrun_args(sdk), *command], text=True).strip()


def sdk_info(rid, options):
    name, arch, floor = ALL_TARGETS[rid]
    platform = PLATFORMS[name]
    sdk = platform.sdk + options.sdk
    minimum = options.min_os
    # Keep a versioned SDK symlink intact. CMake uses the SDK directory
    # name for platform detection. Verify its contents independently below.
    root = options.sysroot.absolute() if options.sysroot else Path(xcrun(sdk, "--show-sdk-path"))
    require(root.is_dir(), f"Missing SDK directory: {root}")
    settings = root / "SDKSettings.json"
    metadata = (json.loads(settings.read_bytes()) if settings.is_file() else
                plistlib.loads((root / "SDKSettings.plist").read_bytes()))
    actual = metadata["Version"]
    require(metadata["CanonicalName"] == platform.sdk + actual, f"Expected a {platform.sdk} SDK at {root}")
    require(not options.sdk or version(options.sdk) == version(actual), f"{sdk} resolved to SDK {actual}")
    targets = metadata.get("SupportedTargets", {})
    require(name in targets or not targets and name != "iosmac", f"{root.name} lacks the {name} platform")
    target = targets.get(name, {})
    require(int(target.get("BuildVersionPlatformID", platform.mach)) == platform.mach,
            f"Wrong Mach-O platform for {name} in {root}")
    # The SDK is selected by its macOS version, but a Catalyst object's
    # LC_BUILD_VERSION uses the iOSMac version (e.g. macOS 14.0 -> 17.0).
    if name == "iosmac":
        actual = metadata.get("VersionMap", {}).get("macOS_iOSMac", {}).get(actual, actual)
    supported = arch in target.get("Archs", [arch])
    sdk_floor = target.get("MinimumDeploymentTarget", floor)
    if options.minimal:
        # SecRandomCopyBytes requires macOS 10.7, posix_memalign needs iOS 3.
        if name == "macosx" or platform.system == "iOS":
            floor = max(floor, "10.7" if name == "macosx" else "3.0", key=version)
        if options.with_io and name == "iphoneos":
            # minipal/thread.c needs pthread_setname_np even on SDKs where
            # the thread ID has to be read via Mach.
            floor = max(floor, "3.2", key=version)
        limit = {"ios-armv6": "5.0", "ios-arm": "11.0", "osx-x86": "10.15",
                 "watchos-armv7k": "9.0"}.get(rid)
        require(not limit or version(minimum) < version(limit), f"Unsupported {rid} deployment {minimum}")
        if not supported or version(minimum) < version(sdk_floor):
            print(f"Warning: {root.name} does not advertise {arch} at {minimum}. "
                  "A compatible SDK is required to link.", flush=True)
    else:
        require(supported, f"{sdk} does not support {arch}")
        floor = max(floor, sdk_floor, key=version)
    require(version(floor) <= version(minimum) <= version(actual),
            f"{rid} with {name}{actual} requires --min-os between {floor} and {actual}")
    return root, actual


def unpack(archive, root):
    prefix = "runtime-" + LOCK["runtimeCommit"] + "/"
    dirs = ("eng/native/", "src/native/libs/", "src/native/minipal/",
            "src/native/inc/", "src/native/external/")
    with archive.open("rb") as stream:
        digest = hashlib.sha256()
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
        require(digest.hexdigest() == ARCHIVE, f"Unexpected dotnet/runtime archive. Expected SHA-256 {ARCHIVE}")
        stream.seek(0)
        with tarfile.open(fileobj=stream, mode="r|gz") as tar:
            for item in tar:
                if not item.isfile() or not item.name.startswith(prefix):
                    continue
                name = item.name[len(prefix):]
                if name not in NOTICES and not name.startswith(dirs):
                    continue
                require(".." not in name.split("/") and "\\" not in name, name)
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                with tar.extractfile(item) as src, path.open("xb") as dest:
                    shutil.copyfileobj(src, dest)
                if name.endswith(".sh") and item.mode & 0o100:
                    path.chmod(0o700)


def check_versions(sdk, path, minimum, actual, target, arch):
    # Native-only output may be consumed before External seal. Reject a
    # mismatched Swift object even if no application references its symbols.
    require(xcrun(sdk, "lipo", "-archs", path) == arch, f"Wrong PAL architecture in {path}, need {arch}")
    # lipo may report only the last CPU of an unindexed archive. Check
    # every member's Mach magic, CPU and subtype, including arm64_32.
    output = xcrun(sdk, "otool", "-hl", path)
    objects = sum(not m.startswith("__.SYMDEF") for m in xcrun(sdk, "ar", "-t", path).splitlines())
    magic = "0xfeedfacf" if arch in ("arm64", "x86_64") else "0xfeedface"
    headers = re.findall(rf"^ *{magic} +(\d+) +(\d+) +0x[0-9a-f]+ +1 +", output, re.MULTILINE)
    require(len(headers) == objects and len(set(headers)) == 1,
            f"Expected {objects} matching Mach-O objects for {arch} in {path}")
    platforms = re.findall(r"^ +platform (\d+)$", output, re.MULTILINE)
    legacy = re.findall(r"^ +cmd LC_VERSION_MIN_(\w+)$", output, re.MULTILINE)
    old = {"macos": "MACOSX", "ios": "IPHONEOS", "watchos": "WATCHOS", "tvos": "TVOS"}
    # Legacy commands distinguish simulators by Intel CPU. They cannot
    # represent Catalyst, visionOS or an Apple Silicon simulator.
    if legacy:
        require(target.suffix != "-macabi" and set(legacy) == {old.get(target.os)} and
                (target.os == "macos" or bool(target.suffix) == (arch in ("i386", "x86_64"))),
                f"Incompatible legacy platform commands in {path}")
    require(len(platforms) + len(legacy) == objects and all(int(x) == target.mach for x in platforms),
            f"Expected Mach-O platform {target.mach} in {path}, got {sorted(set(platforms))}")
    for field, expected in (("minos|version", minimum), ("sdk", actual)):
        values = re.findall(rf"^ +(?:{field}) (\S+)$", output, re.MULTILINE)
        require(len(values) == objects and all(version(x) == version(expected) for x in values),
                f"Expected {field} {expected} for every object in {path}, got {sorted(set(values))}")
    print(f"PASS {path.name} ({objects} objects, {arch}, platform {target.mach}, "
          f"minimum {minimum}, SDK {actual})", flush=True)


def check_link(target, arch, root, minimum, archives, work, sdk, *, minimal_crypto=False):
    # A static archive alone does not validate its dependencies. In particular
    # check that Swift, GSS (where available) and the C PAL all link together.
    command = [*xcrun_args(sdk), "clang", "-target", target.triple(arch, minimum), "-isysroot", root,
               *shlex.split(os.environ.get("LDFLAGS", "")), "-Wl,-fatal_warnings"]
    for path in archives:
        command.extend(["-Xlinker", "-force_load", "-Xlinker", path])
    names = {path.name for path in archives}
    frameworks = ["Foundation", "CoreFoundation", "Security"]
    if "libSystem.Security.Cryptography.Native.Apple.a" in names and not minimal_crypto:
        if target.suffix == "-macabi":
            command.extend(["-F" + str(root / "System/iOSSupport/System/Library/Frameworks"),
                            "-L" + str(root / "System/iOSSupport/usr/lib/swift")])
        frameworks.extend(["Network", "CryptoKit"])
        command.extend(["-L" + str(root / "usr/lib/swift"), "-lswiftCore", "-lswiftFoundation"])
    if "libSystem.Globalization.Native.a" in names:
        command.append("-licucore")
    if "libSystem.Net.Security.Native.a" in names:
        frameworks.append("GSS")
    for name in frameworks:
        command.extend(["-framework", name])
    subprocess.run([*command, "-x", "c", "-", "-o", work / "check-pal"],
                   input=b"int main(void) { return 0; }\n", check=True)
    print(f"PASS force-load link for {target.triple(arch, minimum)}", flush=True)


def build_full(rid, options, source, work, root):
    name, arch, _ = TARGETS[rid]
    target = PLATFORMS[name]
    sdk = None if options.sysroot else target.sdk + options.sdk
    # The upstream project does not provide Net.Security on platforms
    # without GSS. No archive from a different platform may stand in for it.
    libs = [lib for lib in LIBS
            if lib != "System.Net.Security.Native" or target.system not in ("tvOS", "watchOS")]
    env = dict(os.environ, TARGET_BUILD_ARCH=rid.split("-")[1],
               __CMakeBinDir=str(work / "install"), CMAKE_BUILD_PARALLEL_LEVEL="1")
    command = ["cmake", "-S", HERE, "-B", work, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
               f"-DWINDAOT_RUNTIME={source}", "-DCMAKE_C_COMPILER=" + xcrun(sdk, "--find", "clang"),
               f"-DCMAKE_OSX_SYSROOT={root}", f"-DCMAKE_OSX_ARCHITECTURES={arch}",
               f"-DCMAKE_OSX_DEPLOYMENT_TARGET={options.min_os}"]
    if name == "macosx":
        if options.icu_include:
            command += ["-DUCURR_H=" + ";".join(str(path.resolve()) for path in options.icu_include)]
        if arch != platform.machine():
            command += ["-DCMAKE_SYSTEM_NAME=Darwin", f"-DCMAKE_SYSTEM_PROCESSOR={arch}",
                        "-C", source / "eng/native/tryrun.cmake"]
    else:
        command += [f"-DCMAKE_SYSTEM_NAME={target.system}", "-C", source / "eng/native/tryrun_ios_tvos.cmake"]
        if target.system in ("visionOS", "watchOS") or name == "iosmac":
            command += ["-DWINDAOT_TRIPLE=" + target.triple(arch, options.min_os)]
        if name == "iosmac":
            command += ["-DCMAKE_SYSTEM_VARIANT=maccatalyst"]
    print(f"Building {rid} with {root.name} for {options.min_os}", flush=True)
    subprocess.run(command, env=env, check=True)
    subprocess.run(["cmake", "--build", work, "--parallel", "1", "--target", "aotminipal",
                    *(lib + "-Static" for lib in libs)], env=env, check=True)
    return [work / "minipal/libaotminipal.a", *(work / "libs" / lib / f"lib{lib}.a" for lib in libs)]


def build(rid, options, source, target, root, actual):
    name, arch, _ = ALL_TARGETS[rid]
    profile = PLATFORMS[name]
    sdk = None if options.sysroot else profile.sdk + options.sdk
    work = source.parent / rid
    native = target if options.native_only else target / "native"
    if options.minimal:
        have_buf = profile.system != "iOS" or version(options.min_os) >= version("4.3")
        archives = minimal.build(source, work, root, profile, arch, options.min_os, have_buf,
                                 xcrun_args(sdk), actual, options.with_io, options.with_crypto)
    else:
        archives = build_full(rid, options, source, work, root)
    if not options.minimal or options.with_io or options.with_crypto:
        check_link(profile, arch, root, options.min_os, archives, work, sdk, minimal_crypto=options.with_crypto)
    # A source BCL can initially have no native directory. Replace the
    # complete set in the temporary stage; never keep a stale optional PAL.
    native.mkdir(parents=True, exist_ok=True)
    for path in native.iterdir():
        require(path.name in APPLE and path.is_file(), f"Unexpected staged PAL {path}")
        path.unlink()
    for path in archives:
        check_versions(sdk, path, options.min_os, actual, profile, arch)
        if path.name == "libSystem.Native.a":
            imports = {symbol.split("$")[0] for symbol in xcrun(sdk, "nm", "-uj", path).splitlines()}
            forbidden = set()
            if profile.os != "macos":
                forbidden.update(("_fork", "_vfork", "_execve"))
                if name != "iosmac":
                    forbidden.add("_sendfile")
            if options.minimal and options.with_io:
                # Some old SDKs omit availability annotations. Check the
                # actual object imports as well as the configuration probes.
                floors = {"Darwin": ("10.11", "10.12", "10.13"), "iOS": ("9.0", "10.0", "11.0"),
                          "tvOS": ("9.0", "10.0", "11.0"), "watchOS": ("2.0", "3.0", "4.0")}
                if profile.system in floors:
                    connection, clock, times = floors[profile.system]
                    if version(options.min_os) < version(connection):
                        forbidden.update(("_connectx", "_disconnectx"))
                    if version(options.min_os) < version(clock):
                        forbidden.update(("_clock_gettime", "_clock_gettime_nsec_np"))
                    if version(options.min_os) < version(times):
                        forbidden.update(("_utimensat", "_futimens"))
            require(not imports.intersection(forbidden),
                    f"Unsupported Apple imports in {rid}: {sorted(imports.intersection(forbidden))}")
        if options.with_crypto and path.name == "libSystem.Security.Cryptography.Native.Apple.a":
            exports = xcrun(sdk, "nm", "-gjU", path).splitlines()
            methods = {"GetRandomBytes"}
            for prefix, reset in (("Digest", "Reset"), ("Hmac", "Init")):
                methods.update(prefix + s for s in ("OneShot", "Create", "Update", "Final", "Current",
                                                     "Clone", "Free", reset))
            if profile.system != "iOS" or version(options.min_os) >= version("5.0"):
                methods.update(("CryptorCreate", "CryptorUpdate", "CryptorReset", "CryptorFree", "Pbkdf2"))
            require(sorted(s for s in exports if s.startswith("_AppleCryptoNative_")) ==
                    sorted("_AppleCryptoNative_" + s for s in methods), f"Unexpected CommonCrypto exports in {rid}")
            imports = xcrun(sdk, "nm", "-uj", path).splitlines()
            require("_SecRandomCopyBytes" in imports and
                    not any(s.startswith(("_CCRandomGenerateBytes", "_swift", "_$s", "_SecTrust", "_SecKey", "_nw_"))
                            for s in imports), f"Unexpected CommonCrypto dependencies in {rid}")
        if path.name == "libSystem.Net.Security.Native.a":
            exports = xcrun(sdk, "nm", "-gjU", path).splitlines()
            for entry in ("GetNameAttribute", "IsGetNameAttributeSupported"):
                require(exports.count("_NetSecurityNative_" + entry) == 1, f"Expected one {entry} in {rid}")
            if arch == "x86_64":
                imports = xcrun(sdk, "nm", "-uj", path).splitlines()
                require("___gss_krb5_nt_principal_name_oid_desc" in imports,
                        f"Expected the system Kerberos principal name OID in {rid}")
        shutil.copyfile(path, native / path.name)
    if options.native_only:
        return
    for name in NOTICES:
        require((source / name).read_bytes() == (target / "notices" / name).read_bytes(),
                f"Runtime notices differ in {rid}/{name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", required=True, type=Path, help="Pinned dotnet/runtime .tar.gz")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--native-only", action="store_true", help="Write checked archives under <out>/<rid>/")
    mode.add_argument("--bundle", type=Path, help="Locked WindAOT BCL for external pack mode")
    parser.add_argument("--producer", type=Path, help="tools/Bcl/External External.dll (required with --bundle)")
    parser.add_argument("--target", action="append", choices=ALL_TARGETS, required=True)
    parser.add_argument("--min-os", required=True, help="Deployment target such as 12.0")
    parser.add_argument("--sdk", default="", help="Installed SDK version, defaults to Xcode's current SDK")
    parser.add_argument("--minimal", action="store_true",
                        help="Only build the System.Native memory, errno, random and autorelease pool APIs")
    parser.add_argument("--with-io", action="store_true",
                        help="Include I/O, process, user, time and threading APIs, plus networking on capable SDKs")
    parser.add_argument("--with-crypto", action="store_true",
                        help="Add Security RNG, CommonCrypto digests and HMAC to --minimal, plus symmetric cryptors "
                             "and PBKDF2 from iOS 5. No certificates, platform keys or TLS.")
    parser.add_argument("--sysroot", type=Path, help="Standalone Apple SDK root")
    parser.add_argument("--icu-include", type=Path, action="append", help="macOS ICU header root, repeatable")
    parser.add_argument("--out", required=True, type=Path, help="New archive or external pack directory")
    args = parser.parse_args()
    require(sys.platform == "darwin", "Run this tool on macOS with Xcode")
    require(not os.path.lexists(args.out), f"Output already exists: {args.out}")
    require(len(set(args.target)) == len(args.target), "Duplicate target")
    require(bool(args.bundle) == bool(args.producer), "Use --bundle with --producer, or use --native-only")
    if not args.minimal:
        require(not args.with_io, "--with-io requires --minimal")
        require(not args.with_crypto, "--with-crypto requires --minimal")
        require(not set(args.target).intersection(HISTORICAL), "Historical targets require --minimal")
    else:
        require(not args.icu_include, "--minimal does not include globalization")
    version(args.min_os)
    if args.sdk:
        version(args.sdk)
    if args.icu_include and any(rid.startswith("osx-") for rid in args.target):
        for header in ("unicode/ucurr.h", "unicode/ucol.h"):
            require(any((path / header).is_file() for path in args.icu_include),
                    f"Missing {header} in --icu-include directories")
    if args.bundle:
        bundle = read(args.bundle / "windaot-runtime.json")
        require(bundle.get("format") == FORMAT and all(bundle.get(k) == LOCK[k] for k in HEADER),
                "Use a locked WindAOT BCL matching the pinned runtime")
        for rid in args.target:
            require(rid in bundle["targets"], f"Missing {rid} in the input BCL")
    sdks = {rid: sdk_info(rid, args) for rid in args.target}
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".apple-pal-", dir=args.out.parent.resolve()) as directory:
        source, pack = Path(directory) / "runtime", Path(directory) / "pack"
        unpack(args.archive, source)
        output = pack
        if args.bundle:
            producer = ["dotnet", args.producer]
            subprocess.run([*producer, "stage", args.bundle, pack, *args.target], check=True)
            output = pack / "targets"
        for rid in args.target:
            build(rid, args, source, output / rid, *sdks[rid])
        if args.bundle:
            publisher = f"local-dotnet-runtime-{LOCK['runtimeCommit']}-apple-min-{args.min_os}"
            if args.minimal:
                publisher += "-minimal-security-random"
                if args.with_io:
                    publisher += "-io"
                if args.with_crypto:
                    publisher += "-commoncrypto"
            elif any(TARGETS[rid][1] == "x86_64" and
                     (output / rid / "native/libSystem.Net.Security.Native.a").exists() for rid in args.target):
                publisher += "-system-gss-oid"
            subprocess.run([*producer, "seal", pack, publisher, LOCK["version"]], check=True)
            subprocess.run([*producer, "verify", pack], check=True)
        require(not os.path.lexists(args.out), f"Output already exists: {args.out}")
        pack.rename(args.out)
    print("Verified Apple PAL archives" if args.native_only else "Verified external runtime pack", args.out)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as exc:
        raise SystemExit(str(exc))
