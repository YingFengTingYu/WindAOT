"""Run the exported ELF check with r16b GNU and modern LLVM tools. Never execute an image."""
import argparse
import json
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory

from run import ROOT, TARGETS, digest, require, save

CHECK = ROOT / "src/WindAOT/templates/CheckElf.cmake"


def segment(data, kind):
    # Return a program header offset in one of the known little-endian probe files.
    wide = data[4] == 2
    start, = struct.unpack_from("<Q" if wide else "<I", data, 32 if wide else 28)
    size, count = struct.unpack_from("<HH", data, 54 if wide else 42)
    return next(i for i in range(start, start + size * count, size) if struct.unpack_from("<I", data, i)[0] == kind)


def run(source, llvm, out):
    require(not any(out.is_relative_to(p) for p in (ROOT, source)), "Use a fresh independent output directory")
    targets = json.loads((source / "report.json").read_text())["targets"]
    require(set(targets) == set(TARGETS), "Run run.py with all seven targets first")
    out.mkdir(parents=True)
    report = dict(check=digest(CHECK), targets={}, accepted=[], rejected=[])
    with TemporaryDirectory(dir=out) as tmp:
        for abi, (arch, _, width, _) in TARGETS.items():
            folder = source / abi
            original = folder / "libprobe.so"
            api = 16 if width == 4 else 21
            require(targets[abi]["api"] == api and targets[abi]["sha256"] == digest(original),
                    f"Expected the original minimum-API {abi} probe from run.py")
            gnu = Path((folder / "readelf.txt").read_text().strip())
            strip = gnu.with_name(gnu.name.replace("readelf", "strip"))
            stripped = Path(tmp) / f"{abi}.so"
            subprocess.run([strip, "--strip-unneeded", "-o", stripped, original], check=True)
            report["targets"][abi] = dict(sha256=digest(original), stripped=digest(stripped), api=api)
            data = stripped.read_bytes()

            def check(name, reason=None, *, image=stripped, edit=None, cpu=arch, target=abi, level=api, legacy="ON"):
                if edit:
                    offset, replacement = edit
                    image = Path(tmp) / f"{name}.so"
                    require(0 <= offset <= len(data) - len(replacement), "Unexpected probe layout")
                    image.write_bytes(data[:offset] + replacement + data[offset + len(replacement):])
                for kind, reader in (("gnu", gnu), ("llvm", llvm)):
                    label = f"{abi}-{name}-{kind}"
                    result = subprocess.run(["cmake", f"-DWINDAOT_IMAGE={image}", f"-DWINDAOT_READELF={reader}",
                                             "-DWINDAOT_PLATFORM=android", f"-DLEGACY={legacy}", f"-DWINDAOT_CPU={cpu}",
                                             f"-DWINDAOT_ABI={target}", f"-DWINDAOT_MIN_OS={level}", "-P", CHECK],
                                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
                    expected = reason or f"Android {abi}, API {api}, minimum LOAD alignment {16384 if width == 8 else 4096}"
                    require(bool(result.returncode) == bool(reason) and expected in " ".join(result.stdout.split()),
                            f"{label}: expected {expected}, got {result.stdout}")
                    report["rejected" if reason else "accepted"].append(label)

            check("original", image=original)
            check("stripped")
            check("api", "expected exact supported API", level=api + 1)
            if abi == "armeabi":
                check("v7", "architecture mismatch", cpu="arm32", target="armeabi-v7a")
            elif abi == "armeabi-v7a":
                check("hard", "without hard-float arguments", edit=(37, b"\x04"))
                check("profile", "CPU profile", edit=(data.index(b"\x06\x0a\x07A\x08") + 3, b"M"))
                check("neon", "NEON attributes", edit=(data.index(b"\x0a\x03\x0c\x01\x11") + 3, b"\x02"))
            elif abi == "mips":
                check("modern", "architecture mismatch", legacy="OFF")
                check("r2", "ISA, register layout", edit=(39, b"\x70"))
                fp = data.index(bytes.fromhex("0000200101010005")) + 7
                check("soft", "hard-float ABI", edit=(fp, b"\x03"))
                check("endian", "architecture mismatch", edit=(5, b"\x02\x01" + data[7:16] + b"\x00\x03\x00\x08"))
            elif abi == "mips64":
                check("nan", "ISA, register layout", edit=(49, b"\x00"))
                check("width", "architecture mismatch", cpu="mips", target="mips")
            elif abi == "arm64-v8a":
                check("below21", "expected exact supported API", level=19, edit=(data.index(b"Android\0\x15") + 8, b"\x13"))
            elif abi == "x86":
                check("crt", "r16b (4479499)", edit=(data.index(b"4479499\0"), b"0"))
                check("alias", "expected exact supported API", level=20, edit=(data.index(b"Android\0\x10") + 8, b"\x14"))
                # Remove DT_HASH from the visible dynamic table, preserving DT_NEEDED.
                dynamic = segment(data, 2)
                start, = struct.unpack_from("<I", data, dynamic + 4)
                size, = struct.unpack_from("<I", data, dynamic + 16)
                tag = next(i for i in range(start, start + size, 8) if struct.unpack_from("<I", data, i)[0] == 4)
                check("hash", "SysV dynamic hash table", edit=(tag, struct.pack("<I", 21)))  # DT_DEBUG
            elif abi == "x86_64":
                check("4k", "PT_LOAD alignment", edit=(segment(data, 1) + 48, struct.pack("<Q", 4096)))
            print("Checked", abi, flush=True)
    require(report["check"] == digest(CHECK), "CheckElf.cmake changed during testing")
    save(out / "report.json", report)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", required=True, type=Path, help="Output from run.py at default API levels")
    parser.add_argument("--llvm-readelf", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    run(args.input.resolve(), args.llvm_readelf.resolve(), args.out.resolve())
