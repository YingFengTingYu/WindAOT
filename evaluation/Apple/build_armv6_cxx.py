#!/usr/bin/env python3
"""Build the LLVM 4.0.1 C++ objects needed by BclAbi against a local ARMv6 device SDK."""
import argparse
import os
from pathlib import Path
import plistlib
import re
import subprocess
import tempfile

# Keep these separate from the tool and from the runtime pack. iPhoneOS 4.0
# has the SjLj unwinder, but its libstdc++ predates std::exception_ptr.
LIBCXX = """
    algorithm chrono condition_variable exception future hash ios locale memory
    mutex new stdexcept string system_error thread utility
"""
LIBCXXABI = """
    abort_message cxa_aux_runtime cxa_default_handlers cxa_demangle cxa_exception
    cxa_exception_storage cxa_guard cxa_handlers cxa_new_delete cxa_personality
    cxa_vector cxa_virtual fallback_malloc private_typeinfo
    stdlib_exception stdlib_stdexcept stdlib_typeinfo
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--libcxx", required=True, type=Path, help="Extracted libcxx source tree")
    parser.add_argument("--libcxxabi", required=True, type=Path, help="Extracted libcxxabi source tree")
    parser.add_argument("--sysroot", required=True, type=Path, help="iPhoneOS device SDK")
    parser.add_argument("--min-os", required=True)
    parser.add_argument("--out", required=True, type=Path, help="New static archive")
    args = parser.parse_args()
    sdk = args.sysroot.resolve()
    plist = sdk / "SDKSettings.plist"
    if not plist.is_file():
        parser.error("Expected an extracted legacy device SDK containing SDKSettings.plist")
    settings = plistlib.loads(plist.read_bytes())
    version = settings.get("Version")
    if not version or settings.get("CanonicalName") != "iphoneos" + version:
        parser.error("Expected an iPhoneOS device SDK")
    if not (args.libcxx / "include/thread").is_file() or not (args.libcxxabi / "include/cxxabi.h").is_file():
        parser.error("Provide the extracted libcxx and libcxxabi source trees")
    if not re.fullmatch(r"[0-9]+(?:[.][0-9]+){1,2}", args.min_os):
        parser.error("Expected a numeric deployment version such as 4.0")
    if args.out.exists() or args.out.is_symlink():
        parser.error("Choose a new output path")
    # Pick headers for the SDK's ARM unwinder, never host or simulator headers.
    headers = sorted((sdk / "usr/lib/gcc").glob("arm-apple-darwin*/*/include/unwind.h"))
    if not headers:
        parser.error("Missing the ARM unwind.h from the historical SDK")
    for name in ("libgcc_s.1.dylib", "libSystem.dylib"):
        library = sdk / "usr/lib" / name
        if not library.is_file() or subprocess.run(["xcrun", "lipo", library, "-verify_arch", "armv6"]).returncode:
            parser.error(f"Expected an ARMv6 slice in {library}")

    compiler = ["xcrun", "clang++", "-target", "armv6-apple-ios" + args.min_os,
                "-marm", "-mfpu=vfpv2", "-isysroot", sdk, "-Xclang", "-target-sdk-version=" + version,
                "-nostdinc++", "-isystem", args.libcxx / "include", "-isystem", args.libcxxabi / "include",
                "-idirafter", headers[-1].parent, "-std=gnu++14", "-Oz", "-ffunction-sections", "-fdata-sections"]
    groups = [(args.libcxxabi, LIBCXXABI, ["-D_LIBCXXABI_BUILDING_LIBRARY"]),
              (args.libcxx, LIBCXX, ["-D_LIBCPP_BUILDING_LIBRARY", "-DLIBCXX_BUILDING_LIBCXXABI"])]
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.out.parent) as temp:
        objects = []
        for source, units, flags in groups:
            for unit in units.split():
                obj = Path(temp) / (unit + ".o")
                subprocess.run([*compiler, *flags, "-c", source / "src" / (unit + ".cpp"), "-o", obj], check=True)
                objects.append(obj)
        library = Path(temp) / "libcxx.a"
        subprocess.run(["xcrun", "libtool", "-static", "-arch_only", "armv6", "-o", library, *objects], check=True)
        subprocess.run(["xcrun", "lipo", library, "-verify_arch", "armv6"], check=True)
        os.link(library, args.out)  # Do not overwrite a concurrent build.
    print(f"ARMv6 C++ archive for BclAbi, iOS {args.min_os}, SDK {version}, {args.out}")


if __name__ == "__main__":
    main()
