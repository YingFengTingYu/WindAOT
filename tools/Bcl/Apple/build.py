"""Rebuild the pinned .NET PAL for an Apple deployment and seal an external BCL."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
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
TARGETS = {
    "osx-arm64": ("macosx", "arm64", "11.0"),
    "osx-x64": ("macosx", "x86_64", "10.5"),
    "ios-arm64": ("iphoneos", "arm64", "7.0"),
    "iossimulator-arm64": ("iphonesimulator", "arm64", "14.0"),
    "iossimulator-x64": ("iphonesimulator", "x86_64", "7.0"),
}
# Keep historical targets separate from the full .NET CMake platform list.
HISTORICAL = {
    "ios-armv6": ("iphoneos", "armv6", "3.0"),
    "ios-arm": ("iphoneos", "armv7", "3.0"),
    "osx-x86": ("macosx", "i386", "10.7"),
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
    sdk = name + options.sdk
    minimum = options.min_os
    # Keep a versioned SDK symlink intact. CMake uses the SDK directory
    # name for platform detection. Verify its contents independently below.
    root = options.sysroot.absolute() if options.sysroot else Path(xcrun(sdk, "--show-sdk-path"))
    require(root.is_dir(), f"Missing SDK directory: {root}")
    settings = root / "SDKSettings.json"
    metadata = (json.loads(settings.read_bytes()) if settings.is_file() else
                plistlib.loads((root / "SDKSettings.plist").read_bytes()))
    actual = metadata["Version"]
    require(metadata["CanonicalName"] == name + actual, f"Expected a {name} SDK at {root}")
    require(not options.sdk or version(options.sdk) == version(actual), f"{sdk} resolved to SDK {actual}")
    target = metadata.get("SupportedTargets", {}).get(name, {})
    supported = arch in target.get("Archs", [arch])
    sdk_floor = target.get("MinimumDeploymentTarget", floor)
    if options.minimal:
        # SecRandomCopyBytes requires macOS 10.7, posix_memalign needs iOS 3.
        floor = max(floor, "10.7" if name == "macosx" else "3.0", key=version)
        if options.with_io and name == "iphoneos":
            # minipal/thread.c calls pthread_threadid_np and pthread_setname_np.
            floor = max(floor, "3.2", key=version)
        limit = {"ios-armv6": "5.0", "ios-arm": "11.0", "osx-x86": "10.15"}.get(rid)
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


def check_versions(sdk, path, minimum, actual):
    # External seal checks every object for platform, CPU/subtype and PAL symbols.
    # Also ensure that Clang and Swift both honored the requested SDK and minimum.
    output = xcrun(sdk, "otool", "-l", path)
    objects = output.count("Load command 0\n")
    require(objects > 0, f"Missing Mach-O objects in {path}")
    for field, expected in (("minos|version", minimum), ("sdk", actual)):
        values = re.findall(rf"^ +(?:{field}) (\S+)$", output, re.MULTILINE)
        require(len(values) == objects and all(version(x) == version(expected) for x in values),
                f"Expected {field} {expected} for every object in {path}, got {sorted(set(values))}")
    print(f"PASS {path.name} ({objects} objects, minimum {minimum}, SDK {actual})", flush=True)


def build_full(rid, options, source, work, root):
    name, arch, _ = TARGETS[rid]
    sdk = name + options.sdk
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
        command += ["-DCMAKE_SYSTEM_NAME=iOS", "-C", source / "eng/native/tryrun_ios_tvos.cmake"]
    print(f"Building {rid} with {root.name} for {options.min_os}", flush=True)
    subprocess.run(command, env=env, check=True)
    subprocess.run(["cmake", "--build", work, "--parallel", "1", "--target", "aotminipal",
                    *(lib + "-Static" for lib in LIBS)], env=env, check=True)
    return [work / "minipal/libaotminipal.a", *(work / "libs" / lib / f"lib{lib}.a" for lib in LIBS)]


def build(rid, options, source, target, root, actual):
    platform_info = ALL_TARGETS[rid]
    name, arch, _ = platform_info
    sdk = None if options.sysroot else name + options.sdk
    work = source.parent / rid
    native = target / "native"
    if options.minimal:
        have_buf = name == "macosx" or version(options.min_os) >= version("4.3")
        archives = minimal.build(source, work, root, platform_info, options.min_os, have_buf,
                                 xcrun_args(sdk), actual, options.with_io)
        # Only the temporary External stage may be changed. Do not leave
        # stock libraries built for a higher deployment in the new pack.
        native.mkdir(exist_ok=True)
        for path in native.iterdir():
            require(path.name in APPLE and path.is_file(), f"Unexpected staged PAL {path}")
            path.unlink()
    else:
        archives = build_full(rid, options, source, work, root)
        require({p.name for p in native.iterdir()} == {p.name for p in archives},
                f"Unexpected PAL set in {rid} bundle")
    for path in archives:
        check_versions(sdk, path, options.min_os, actual)
        if arch == "x86_64" and path.name == "libSystem.Net.Security.Native.a":
            imports = xcrun(sdk, "nm", "-uj", path).splitlines()
            require("___gss_krb5_nt_principal_name_oid_desc" in imports,
                    f"Expected the system Kerberos principal name OID in {rid}")
        shutil.copyfile(path, native / path.name)
    for name in NOTICES:
        require((source / name).read_bytes() == (target / "notices" / name).read_bytes(),
                f"Runtime notices differ in {rid}/{name}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", required=True, type=Path, help="Pinned dotnet/runtime .tar.gz")
    parser.add_argument("--bundle", required=True, type=Path, help="Locked WindAOT BCL")
    parser.add_argument("--producer", required=True, type=Path, help="tools/Bcl/External External.dll")
    parser.add_argument("--target", action="append", choices=ALL_TARGETS, required=True)
    parser.add_argument("--min-os", required=True, help="Deployment target such as 12.0")
    parser.add_argument("--sdk", default="", help="Installed SDK version, defaults to Xcode's current SDK")
    parser.add_argument("--minimal", action="store_true",
                        help="Only build the System.Native memory, errno, random and autorelease pool APIs")
    parser.add_argument("--with-io", action="store_true",
                        help="Include file, console, process and user APIs in the minimal PAL")
    parser.add_argument("--sysroot", type=Path, help="Standalone SDK root for --minimal")
    parser.add_argument("--icu-include", type=Path, action="append", help="macOS ICU header root, repeatable")
    parser.add_argument("--out", required=True, type=Path, help="New external pack directory")
    args = parser.parse_args()
    require(sys.platform == "darwin", "Run this tool on macOS with Xcode")
    require(not os.path.lexists(args.out), f"Output already exists: {args.out}")
    require(len(set(args.target)) == len(args.target), "Duplicate target")
    if not args.minimal:
        require(not args.with_io, "--with-io requires --minimal")
        require(not args.sysroot and not set(args.target).intersection(HISTORICAL),
                "Historical targets and --sysroot require --minimal")
    else:
        require(not args.icu_include, "--minimal does not include globalization")
    version(args.min_os)
    if args.sdk:
        version(args.sdk)
    if args.icu_include and any(rid.startswith("osx-") for rid in args.target):
        for header in ("unicode/ucurr.h", "unicode/ucol.h"):
            require(any((path / header).is_file() for path in args.icu_include),
                    f"Missing {header} in --icu-include directories")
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
        producer = ["dotnet", args.producer]
        subprocess.run([*producer, "stage", args.bundle, pack, *args.target], check=True)
        for rid in args.target:
            build(rid, args, source, pack / "targets" / rid, *sdks[rid])
        publisher = f"local-dotnet-runtime-{LOCK['runtimeCommit']}-apple-min-{args.min_os}"
        if args.minimal:
            publisher += "-minimal-security-random"
            if args.with_io:
                publisher += "-io"
        elif any(TARGETS[rid][1] == "x86_64" for rid in args.target):
            publisher += "-system-gss-oid"
        subprocess.run([*producer, "seal", pack, publisher, LOCK["version"]], check=True)
        subprocess.run([*producer, "verify", pack], check=True)
        require(not os.path.lexists(args.out), f"Output already exists: {args.out}")
        pack.rename(args.out)
    print("Verified external runtime pack", args.out)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as exc:
        raise SystemExit(str(exc))
