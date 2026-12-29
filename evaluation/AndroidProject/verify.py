"""Stage a small JNI fixture, then inspect an actual APK produced from that export."""
import argparse
import hashlib
import json
import re
import shutil
import struct
import subprocess
import tempfile
import zipfile
from pathlib import Path
from xml.sax.saxutils import escape


HERE = Path(__file__).resolve().parent
TEMPLATE = HERE.parents[1] / "src" / "WindAOT" / "templates" / "android"
ARCH = {"armeabi-v7a": (1, 40), "arm64-v8a": (2, 183), "x86": (1, 3), "x86_64": (2, 62)}
ASSETS = {
    "content/message.txt": b"Android fixture OK\n",
    "content/_more/empty.dat": b"",
    "content/.settings": b"example",
    "licenses/sample.txt": b"Fixture license",
}
LABEL = "@Wind & 100% \"QA\""
APP_ID = "org.windaot.fixture"


def stage(args):
    abis = args.abis.split(",")
    if not set(abis) <= ARCH.keys() or len(abis) != len(set(abis)):
        raise ValueError(f"Choose distinct Android ABIs from {list(ARCH)}")
    tokens = {
        "MIN_SDK": str(args.min_sdk), "TARGET_SDK": "36", "COMPILE_SDK": "36",
        "APPLICATION_ID": APP_ID, "ABIS": args.abis, "NDK_VERSION": "27.3.13750724",
        "APP_NAME": escape(LABEL.replace("\\", "\\\\").replace('"', '\\"')),
    }
    root = args.project
    root.mkdir(parents=True)
    for f in TEMPLATE.rglob("*"):
        if f.is_file():
            output = root / f.relative_to(TEMPLATE)
            output.parent.mkdir(parents=True, exist_ok=True)
            text = re.sub(r"@([A-Z_]+)@", lambda m: tokens[m[1]], f.read_text(encoding="utf-8"))
            output.write_text(text, encoding="utf-8")
    for abi in abis:
        native = root / "native" / abi
        native.mkdir(parents=True)
        for name in ("fixture.cpp", "CMakeLists.txt"):
            shutil.copyfile(HERE / name, native / name)
    for name, content in ASSETS.items():
        asset = root / "app/src/main/assets/windaot" / name
        asset.parent.mkdir(parents=True, exist_ok=True)
        asset.write_bytes(content)


def require(condition, message):
    if not condition:
        raise ValueError(message)


PAL = "libSystem.Globalization.Native.so"


def check_library(abi, data, readelf, exported, pal=False):
    require(data[:4] == b"\x7fELF" and data[5] == 1, f"{abi}: not a little-endian ELF")
    kind, machine = struct.unpack_from("<HH", data, 16)
    require(kind == 3 and (data[4], machine) == ARCH[abi], f"{abi}: incorrect ELF architecture")
    with tempfile.TemporaryDirectory() as tmp:
        lib = Path(tmp) / (PAL if pal else "libwindaot_app.so")
        lib.write_bytes(data)
        report = subprocess.check_output(
            [readelf, "--dyn-syms", "--program-headers", "--dynamic", "--wide", "-x", ".note.android.ident", lib],
            text=True)
    if pal:
        require(f"Library soname: [{PAL}]" in report and "GlobalizationNative_LoadICU" in report,
                f"{abi}: unexpected globalization library")
    else:
        require(re.search(r"FUNC\s+GLOBAL\s+DEFAULT\s+\d+\s+Java_org_windaot_host_MainActivity_nativeMain\b",
                          report), f"{abi}: JNI entry point not exported")
    require("libc++_shared.so" not in report, f"{abi}: unexpected shared C++ runtime dependency")
    if exported and not pal:
        require(re.search(r"FUNC\s+GLOBAL\s+DEFAULT\s+\d+\s+windaot_main\b", report),
                f"{abi}: missing generated program entry")
    if exported:
        require("[libc.so]" in report and "GLIBC_" not in report, f"{abi}: expected Bionic")
    note = re.search(r"416e6472[^\n]*\n\s*0x[0-9a-f]+\s+6f696400\s+([0-9a-f]{8})", report)
    require(note, f"{abi}: missing NDK API note in packaged ELF")
    api = int.from_bytes(bytes.fromhex(note[1]), "little")
    alignments = [int(row.split()[-1], 0) for row in report.splitlines()
                  if row.lstrip().startswith("LOAD ")]
    require(alignments and (data[4] == 1 or min(alignments) >= 16384), f"{abi}: bad PT_LOAD alignment")
    return {"sha256": hashlib.sha256(data).hexdigest(), "load_alignment": alignments, "nativeApi": api,
            "needed": re.findall(r"\(NEEDED\)[^\n]*\[([^\]]+)\]", report)}


def check_host(dex, tools):
    # Windows dexdump cannot always map the classes.dex entry directly from a ZIP.
    with tempfile.TemporaryDirectory() as tmp:
        file = Path(tmp) / "classes.dex"
        file.write_bytes(dex)
        text = subprocess.check_output([tools / "dexdump", file], encoding="utf-8")
    require(b"Lorg/windaot/host/MainActivity;" in dex and b"windaot_app" in dex, "Missing Java host")
    for name, descriptor, access in [
        ("nativeMain", "(Ljava/lang/String;[Ljava/lang/String;)I", "STATIC NATIVE"),
        ("onOutput", "(Ljava/lang/String;)V", "PUBLIC STATIC"),
    ]:
        method = rf"name\s+:\s+'{name}'\s+type\s+:\s+'{re.escape(descriptor)}'\s+access\s+:[^\n]*{access}"
        require(re.search(method, text), f"Missing Java method {name}{descriptor} with {access}")


def exported_project(args, abis):
    project = json.loads((args.project / "windaot.json").read_text(encoding="utf-8"))
    require(project["platform"] == "android" and project["minSdk"] == args.min_sdk,
            "Unexpected project platform or minSdk")
    require([t["targetProfile"]["abi"] for t in project["targets"]] == abis, "Unexpected ABI selection")
    rid_arch = {"arm64-v8a": "arm64", "armeabi-v7a": "arm", "x86": "x86", "x86_64": "x64"}
    pals = {}
    for abi, target in zip(abis, project["targets"]):
        manifest = f"native/{abi}/windaot.json"
        require(abi in ARCH and target["manifest"] == manifest, f"{abi}: bad ABI manifest")
        member = json.loads((args.project / manifest).read_text(encoding="utf-8"))
        profile = target["targetProfile"]
        require(profile == member["targetProfile"] and int(profile["minOS"]) == args.min_sdk,
                f"{abi}: inconsistent profile")
        rid = "android-" + rid_arch[abi]
        require(profile["runtimeIdentifier"] == rid and member["runtimePack"]["rid"] == rid,
                f"{abi}: wrong framework RID")
        require(member["assemblies"][0]["Sha256"] == project["inputSha256"],
                f"{abi}: unexpected input DLL")
        require(not (args.project / "native" / abi / "runfiles").exists(), f"{abi}: duplicate runfiles")
        pal = args.project / "native" / abi / "pal" / PAL
        if member["invariantGlobalization"]:
            require(not pal.exists() and "globalizationPalSha256" not in member,
                    f"{abi}: unexpected globalization dependency in invariant build")
        else:
            pals[abi] = member["globalizationPalSha256"].lower()
            require(hashlib.sha256(pal.read_bytes()).hexdigest() == pals[abi], f"{abi}: changed PAL input")
    folder = args.project / "app/src/main/assets/windaot"
    assets = {p.relative_to(folder).as_posix(): p for p in folder.rglob("*") if p.is_file()}
    require("licenses/dn2cpp.txt" in assets, "Missing dn2cpp notice")
    if pals:
        require(len(pals) == len(abis), "Inconsistent globalization modes")
        for notice in ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]:
            require(any(path.startswith("licenses/dotnet/") and path.endswith("/" + notice) for path in assets),
                    f"Missing .NET pack notice {notice}")
    return project["applicationId"], project["app"], project["targetSdk"], assets, pals


def check(args):
    abis = args.abis.split(",")
    app_id, label, target_sdk, assets, pals = (exported_project(args, abis) if args.exported
                                              else (APP_ID, LABEL, 36, ASSETS, {}))
    badging = subprocess.check_output(
        [args.tools / "aapt2", "dump", "badging", args.apk], encoding="utf-8")
    label = label.replace('"', '\\"')
    for item in [f"package: name='{app_id}'", f"minSdkVersion:'{args.min_sdk}'", f"targetSdkVersion:'{target_sdk}'",
                 f"application-label:'{label}'", "launchable-activity: name='org.windaot.host.MainActivity'"]:
        require(item in badging, f"Missing manifest entry {item}")
    subprocess.run([args.tools / "zipalign", "-c", "-P", "16", "4", args.apk], check=True)
    libraries = {}
    with zipfile.ZipFile(args.apk) as apk:
        files = {f for f in apk.namelist() if f.startswith("lib/")}
        expected = {f"lib/{abi}/libwindaot_app.so" for abi in abis} | {f"lib/{abi}/{PAL}" for abi in pals}
        require(files == expected, f"Unexpected libraries {files ^ expected}")
        # D8 can emit separate DEX files for the host and synthetic classes
        # in a debug build. Inspect the one containing the host's definition.
        hosts = [dex for name in apk.namelist() if re.fullmatch(r"classes(?:[2-9]|[1-9]\d+)?\.dex", name)
                 and b"Lorg/windaot/host/MainActivity;" in (dex := apk.read(name)) and b"windaot_app" in dex]
        require(len(hosts) == 1, "Expected one DEX containing the Java host")
        check_host(hosts[0], args.tools)
        if args.exported:
            project = json.loads((args.project / "windaot.json").read_text(encoding="utf-8"))
            if "arguments" in project:
                args_resource = json.loads(apk.read("res/raw/windaot_arguments.json"))
                require(args_resource == project["arguments"] and all(isinstance(v, str) for v in args_resource),
                        "Packaged program arguments differ from the project")
        require(len(set(apk.namelist())) == len(apk.namelist()), "Duplicate APK entry")
        # Android packagers may store UTF-8 filenames without ZIP flag 11.
        # Python decodes those bytes as CP437, while AssetManager uses UTF-8.
        packed = {}
        for entry in apk.infolist():
            if entry.filename.startswith("assets/windaot/"):
                path = entry.filename[len("assets/windaot/"):]
                if not entry.flag_bits & 0x800:
                    path = path.encode("cp437").decode("utf-8")
                require(path not in packed, f"Duplicate decoded asset {path}")
                packed[path] = entry
        require(packed.keys() == assets.keys(), "Packaged assets differ from input")
        for name, data in assets.items():
            if isinstance(data, Path):
                data = data.read_bytes()
            require(apk.read(packed[name]) == data, f"Incorrect asset {name}")
        for abi in abis:
            name = f"lib/{abi}/libwindaot_app.so"
            library = check_library(abi, apk.read(name), args.readelf, args.exported)
            require(library["nativeApi"] == args.min_sdk, f"{abi}: native API differs from manifest")
            library["stored"] = apk.getinfo(name).compress_type == zipfile.ZIP_STORED
            require(args.min_sdk < 23 or library["stored"], f"{abi}: compressed library for API 23+")
            if abi in pals:
                path = f"lib/{abi}/{PAL}"
                pal = check_library(abi, apk.read(path), args.readelf, True, pal=True)
                require(pal["sha256"] == pals[abi], f"{abi}: incorrect packaged PAL")
                require(pal["nativeApi"] <= args.min_sdk, f"{abi}: PAL exceeds minimum OS")
                require(args.min_sdk < 23 or apk.getinfo(path).compress_type == zipfile.ZIP_STORED,
                        f"{abi}: compressed PAL for API 23+")
                library["globalization"] = pal
            else:
                require(PAL not in library["needed"], f"{abi}: missing PAL dependency")
            libraries[abi] = library

    targets = {}
    for path in (args.project / "app/.cxx").rglob("compile_commands.json"):
        for entry in json.loads(path.read_text(encoding="utf-8")):
            src = Path(entry["file"])
            if src.name != ("generated.cpp" if args.exported else "fixture.cpp"):
                continue
            require("-std=c++11" in entry["command"], f"{src}: expected C++11")
            match = re.search(r"--target=(\S+android(?:eabi)?(\d+))\b", entry["command"])
            require(match and int(match[2]) == args.min_sdk, f"{src}: compiler API differs from manifest")
            targets[src.parent.parent.name if args.exported else src.parent.name] = match[1]
    require(targets.keys() == libraries.keys(), f"Unexpected compiled ABIs {targets}")
    print(json.dumps({"sha256": hashlib.sha256(args.apk.read_bytes()).hexdigest(), "minSdk": args.min_sdk,
                      "targets": targets, "libraries": libraries, "assets": sorted(assets)}, indent=2))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)
    prepare = commands.add_parser("stage")
    prepare.set_defaults(action=stage)
    inspect = commands.add_parser("check")
    inspect.set_defaults(action=check)
    inspect.add_argument("--exported", action="store_true",
                         help="Verify a WindAOT --android-project export instead of the JNI fixture")
    for command in (prepare, inspect):
        command.add_argument("project", type=Path)
        command.add_argument("--min-sdk", default=24, type=int)
        command.add_argument("--abis", default=",".join(ARCH))
    inspect.add_argument("apk", type=Path)
    inspect.add_argument("--tools", required=True, type=Path, help="Android SDK build-tools directory")
    inspect.add_argument("--readelf", required=True, type=Path, help="NDK llvm-readelf executable")
    args = parser.parse_args()
    args.action(args)


if __name__ == "__main__":
    main()
