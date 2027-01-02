"""Check direct imports of WindAOT Android outputs against the selected LLVM sysroot."""
from argparse import ArgumentParser
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "AndroidHistorical"))
from Imports.verify import Import, TRIPLES, require, resolve, save, unified_catalog, verify


def summarize(report):
    return {
        "sha256": report["sha256"],
        "elf": report["elfCheck"],
        "ndk": report["ndk"],
        "stubs": report["stubs"][report["api"]],
        "strong": len(report["strong"]),
        "weak": len(report["weak"]),
        "unmatchedWeak": [item["name"] for item in report["weak"] if not item["matchedBy"]],
        "dynamicLookup": report["dynamicLookupImports"],
    }


def exercise(ndk, reader):
    # Use actual platform definitions. The requests below never run on a device.
    libs = ["libc.so", "libdl.so"]
    _, levels, _ = unified_catalog(ndk, reader, "x86", 24, libs)
    require(23 in levels, "These regression cases require NDK x86 API 23 and 24")
    new = Import("getifaddrs", "GLOBAL")
    old = resolve(levels, libs, [new], 23)
    require(not old["passed"] and old["strong"][0]["firstExact"] == 24,
            "Expected getifaddrs to require API 24")
    require(resolve(levels, libs, [new], 24)["passed"], "Missing getifaddrs on API 24")
    optional = resolve(levels, libs, [Import(new.name, "WEAK")], 23)
    require(optional["passed"] and not optional["weak"][0]["matchedBy"], "Weak resolution changed")
    for name, version, provider, valid in (
        ("malloc", "LIBC", "libc.so", True),
        ("malloc", "LIBC", "libdl.so", False),
        ("malloc", "LIBC_N", "libc.so", False),
    ):
        actual = resolve(levels, libs, [Import(name, "GLOBAL", version, provider)], 24)
        require(actual["passed"] == valid, f"Unexpected {name}@{version} in {provider}")


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--ndk", required=True, type=Path)
    parser.add_argument("--llvm-readelf", required=True, type=Path)
    parser.add_argument("--api", required=True, type=int)
    parser.add_argument("--image", required=True, action="append", nargs=2, metavar=("ABI", "FILE"))
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--exercise", action="store_true", help="Also check the r27d x86 API boundary")
    args = parser.parse_args()
    ndk, reader = args.ndk.resolve(), args.llvm_readelf.resolve()
    if args.exercise:
        exercise(ndk, reader)
        print("PASS unified NDK resolver cases")
    images = {}
    for abi, name in args.image:
        require(abi in TRIPLES and abi not in images, f"Unknown or repeated ABI: {abi}")
        report = verify(Path(name).resolve(), ndk, reader, abi, args.api, unified=True)
        missing = [row["name"] for row in report["strong"] if not row["matchedBy"]]
        absent = [lib for lib, entry in report["needed"].items() if not entry["present"]]
        require(report["passed"], f"{abi}: missing libraries {absent}, unmatched strong imports {missing}")
        images[abi] = summarize(report)
        print(abi, images[abi]["strong"], "strong matches, unmatched weak", images[abi]["unmatchedWeak"])
    save(args.out, {"api": args.api, "checkSha256": report["checkSha256"],
                    "readerSha256": report["readerSha256"], "images": images})


if __name__ == "__main__":
    main()
