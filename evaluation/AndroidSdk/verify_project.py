"""Verify an exported SDK project and its optional check report or APK."""
import argparse
import csv
import hashlib
import json
import re
import subprocess
from pathlib import Path
from zipfile import ZipFile


def check(condition, message):
    if not condition:
        raise ValueError(message)


def digest(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def inventory(root):
    sums = {}
    for row in (root / "SHA256SUMS").read_text(encoding="utf-8").splitlines():
        expected, name = row.split("  ", 1)
        file = (root / name).resolve()
        check(file.is_relative_to(root.resolve()) and name not in sums, f"Invalid path {name}")
        with file.open("rb") as f:
            check(digest(f) == expected, f"Checksum mismatch {name}")
        sums[name] = expected
    return sums


def verify_symbols(reader, library, abi, variant, symbols):
    def sections(path):
        result = subprocess.check_output([reader, "-W", "-S", path], text=True)
        return set(re.findall(r"^\s*\[\s*\d+\]\s+(\.\S+)", result, re.MULTILINE))

    present = sections(library)
    unwind = ".ARM.exidx" if abi == "armeabi-v7a" else ".eh_frame"
    check({".dynsym", ".dynstr", unwind} <= present, "Missing dynamic symbols or unwinding")
    keep = variant == "debug" or symbols == "keep"
    if keep:
        check({".debug_info", ".symtab"} <= present, "Missing native debug information")
    else:
        check(".symtab" not in present and not any(n.startswith((".debug_", ".zdebug_")) for n in present),
              "Unstripped release library")
    separate = variant == "release" and symbols == "separate"
    check((".gnu_debuglink" in present) == separate, "Unexpected debug link policy")
    if separate:
        debug = library.parent.parent / "symbols" / (library.name + ".dbg")
        check(debug.is_file() and ".debug_info" in sections(debug), "Missing separate debug information")


def validate(project, source, report=None, apk=None, activity=None, configuration=None,
             reader=None, symbols="strip"):
    inputs = inventory(source)
    files = inventory(project)
    data = json.loads((source / "capture.json").read_text(encoding="utf-8"))
    output = json.loads((project / "windaot.json").read_text(encoding="utf-8"))
    check(data["source"] == "sdk" and output["androidSdk"] == "capture/capture.json", "Expected SDK mode")
    check(output["applicationId"] == data["packageName"] and output["library"] == data["module"]
          and output["managedAssembly"] == data["assembly"], "Application identity mismatch")
    check(output["inputSha256"].lower() == inputs["managed/" + data["assembly"] + ".dll"],
          "Different application image")
    check(output["minSdk"] == data["minSdk"] and output["targetSdk"] == data["targetSdk"]
          and output["compileSdk"] == data["nativeLink"]["compileSdk"], "SDK level mismatch")
    check(output["typeMapEntryAssembly"] == data["typeMapEntryAssembly"], "Wrong type map")
    abi = data["abi"]
    capture = project / "capture"
    payload = inventory(capture)
    check(payload == {n: h for n, h in inputs.items() if not n.startswith("managed/")},
          "Generated host files differ from the captured inputs")
    check(not any(n.lower().endswith(".dll") for n in files), "Managed binary in project")
    native = project / "native" / abi
    generated = native / "generated"
    entries = (generated / "windaot.exports").read_text(encoding="utf-8")
    required = {"JNI_OnLoad", "JNI_OnUnload", "Java_net_dot_jni_nativeaot_JavaInteropRuntime_init"}
    exports = {line.strip()[:-1] for line in entries.splitlines() if line.strip().endswith(";")}
    check(required.issubset(exports), f"Missing exports {required - exports}")
    cmake = (native / "AndroidSdk.cmake").read_text(encoding="utf-8")
    check("DN2CPP_JAVA_MARSHAL ON" in cmake, "Missing Java bridge")
    for path in data["nativeLink"]["objects"] + data["nativeLink"]["archives"]:
        check(cmake.count("/" + path + '"') == 1, f"Missing or repeated host input {path}")
    if report:
        with (report / "s0-bodies.tsv").open(encoding="utf-8-sig") as f:
            methods = {(r["assembly"], r["type"], r["method"]) for r in csv.DictReader(f, delimiter="\t")}
        host = "Microsoft.Android.Runtime.NativeAOT"
        for method in ("JNI_OnLoad", "JNI_OnUnload", "init"):
            check((host, "Microsoft.Android.Runtime.JavaInteropRuntime", method) in methods,
                  f"Missing managed SDK entry {method}")
        if activity:
            for method in (".ctor", "OnCreate"):
                check((data["assembly"], activity, method) in methods, f"Missing {activity}.{method}")
        with (report / "s0-boundaries.tsv").open(encoding="utf-8-sig") as f:
            rows = list(csv.DictReader(f, delimiter="\t"))
        for member in ("JavaMarshal_Initialize", "JavaMarshal_CreateReferenceTrackingHandle",
                       "JavaMarshal_FinishCrossReferenceProcessing"):
            check(any(r["member"] == member and r["kind"] == "intrinsic" for r in rows), member)
        check(not any(r["kind"] == "native-throw" and
                      (r["member"].startswith("JavaMarshal_") or
                       r["member"] == "MarshalNative_GetFunctionPointerForDelegateInternal") for r in rows),
              "An SDK VM call will throw")
        check(not (report / "s0-gaps.tsv").stat().st_size, "Nonempty gap report")
    if apk:
        with ZipFile(apk) as app, ZipFile(source / data["resourcePackage"]) as resources:
            names = app.namelist()
            check(len(set(names)) == len(names) and "classes.dex" in names, "Duplicate entries or missing DEX")
            check(not any(n.endswith(".dll") for n in names), "Managed binary in APK")
            for name in resources.namelist():
                if name.endswith("/") or name.startswith("META-INF/"):
                    continue
                with resources.open(name) as original, app.open(name) as bundled:
                    check(digest(original) == digest(bundled), f"Resource changed {name}")
            variant = configuration or ("debug" if apk.name == "app-debug.apk" else "release")
            check(variant in ("debug", "release"), "Unknown build configuration")
            root = project / "build" / "native"
            library = root / variant / abi / "lib" / data["soname"]
            if variant == "debug" and not library.exists() and not (root / "debug").exists():
                # The original SDK template emitted only a debug build.
                library = root / abi / "lib" / data["soname"]
            check(library.is_file(), f"Missing {variant} library {library}")
            check(not any(n.lower().endswith((".pdb", ".dbg", ".dwo")) for n in names),
                  "External native symbols in APK")
            if reader:
                verify_symbols(reader, library, abi, variant, symbols)
            libraries = [library]
            libraries.extend(capture / item for item in data["nativeLibraries"])
            pal = native / "pal" / "libSystem.Globalization.Native.so"
            if pal.is_file():
                libraries.append(pal)
            expected = {f"lib/{abi}/{file.name}" for file in libraries}
            check({name for name in names if name.startswith("lib/") and not name.endswith("/")} == expected,
                  "Unexpected ABI or native library in APK")
            for file in libraries:
                with app.open(f"lib/{abi}/{file.name}") as bundled, file.open("rb") as compiled:
                    check(digest(compiled) == digest(bundled), f"Wrong library {file.name}")
    print(f"PASS {abi} | {len(files)} project files | {len(payload)} host inputs | "
          f"report={bool(report)} apk={bool(apk)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("capture", type=Path)
    parser.add_argument("project", type=Path)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--apk", type=Path)
    parser.add_argument("--configuration", choices=("debug", "release"),
                        help="Build to compare with a renamed APK (default: release except app-debug.apk)")
    parser.add_argument("--readelf", type=Path, help="NDK llvm-readelf for optional native symbol checks")
    parser.add_argument("--symbols", choices=("strip", "keep", "separate"),
                        help="Expected release symbol policy with --readelf (default: strip)")
    parser.add_argument("--activity", help="Fully qualified managed Activity in the main assembly")
    args = parser.parse_args()
    if (args.readelf and not args.apk) or (args.symbols and not args.readelf):
        parser.error("Use --readelf with --apk and --symbols with --readelf")
    validate(args.project, args.capture, args.report, args.apk, args.activity, args.configuration,
             args.readelf, args.symbols or "strip")
