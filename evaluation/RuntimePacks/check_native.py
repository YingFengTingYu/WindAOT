"""Compare native BclAbi measurements with the requested RID and executable header."""
import argparse
import json
from pathlib import Path
import struct
import subprocess

from check import digest, require


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("project", "image", "input", "out"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--rid", required=True)
    parser.add_argument("--runner", nargs=argparse.REMAINDER, default=[], help="Optional QEMU command and arguments")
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
    execution = subprocess.run([*args.runner, exe], check=True, stdout=subprocess.PIPE, text=True, timeout=60)
    lines = execution.stdout.splitlines()
    require(lines == [f"abi ptr={ptr} long={clong} nfloat={ptr} little={little}", "PASS BCL ABI"],
            f"Unexpected native measurements {lines}")
    require(digest(exe) == image and digest(args.input) == before, "Input changed during execution")
    result = dict(rid=args.rid, machine=machine, input=before, executable=image, emulated=bool(args.runner),
                  origin=pack["origin"], version=pack["version"], coreLibSha256=pack["coreLibSha256"],
                  managedSha256=pack["managedSha256"], output=lines)
    args.out.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print("PASS", args.rid, result["origin"], lines[0])


if __name__ == "__main__":
    main()
