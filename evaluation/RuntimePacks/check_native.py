"""Compare native BclAbi measurements with the requested RID and executable header."""
import argparse
import json
from pathlib import Path
import struct
import subprocess

from check import digest, require


APPLE = {"osx": 1, "ios": 2, "tvos": 3, "watchos": 4, "maccatalyst": 6,
         "iossimulator": 7, "tvossimulator": 8, "watchossimulator": 9,
         "visionos": 11, "visionossimulator": 12}


def mach_image(handle, header, os_name, cpu, profile, sysroot=None):
    """Verify the single-architecture executable, independently of the PAL archives."""
    magic, machine, subtype, kind, count, size = struct.unpack_from("<6I", header)
    expected = {"x64": (0x1000007, 3), "x86": (7, 3), "arm64": (0x100000c, 0),
                "arm": (12, 9), "armv6": (12, 6), "armv7k": (12, 12), "arm64_32": (0x200000c, 1)}
    require((machine, subtype) == expected[cpu], "Wrong Mach-O CPU or subtype")
    ptr = 8 if machine & 0x1000000 else 4
    require(magic == (0xfeedfacf if ptr == 8 else 0xfeedface) and kind == 2,
            "Expected a thin Mach-O executable")
    start = 32 if ptr == 8 else 28
    require(size <= handle.seek(0, 2) - start, "Truncated Mach-O commands")
    handle.seek(start)
    commands = handle.read(size)
    cursor = 0
    versions = []
    for _ in range(count):
        require(cursor + 8 <= size, "Truncated Mach-O command")
        command, length = struct.unpack_from("<2I", commands, cursor)
        require(8 <= length <= size - cursor and length % ptr == 0, "Invalid Mach-O command")
        if command == 0x32:  # LC_BUILD_VERSION
            require(length >= 24, "Truncated LC_BUILD_VERSION")
            versions.append(struct.unpack_from("<3I", commands, cursor + 8))
        elif command in (0x24, 0x25, 0x2f, 0x30):  # LC_VERSION_MIN_{MACOSX,IPHONEOS,TVOS,WATCHOS}
            require(length == 16, "Invalid Mach-O version command")
            platform = {0x24: 1, 0x25: 2, 0x2f: 3, 0x30: 4}[command]
            if platform != 1 and cpu in ("x86", "x64"):
                platform += 5
            versions.append((platform, *struct.unpack_from("<2I", commands, cursor + 8)))
        cursor += length
    require(cursor == size and len(versions) == 1, "Missing or conflicting Mach-O platform commands")
    platform, minimum, sdk = versions[0]
    require(platform == profile["machPlatform"] == APPLE[os_name]
            and profile["simulator"] == (platform in (7, 8, 9, 12)), "Wrong Mach-O platform")

    def version(value):
        return (value >> 16, value >> 8 & 255, value & 255)

    def requested(text):
        parts = tuple(map(int, text.split(".")))
        return parts + (0,) * (3 - len(parts))

    require(version(minimum) == requested(profile["minOS"]), "Wrong Mach-O deployment target")
    if profile.get("sdkVersion"):
        expected_sdk = profile["sdkVersion"]
        if platform == 6:
            # The command records the Catalyst version, while --apple-sdk
            # selects a macOS SDK. These may have different major versions.
            if sysroot is None:
                sysroot = Path(subprocess.check_output(["xcrun", "--sdk", profile["sdk"], "--show-sdk-path"],
                                                       text=True).strip())
            settings = json.loads((sysroot / "SDKSettings.json").read_bytes())
            require(requested(settings["Version"]) == requested(expected_sdk), "Wrong macOS SDK")
            expected_sdk = settings["VersionMap"]["macOS_iOSMac"][settings["Version"]]
        require(version(sdk) == requested(expected_sdk), "Wrong Mach-O SDK version")
    return machine, ptr, dict(machPlatform=platform, minimum=version(minimum), sdk=version(sdk))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("project", "image", "input", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--rid", required=True)
    parser.add_argument("--sysroot", type=Path, help="Standalone macOS SDK for a Catalyst version map")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--inspect-only", action="store_true", help="Record a header check without executing the program")
    mode.add_argument("--runner", nargs=argparse.REMAINDER, default=[], help="Optional runner command and arguments")
    args = parser.parse_args()
    report = json.loads((args.project / "windaot.json").read_bytes())
    pack, profile = report["runtimePack"], report["targetProfile"]
    require(report["app"] == "BclAbi" and pack["rid"] == profile["runtimeIdentifier"] == args.rid,
            "Wrong input or target")
    before = digest(args.input)
    require(report["assemblies"][0]["Sha256"].lower() == before, "Wrong managed input")
    exe = args.image.resolve(strict=True)
    image = digest(exe)
    os_name, cpu = args.rid.split("-", 1)
    details = {}
    with exe.open("rb") as handle:
        header = handle.read(64)
        if os_name == "win":
            require(header[:2] == b"MZ", "Missing DOS header")
            handle.seek(struct.unpack_from("<I", header, 60)[0])
            signature, machine = struct.unpack("<4sH", handle.read(6))
            require(signature == b"PE\0\0" and machine == {"x64": 0x8664, "x86": 0x14c, "arm64": 0xaa64, "arm": 0x1c4}[cpu],
                    "Wrong PE machine")
            ptr, little = (4 if cpu in ("x86", "arm") else 8), True
            handle.seek(18, 1)
            require(struct.unpack("<H", handle.read(2))[0] == (0x10b if ptr == 4 else 0x20b), "Wrong PE width")
        elif os_name in APPLE:
            machine, ptr, details = mach_image(handle, header, os_name, cpu, profile, args.sysroot)
            little = True
        else:
            require(os_name == "linux" and header[:4] == b"\x7fELF" and header[4] in (1, 2) and header[5] in (1, 2),
                    "Expected a Linux ELF image")
            ptr, little = header[4] * 4, header[5] == 1
            machine = int.from_bytes(header[18:20], "little" if little else "big")
            require(machine == {"x64": 62, "x86": 3, "arm": 40, "armv6": 40, "arm64": 183, "ppc32": 20,
                                "ppc64": 21, "ppc64le": 21, "riscv32": 243, "riscv64": 243, "loongarch64": 258,
                                "s390x": 22, "sparc64": 43, "mips32": 8, "mips32le": 8, "mips64": 8,
                                "mips64le": 8, "armv5": 40, "loongarch32": 258, "sh4": 42}[cpu], "Wrong ELF machine")
            flags = int.from_bytes(header[36:40] if ptr == 4 else header[48:52], "little" if little else "big")
            if cpu in ("mips64", "mips64le"):
                require(ptr == 8 and little == (cpu == "mips64le") and flags & 0xf060 == 0, "Expected MIPS N64")
            elif cpu in ("armv5", "armv6"):
                require(ptr == 4 and little and flags & 0xff000600 == 0x05000200, "Expected ARM EABI5 soft float")
            elif cpu == "loongarch32":
                require(ptr == 4 and little and flags & 7 == 3, "Expected LoongArch ILP32D")
            elif cpu == "sh4":
                require(ptr == 4 and little, "Expected little-endian SH32")
    clong = 4 if os_name == "win" else ptr
    require(profile["pointerBits"] == profile["nFloatBits"] == ptr * 8 and profile["cLongBits"] == clong * 8
            and profile["byteOrder"] == ("little" if little else "big"), "ABI or endianness mismatch")
    lines = []
    if not args.inspect_only:
        execution = subprocess.run([*args.runner, exe], check=True, stdout=subprocess.PIPE, text=True, timeout=60)
        lines = execution.stdout.splitlines()
        require(lines == [f"abi ptr={ptr} long={clong} nfloat={ptr} little={little}", "PASS BCL ABI"],
                f"Unexpected native measurements {lines}")
    require(digest(exe) == image and digest(args.input) == before, "Input changed during execution")
    result = dict(rid=args.rid, machine=machine, input=before, executable=image, emulated=bool(args.runner),
                  origin=pack["origin"], version=pack["version"], coreLibSha256=pack["coreLibSha256"],
                  managedSha256=pack["managedSha256"], output=lines,
                  execution="not-run" if args.inspect_only else "passed", **details)
    args.out.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print("PASS", args.rid, result["origin"], lines[0] if lines else "image only, not executed")


if __name__ == "__main__":
    main()
