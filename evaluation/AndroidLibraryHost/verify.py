"""Check the invariant Game AAR and its consumer APK before running on Android."""
import argparse
import hashlib
import struct
import subprocess
import tempfile
from pathlib import Path
from xml.etree import ElementTree
from zipfile import ZipFile


ARCH = {"armeabi-v7a": (1, 40), "arm64-v8a": (2, 183), "x86": (1, 3), "x86_64": (2, 62),
        "riscv64": (2, 243)}
EXPORTS = {
    "game": {"windaot_runtime_init", "game_event"},
    "host": {"ANativeActivity_onCreate", "Java_org_windaot_libraryhost_MainActivity_dispatch"},
}


def check(path, abi, name, data, nm):
    if (data[:4] != b"\x7fELF" or data[5] != 1 or
            (data[4], struct.unpack_from("<H", data, 18)[0]) != ARCH[abi]):
        raise ValueError(f"{abi}: invalid ELF for {name}")
    if abi == "riscv64" and struct.unpack_from("<I", data, 48)[0] != 5:
        raise ValueError(f"{abi}: expected LP64D and RVC for {name}")
    path.write_bytes(data)
    listing = subprocess.check_output([nm, "--dynamic", "--defined-only", path], text=True)
    symbols = {line.split()[-1] for line in listing.splitlines() if line.strip()}
    if missing := EXPORTS[name] - symbols:
        raise ValueError(f"{abi}: {name} missing {sorted(missing)}")
    if name == "game" and symbols != EXPORTS[name]:
        raise ValueError(f"{abi}: unexpected library exports {sorted(symbols - EXPORTS[name])}")
    print(abi, name, hashlib.sha256(data).hexdigest())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("aar")
    parser.add_argument("apk")
    parser.add_argument("abis", help="Comma-separated ABIs passed to WindAOT")
    parser.add_argument("--nm", default="llvm-nm")
    args = parser.parse_args()
    abis = args.abis.split(",")
    if not set(abis) <= ARCH.keys() or len(set(abis)) != len(abis):
        parser.error(f"Choose distinct ABIs from {list(ARCH)}")
    with ZipFile(args.aar) as aar, ZipFile(args.apk) as apk, tempfile.TemporaryDirectory() as tmp:
        manifest = ElementTree.fromstring(aar.read("AndroidManifest.xml"))
        if any(element.tag != "uses-sdk" for element in manifest):
            raise ValueError("Unexpected application or capability in library manifest")
        for archive, prefix, names in ((aar, "jni", ["game"]), (apk, "lib", EXPORTS)):
            paths = sorted(path for path in archive.namelist() if path.endswith(".so"))
            expected = sorted(f"{prefix}/{abi}/lib{name}.so" for abi in abis for name in names)
            if paths != expected:
                raise ValueError(f"Unexpected native libraries in {archive.filename}: {paths}")
        for abi in abis:
            if aar.read(f"jni/{abi}/libgame.so") != apk.read(f"lib/{abi}/libgame.so"):
                raise ValueError(f"{abi}: game changed during packaging")
            for name in EXPORTS:
                data = apk.read(f"lib/{abi}/lib{name}.so")
                check(Path(tmp) / "probe.so", abi, name, data, args.nm)


if __name__ == "__main__":
    main()
