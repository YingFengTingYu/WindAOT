"""Check opt-in Android RISC-V export and validate copies of a real linked ELF."""
import argparse
import json
from pathlib import Path
import struct
import subprocess
from tempfile import TemporaryDirectory


HERE = Path(__file__).resolve().parent
ABI = "riscv64"
RID = "windaot-experimental-android-" + ABI


def check(command, expect=None):
    result = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    output = " ".join(result.stdout.split())
    if expect is None:
        if result.returncode:
            raise RuntimeError(result.stdout)
    elif not result.returncode or expect not in output:
        raise RuntimeError(f"Expected rejection mentioning {expect!r}, got {result.returncode}: {result.stdout}")
    else:
        print("Rejected:", expect)


def selection(tool, assembly, packs, work, mixed):
    driver = (["dotnet"] if tool.suffix == ".dll" else []) + [tool, assembly]
    output = work / "invalid"
    export = [*driver, "--android-project", output]
    abi = ["--abi", ABI]
    pack = ["--runtime-pack", packs]
    cases = [
        (abi, "--runtime-pack"),
        ([*abi, "--min-os", "34"], "--min-os 35"),
        ([*abi, "--target", "arm64"], "--target riscv64"),
        (["--abi", "riscv32"], "Unknown Android ABI"),
        (["--abi", "riscv64,riscv64"], "only once"),
        (["--abi", "x86_64,riscv64", *pack], "common --min-os"),
        ([*abi, "--ndk-version", "16.1.4479499", *pack], "r16b cannot target"),
        ([*abi, "--ndk-version", "26.3.11579264", *pack], "r27 or later"),
        ([*abi, "--target-sdk", "34", *pack], "--min-os <= --target-sdk"),
        ([*abi, "--invariant-globalization", "false", *pack], "globalization PAL"),
        ([*abi, "--runtime-pack", work], "Invalid experimental Android pack"),
        # Without an explicit ABI the four-target default must not select the private pack.
        (pack, "--runtime-pack needs a single Android ABI"),
    ]
    for options, reason in cases:
        check([*export, *options], reason)
        if output.exists():
            raise ValueError("Invalid export created a project")
    check([*driver, "--platform", "android", "--target", ABI, *pack,
           "--invariant-globalization", "true", "--check", "--jobs", "2"])
    out = work / "export"
    abis = ["arm64-v8a", ABI] if mixed else [ABI]
    command = [*driver, "--android-project", out, "--abi", ",".join(abis), *pack,
               "--invariant-globalization", "true", "--jobs", "2"]
    if mixed:
        command.extend(["--min-os", "35"])
    check(command)
    project = json.loads((out / "windaot.json").read_text(encoding="utf-8"))
    ids = ["android-arm64", RID] if mixed else [RID]
    if (project["minSdk"] != 35 or [t["targetProfile"]["abi"] for t in project["targets"]] != abis
            or [t["targetProfile"]["runtimeIdentifier"] for t in project["targets"]] != ids):
        raise ValueError("Wrong ABI list, framework or minSdk")
    for target, rid in zip(project["targets"], ids):
        native = json.loads((out / target["manifest"]).read_text(encoding="utf-8"))
        if (native["runtimePack"]["rid"] != rid or native["targetProfile"] != target["targetProfile"]
                or native["targetProfile"]["minOS"] != "35" or not native["invariantGlobalization"]):
            raise ValueError("Pack selection differs from Android project")
    print("PASS selection", ", ".join(ids))


def validate_elf(cmake, readelf, image, work):
    script = HERE.parents[1] / "src/WindAOT/templates/CheckElf.cmake"
    copy = work / "image.so"
    data = image.read_bytes()

    def inspect(blob, expect=None, abi=ABI, api=35, legacy="OFF"):
        copy.write_bytes(blob)
        check([cmake, f"-DWINDAOT_IMAGE={copy}", f"-DWINDAOT_READELF={readelf}",
               "-DWINDAOT_PLATFORM=android", "-DWINDAOT_CPU=riscv64", "-DWINDAOT_REQUIRE_NODELETE=ON",
               f"-DWINDAOT_ABI={abi}",
               f"-DWINDAOT_MIN_OS={api}", f"-DLEGACY={legacy}", "-P", script], expect)

    inspect(data)
    inspect(data, "ABI mismatch", abi="arm64-v8a")
    inspect(data, "expected exact API 36", api=36)
    inspect(data, "supported Android ET_DYN", legacy="ON")
    # ART may unload an initialized JNI library while a finalizer runs.
    # Clear only DF_1_NODELETE on the ELF64 little-endian test copy.
    headers, = struct.unpack_from("<Q", data, 32)
    size, count = struct.unpack_from("<HH", data, 54)
    dynamic, = (item for i in range(count)
                if (item := struct.unpack_from("<IIQQQQ", data, headers + size * i))[0] == 2)
    flags_at, = (off + 8 for off in range(dynamic[2], dynamic[2] + dynamic[5], 16)
                 if struct.unpack_from("<Q", data, off)[0] == 0x6FFFFFFB)
    unpinned = bytearray(data)
    unpinned[flags_at] &= ~8
    inspect(unpinned, "missing DF_1_NODELETE")
    for flags, why in [(1, "double-float ABI"), (4, "LP64D image"), (21, "LP64D image")]:
        inspect(data[:48] + bytes([flags]) + data[49:], why)
    # Change the attribute in a disposable copy. Do not load the mutated file.
    for tag in (b"v", b"zba", b"zbb", b"zbs", b"zvl128b"):
        token = b"_" + tag + b"1p0"
        if data.count(token) != 1:
            raise ValueError(f"Expected one NDK r27d ELF attribute {token}")
        inspect(data.replace(token, b"_" + tag + b"0p9"), "extension " + tag.decode())
    note = b"Android\0\x23\0\0\0r27d\0"
    if data.count(note) != 1:
        raise ValueError("Expected one NDK r27d API 35 note")
    inspect(data.replace(note, note.replace(b"\x23", b"\x22")), "ELF targets API 34")
    print("PASS ELF", image.name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    driver = commands.add_parser("selection")
    driver.add_argument("tool", type=Path)
    driver.add_argument("assembly", type=Path, help="AndroidRuntime.dll")
    driver.add_argument("packs", type=Path)
    driver.add_argument("--mixed", action="store_true", help="Also resolve the installed android-arm64 pack")
    elf = commands.add_parser("elf")
    elf.add_argument("image", type=Path, help="Unmodified API 35 libwindaot_app.so or libgame.so")
    elf.add_argument("--cmake", default="cmake")
    elf.add_argument("--readelf", default="llvm-readelf")
    args = parser.parse_args()
    with TemporaryDirectory(prefix="rv64-") as tmp:
        if args.command == "selection":
            selection(args.tool.resolve(), args.assembly.resolve(), args.packs.resolve(), Path(tmp), args.mixed)
        else:
            validate_elf(args.cmake, args.readelf, args.image, Path(tmp))


if __name__ == "__main__":
    main()
