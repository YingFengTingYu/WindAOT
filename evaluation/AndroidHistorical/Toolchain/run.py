"""Check the r16b legacy toolchain contract without running a device or building WindAOT."""
import argparse
import os
from pathlib import Path
import re
import struct
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE.parent))
from check import digest, require, save

# CPU, Architecture value, pointer bytes, ELF machine
TARGETS = {
    "armeabi-v7a": ("arm32", 2, 4, 40),
    "arm64-v8a": ("arm64", 3, 8, 183),
    "x86": ("x86", 0, 4, 3),
    "x86_64": ("x64", 1, 8, 62),
    "armeabi": ("armv5", 100, 4, 40),
    "mips": ("mips", 101, 4, 8),
    "mips64": ("mips64", 102, 8, 8),
}


def inspect(folder, abi, api):
    cpu, code, width, machine = TARGETS[abi]
    image = folder / "libprobe.so"
    header = image.read_bytes()[:64]
    require(header[:6] == b"\x7fELF" + bytes((width // 4, 1)), "Wrong class or endianness")
    require(struct.unpack_from("<HH", header, 16) == (3, machine), "Wrong ELF type or target")
    flags = struct.unpack_from("<I", header, 36 if width == 4 else 48)[0]
    reader = (folder / "readelf.txt").read_text()
    text = subprocess.check_output([reader, "-W", "-h", "-l", "-d", "-A", "--dyn-syms",
                                    "-x", ".note.android.ident", "-x", ".windabi", image],
                                   text=True, env={**os.environ, "LC_ALL": "C"})
    (folder / "elf.txt").write_text(text)

    def section(name):
        block = text.split("Hex dump of section '" + name + "':")[1].split("\n\n")[0]
        return bytes.fromhex(" ".join(re.findall(r"^\s*0x[0-9a-f]+\s+((?:[0-9a-f]{8}\s+){1,4})", block, re.M)))

    require(section(".windabi") == bytes([code, api, width, 1]), "Wrong compiled runtime profile")
    note = section(".note.android.ident")
    require(note[12:24] == b"Android\0" + struct.pack("<I", api) and
            note[24:29] == b"r16b\0" and note[88:96] == b"4479499\0", "Incorrect NDK CRT or API")
    if machine == 40:
        tag = "v5TE" if cpu == "armv5" else "v7"
        require(flags & 0xff000600 == 0x05000200 and "Tag_CPU_arch: " + tag in text, "Wrong ARM ABI")
        require(("Tag_Advanced_SIMD_arch: NEON" in text) == (cpu == "arm32"), "Wrong NEON baseline")
    if machine == 8:
        expected = 0x50001000 if width == 4 else 0xa0000400
        require(flags & 0xf000f420 == expected and "FP ABI: Hard float" in text, "Wrong MIPS ABI")
    needed = re.findall(r"\(NEEDED\).*?\[(.*?)\]", text)
    require("libc.so" in needed and set(needed) <= {"libdl.so", "libm.so", "libc.so"}, str(needed))
    require(re.search(r"GLOBAL\s+DEFAULT\s+\d+\s+Java_org_windaot_Probe_increment\b", text), "Missing JNI export")
    require(not re.search(r"TEXTREL|GLIBC_|UND\s+__atomic_", text), "Relocation or dependency mismatch")
    require((".ARM.exidx" if machine == 40 else ".eh_frame") in text, "No unwind section")
    loads = [line.split() for line in text.splitlines() if line.lstrip().startswith("LOAD ")]
    alignment = min(int(line[-1], 16) for line in loads)
    require(alignment >= (16384 if width == 8 else 4096), "Page alignment")
    return dict(api=api, architectureCode=code, sha256=digest(image), needed=needed, flags=hex(flags),
                alignment=alignment, attributes=[line.strip() for line in text.splitlines()
                if "FP ABI:" in line or "Tag_CPU_arch:" in line or "Tag_FP_arch:" in line])


def run(ndk, out, abis, level, negative):
    require(not any(out.is_relative_to(p) for p in (ROOT, ndk)), "Use a fresh independent output directory")
    out.mkdir(parents=True)
    script = ROOT / "src/WindAOT/templates/AndroidLegacy.cmake"
    report = dict(module=digest(script), targets={}, rejected=[])

    def configure(label, abi, api, *options, reject=None):
        folder = out / label
        cmd = ["cmake", "-S", HERE, "-B", folder, "-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release",
               f"-DCMAKE_TOOLCHAIN_FILE={ndk}/build/cmake/android.toolchain.cmake",
               "-DANDROID_STL=c++_static", f"-DANDROID_ABI={abi}", f"-DANDROID_PLATFORM=android-{api}",
               f"-DPROBE_ABI={abi}", f"-DPROBE_CPU={TARGETS[abi][0]}", f"-DWINDAOT_MIN_OS={api}", *options]
        log = out / (label + ".log")
        result = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        log.write_bytes(result.stdout)
        if reject:
            require(result.returncode != 0 and reject in " ".join(result.stdout.decode(errors="replace").split()),
                    f"Expected rejection '{reject}', see {log}")
            report["rejected"].append(label)
            print("Rejected", label, flush=True)
            return
        require(not result.returncode, f"See {log}")
        with log.open("ab") as stream:
            subprocess.run(["cmake", "--build", folder, "--parallel", "1", "--verbose"],
                           stdout=stream, stderr=subprocess.STDOUT, check=True)
        report["targets"][label] = inspect(folder, abi, api)
        print("Linked", label, api, flush=True)

    for abi in abis:
        minimum = 16 if TARGETS[abi][2] == 4 else 21
        configure(abi, abi, minimum if level is None else level)
    if negative:
        configure("wrong-abi", "x86", 16, "-DPROBE_ABI=mips", reject="requires ANDROID_ABI=mips")
        configure("wrong-cpu", "x86", 16, "-DPROBE_CPU=x64", reject="requires x86 with 4-byte pointers")
        configure("alias20", "x86", 20, reject="needs exact API 20")
        configure("alias25", "x86_64", 25, reject="needs exact API 25")
        configure("below64", "arm64-v8a", 19, reject="needs exact API 19")
        configure("no-neon", "armeabi-v7a", 16, "-DANDROID_ARM_NEON=OFF", reject="ANDROID_ARM_NEON=ON")
        configure("thumb", "armeabi", 16, "-DANDROID_ARM_MODE=thumb", reject="ANDROID_ARM_MODE=arm")
        configure("no-ssse3", "x86", 16, "-DCMAKE_C_FLAGS=-mno-ssse3", reject="Cannot compile and link")
        configure("avx", "x86_64", 21, "-DCMAKE_CXX_FLAGS=-mavx", reject="Cannot compile and link")
        configure("wrong-api", "x86", 16, "-DCMAKE_CXX_FLAGS=-D__ANDROID_API__=23", reject="Cannot compile and link")
        configure("soft-mips", "mips", 16, "-DCMAKE_C_FLAGS=-msoft-float", reject="Cannot compile and link")
        configure("mips-r2", "mips", 16, "-DCMAKE_CXX_FLAGS=-mips32r2", reject="Cannot compile and link")
        configure("no-exceptions", "x86", 16, "-DANDROID_CPP_FEATURES=rtti", reject="requires exceptions")
    require(report["module"] == digest(script), "CMake module changed during testing")
    save(out / "report.json", report)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ndk", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--abi", nargs="+", choices=TARGETS, default=list(TARGETS))
    parser.add_argument("--api", type=int, help="Default 16 for 32-bit and 21 for 64-bit targets")
    parser.add_argument("--negative", action="store_true")
    args = parser.parse_args()
    run(args.ndk.resolve(), args.out.resolve(), args.abi, args.api, args.negative)
