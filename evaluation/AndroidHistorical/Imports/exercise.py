"""Read the seven existing Toolchain probes and exercise the resolver with actual ARM stubs."""
import argparse
import json
from pathlib import Path

from verify import Import, ROOT, TARGETS, catalog, require, resolve, save, verify


def run(source, ndk, reader, out):
    require(not any(out.is_relative_to(p) for p in (ROOT, source, ndk)), "Use an independent output directory")
    out.mkdir(parents=True)
    original = json.loads((source / "report.json").read_text())["targets"]
    for abi, (_, _, width, _) in TARGETS.items():
        api = 16 if width == 4 else 21
        image = source / abi / "libprobe.so"
        report = verify(image, ndk, reader, abi, api)
        save(out / f"{abi}.json", report)
        require(report["sha256"] == original[abi]["sha256"] and report["passed"], f"{abi} failed")
        require(any(row["name"] == "pthread_create" and row["matchedBy"] == ["libc.so"]
                    for row in report["weak"]), f"Expected weak pthread_create in {abi}")
        if abi == "armeabi":
            providers = {s["name"]: s["provider"] for s in report["strong"] if s["version"] == "LIBC"}
            require(providers["malloc"] == "libc.so" and providers["dladdr"] == "libdl.so",
                    "Merged distinct LIBC providers")
        print(abi, "strong", len(report["strong"]), "weak", len(report["weak"]), flush=True)

    # Synthetic requests only. Keep the inputs and all real symbol definitions unchanged.
    base = ["libc.so", "libdl.so"]
    media = [*base, "libmediandk.so"]
    levels, _ = catalog(ndk, reader, "armeabi", 16, media)
    cases = {}

    def expect(label, items, passed, needed=base, api=16):
        result = resolve(levels, needed, items, api)
        require(result["passed"] == passed, f"Unexpected {label}: {result}")
        cases[label] = result
        return result

    new = Import("getifaddrs", "GLOBAL", "LIBC_N", "libc.so")
    later = expect("later", [new], False)["strong"][0]
    require(later["status"] == "later-stub" and later["firstExact"] == 24, "Wrong getifaddrs floor")
    expect("available", [new], True, api=24)
    weak = expect("weak", [Import("getifaddrs", "WEAK")], True)["weak"][0]
    require(weak["status"] == "later-stub" and weak["firstExact"] == 24, "Weak import lost")
    missing = expect("needed", [], False, media)
    require(missing["needed"]["libmediandk.so"]["firstSeen"] == 21, "Wrong media library floor")
    expect("unknown", [], False, [*base, "libapplication.so"])
    expect("provider", [Import("dladdr", "GLOBAL", "LIBC", "libc.so")], False)
    version = expect("version", [Import("__aeabi_memcpy", "GLOBAL", "LIBC_N", "libc.so")], False)["strong"][0]
    # The complete Windows r16b archive includes API 14 and 15 stubs too.
    # __aeabi_memcpy is already present there without a version.
    require(version["status"] == "version-mismatch" and version["firstDefault"] == min(levels)
            and version["firstExact"] == 24, "Unversioned and versioned exports conflated")
    expect("unversioned", [Import("__aeabi_memcpy", "GLOBAL")], True)
    expect("no-provider", [Import("__android_log_write", "GLOBAL")], False)
    dynamic = expect("dynamic", [Import(name, "GLOBAL") for name in ("dlopen", "dlsym")], True)
    require(dynamic["dynamicLookupImports"] == ["dlopen", "dlsym"], "Dynamic lookups not flagged")
    save(out / "resolver-cases.json", cases)
    print(len(cases), "resolver cases passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--ndk", required=True, type=Path)
    parser.add_argument("--llvm-readelf", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    run(args.input.resolve(), args.ndk.resolve(), args.llvm_readelf.resolve(), args.out.resolve())
