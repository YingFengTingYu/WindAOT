"""Compare the packaged JNI libraries byte-for-byte with check.py's outputs."""

import argparse
import hashlib
import json
from pathlib import Path
import zipfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="check.py output directory")
    parser.add_argument("apk", type=Path)
    args = parser.parse_args()
    report = json.loads((args.output / "report.json").read_text(encoding="utf-8"))
    source = Path(__file__).resolve().parent.parent / "JniProbe.java"
    if hashlib.sha256(source.read_bytes()).hexdigest() != report["sources"]["JniProbe.java"]:
        raise SystemExit("JniProbe.java changed since the native check")

    abis = ("arm64-v8a", "armeabi-v7a", "x86", "x86_64")
    with zipfile.ZipFile(args.apk) as apk:
        members = sorted(n for n in apk.namelist() if n.endswith(".so"))
        if members != sorted(f"lib/{abi}/libprobe.so" for abi in abis):
            raise SystemExit(f"Unexpected APK libraries: {members}")
        for abi in abis:
            source_bytes = (args.output / f"libprobe-{abi}.so").read_bytes()
            digest = hashlib.sha256(source_bytes).hexdigest()
            if digest != report["linked"][abi]["sha256"] or apk.read(f"lib/{abi}/libprobe.so") != source_bytes:
                raise SystemExit(f"{abi}: changed JNI library")
            print(abi, digest)
    print("APK", hashlib.sha256(args.apk.read_bytes()).hexdigest())


if __name__ == "__main__":
    main()
