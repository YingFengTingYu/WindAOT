#!/usr/bin/env python3
"""Compare a Legacy Gradle output to its export and CMake inputs, without running the app.

After assembleRelease or assembleDebug:
    python -B evaluation/AndroidHistorical/Gradle/check.py EXPORT_DIR release
    python -B evaluation/AndroidHistorical/Gradle/check.py EXPORT_DIR debug
"""
import argparse
import hashlib
import json
import struct
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

# ELF EI_CLASS and e_machine. The Gradle task also checks ARM attributes and dynamic exports.
MACHINES = {"armeabi": (1, 40), "armeabi-v7a": (1, 40), "arm64-v8a": (2, 183),
            "x86": (1, 3), "x86_64": (2, 62), "mips": (1, 8), "mips64": (2, 8)}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def check(root, mode):
    meta = json.loads((root / "windaot.json").read_text(encoding="utf-8-sig"))
    require(meta["platform"] == "android" and meta["ndkVersion"] == "16.1.4479499", "Expected a Legacy export")
    library = meta.get("library")
    module, prefix = ("library", "jni") if library else ("app", "lib")
    name = "lib" + (library or "windaot_app") + ".so"
    output = root / "build/outputs"
    package = (output / f"aar/library-{mode}.aar" if library else output / "apk" / mode /
               ("app-debug.apk" if mode == "debug" else "app-release-unsigned.apk"))
    profiles = [target["targetProfile"] for target in meta["targets"]]
    abis = [profile["abi"] for profile in profiles]
    require(abis and len(set(abis)) == len(abis) and set(abis) <= MACHINES.keys(), f"Bad ABI list {abis}")
    src = root / module / "src/main"
    assets = {p.relative_to(src).as_posix(): p for p in (src / "assets").rglob("*") if p.is_file()}
    libs = {}
    for profile in profiles:
        abi = profile["abi"]
        require(int(profile["minOS"]) == meta["minSdk"] and profile["pointerBits"] == 32 * MACHINES[abi][0]
                and profile["byteOrder"] == "little", f"Inconsistent target profile {abi}")
        libs[f"{prefix}/{abi}/{name}"] = root / "build/native" / mode / abi / "lib" / name
        pal = root / "native" / abi / "pal/libSystem.Globalization.Native.so"
        if pal.is_file():
            libs[f"{prefix}/{abi}/{pal.name}"] = pal

    with zipfile.ZipFile(package) as archive:
        entries = set(archive.namelist())
        require(len(entries) == len(archive.infolist()), "Duplicate ZIP entry")
        require({p for p in entries if p.startswith(("lib/", "jni/"))} == libs.keys(), "Wrong native payload")
        require({p for p in entries if p.startswith("assets/")} == assets.keys(), "Wrong asset list")
        if library:
            manifest = ET.fromstring(archive.read("AndroidManifest.xml"))
            require(manifest.get("package") == "org.windaot.library.lib" + library, "Wrong AAR package")
            sdk = manifest.find("uses-sdk")
            require(sdk is not None and sdk.get("{http://schemas.android.com/apk/res/android}minSdkVersion")
                    == str(meta["minSdk"]), "Wrong AAR minimum SDK")
            require(manifest.find("application") is None and "classes.dex" not in entries, "App code in AAR")
        else:
            require({"classes.dex", "AndroidManifest.xml", "resources.arsc"} <= entries, "Incomplete APK")
            require(archive.read("classes.dex").startswith(b"dex\n"), "Invalid DEX")
            resource = "res/raw/windaot_arguments.json"
            raw = archive.read(resource)
            require(raw == (src / resource).read_bytes(), "Changed console arguments resource")
            require(json.loads(raw.decode("utf-8")) == meta.get("arguments", []), "Wrong console arguments")
            # The template signs only debug builds and verifies them with apksigner.
            v1 = any(p.startswith("META-INF/") and p.endswith(".SF") for p in entries)
            if mode == "release" or meta["minSdk"] < 24:
                require(v1 == (mode == "debug"), "Unexpected v1 signature state")
        for entry, source in {**assets, **libs}.items():
            if entry in libs:
                with archive.open(entry) as stream:
                    header = stream.read(20)
                abi = entry.split("/")[1]
                require(header[:4] == b"\x7fELF" and header[5] == 1 and
                        (header[4], *struct.unpack_from("<HH", header, 16)) ==
                        (MACHINES[abi][0], 3, MACHINES[abi][1]), f"Wrong ELF target {entry}")
                require(library or archive.getinfo(entry).compress_type == zipfile.ZIP_STORED, f"Compressed {entry}")
            with archive.open(entry) as stream:
                require(hashlib.file_digest(stream, "sha256").hexdigest() == digest(source), f"Changed {entry}")
    print(f"{digest(package)}  {package} ({len(abis)} ABIs, {len(libs)} libraries, {len(assets)} assets)")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    parser.add_argument("mode", choices=["release", "debug"])
    args = parser.parse_args()
    check(args.project, args.mode)
