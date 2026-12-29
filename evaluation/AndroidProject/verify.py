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
from uuid import UUID
from xml.etree import ElementTree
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
        "HOST_INSTRUCTIONS": (TEMPLATE.parent / "entry-console.md").read_text(encoding="utf-8").rstrip(),
        "VERSION_CONFIG": "versionCode = 1\n        versionName = '1.0'",
        "JNI_PACKAGING": "// Use AGP packaging defaults.",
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
LIFECYCLE = {"onStart": 1, "onResume": 2, "onPause": 3, "onStop": 4, "onRestart": 5, "onDestroy": 6}
BRIDGE = "Lorg/windaot/host/ActivityBridge;"


def bridge_methods(activity):
    methods = {"start": "()V", "create": "(Landroid/app/Activity;Landroid/os/Bundle;)V",
               "destroy": "(Landroid/app/Activity;)V"}
    # An empty map still uses the new bridge. Older exports omit the key.
    if "lifecycle" in activity:
        methods["lifecycle"] = "(Landroid/app/Activity;I)V"
    return methods


def check_library(abi, data, readelf, exported, pal=False, activity=None):
    require(len(data) >= 20 and data[:4] == b"\x7fELF" and data[5] == 1, f"{abi}: not a little-endian ELF")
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
        symbols = set(re.findall(r"FUNC\s+GLOBAL\s+DEFAULT\s+\d+\s+(\w+)", report))
        console = "Java_org_windaot_host_MainActivity_nativeMain"
        if activity:
            prefix = "Java_org_windaot_host_ActivityBridge_"
            exports = {s[len(prefix):] for s in symbols if s.startswith(prefix)}
            expected = bridge_methods(activity).keys()
            require(exports == expected, f"{abi}: unexpected JNI ActivityBridge export set {exports ^ expected}")
            require(not {console, "windaot_main"} & symbols, f"{abi}: unexpected console entry point")
        else:
            require(console in symbols, f"{abi}: JNI entry point not exported")
            require(not exported or "windaot_main" in symbols, f"{abi}: missing generated program entry")
    require("libc++_shared.so" not in report, f"{abi}: unexpected shared C++ runtime dependency")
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


def dump_dex(dex, tools, *options):
    # Windows dexdump cannot always map the classes.dex entry directly from a ZIP.
    with tempfile.TemporaryDirectory() as tmp:
        file = Path(tmp) / "classes.dex"
        file.write_bytes(dex)
        return subprocess.check_output([tools / "dexdump", *options, file], encoding="utf-8")


def check_host(dex, tools):
    text = dump_dex(dex, tools)
    require(b"Lorg/windaot/host/MainActivity;" in dex and b"windaot_app" in dex, "Missing Java host")
    for name, descriptor, access in [
        ("nativeMain", "(Ljava/lang/String;[Ljava/lang/String;)I", "STATIC NATIVE"),
        ("onOutput", "(Ljava/lang/String;)V", "PUBLIC STATIC"),
    ]:
        method = rf"name\s+:\s+'{name}'\s+type\s+:\s+'{re.escape(descriptor)}'\s+access\s+:[^\n]*{access}"
        require(re.search(method, text), f"Missing Java method {name}{descriptor} with {access}")


def dex_method(body, name, descriptor, access):
    signature = (rf"name\s+:\s+'{re.escape(name)}'\s+type\s+:\s+'{re.escape(descriptor)}'"
                 rf"\s+access\s+:[^\n]*\({access}\)")
    for part in re.split(r"(?m)^[ \t]+#\d+\s+:\s+\(in ", body):
        if re.search(signature, part):
            return part
    raise ValueError(f"Missing DEX method {name}{descriptor} with {access}")


def switch_targets(dex, case):
    # dexdump prints switch destinations in code units, but elides long
    # payloads. Read the key/target pairs at the indicated DEX file offset.
    pc = int(case[2], 16)
    payload = int(case[1], 16) + 2 * (int(case[4], 16) - pc)
    kind, size = struct.unpack_from("<HH", dex, payload)
    require(kind == (0x0100 if case[3] == "packed" else 0x0200), "Invalid DEX switch payload")
    if kind == 0x0100:
        first, = struct.unpack_from("<i", dex, payload + 4)
        keys = range(first, first + size)
        targets = payload + 8
    else:
        keys = struct.unpack_from(f"<{size}i", dex, payload + 4)
        targets = payload + 4 + size * 4
    offsets = struct.unpack_from(f"<{size}i", dex, targets)
    return {key: pc + offset for key, offset in zip(keys, offsets)}


# Read the original bits, as dexdump may display a full int constant as a float.
DEX_CONST = r"const(/high16)? (v\d+), [^\n]*// #([0-9a-f]+)\n"


def check_layout_switch(view, dex, layouts):
    targets = {}
    switch = r"(?m)^([0-9a-f]+):[^|\n]*\|([0-9a-f]+): (packed|sparse)-switch v\d+, ([0-9a-f]+)"
    for case in re.finditer(switch, view):
        targets.update(switch_targets(dex, case))
    # D8 release mode may instead compare a few individual keys. For if-ne
    # the matching path falls through past the two-code-unit instruction.
    branch = DEX_CONST + r"[^\n]*\|([0-9a-f]+): if-(eq|ne) (v\d+), (v\d+), ([0-9a-f]+)"
    for high, register, bits, pc, op, lhs, rhs, dest in re.findall(branch, view):
        if register in (lhs, rhs):
            key = int(bits, 16) << (16 if high else 0)
            targets[key] = int(dest, 16) if op == "eq" else int(pc, 16) + 2
    fields = {int(address, 16): name for address, name in re.findall(
        r"\|([0-9a-f]+): sget v\d+, Lorg/windaot/host/R\$layout;\.(\w+):I", view)}
    cases = {f"0x{key:08x}": fields[dest] for key, dest in targets.items() if dest in fields}
    require(cases == layouts, "DEX SDK layout switch differs from the exported map")


def check_callbacks(body, activity):
    events = activity.get("lifecycle", {})
    require(isinstance(events, dict) and all(type(code) is int and LIFECYCLE.get(name) == code
                                            for name, code in events.items()), "Invalid lifecycle event map")
    names = re.findall(r"name\s+:\s+'(on\w+)'", body)
    require(sorted(names) == sorted({"onCreate", "onDestroy", *events}), "DEX lifecycle overrides differ")
    methods = bridge_methods(activity)
    for name in names:
        create = name == "onCreate"
        method = dex_method(body, name, "(Landroid/os/Bundle;)V" if create else "()V", "PROTECTED")
        # Instance arguments occupy the last registers. Check both receiver
        # and event, including the register fed by the constant instruction.
        registers = int(re.search(r"registers\s+:\s+(\d+)", method)[1])
        receiver = f"v{registers - (2 if create else 1)}"
        ops = [(int(pc, 16), op.partition(" //")[0]) for pc, op in re.findall(
            r"\|([0-9a-f]+): ([^\n]+)", method) if not op.startswith("nop")]
        require(len(ops) >= 2, f"Incomplete DEX callback {name}")
        if create:
            call = f"invoke-static {{{receiver}, v{registers - 1}}}, {BRIDGE}.create:{methods['create']}"
        elif name in events:
            constant = re.fullmatch(r"const(?:/4|/16)? (v\d+), #int (\d+)", ops.pop(0)[1])
            require(constant and constant[1] != receiver and int(constant[2]) == events[name],
                    f"Wrong DEX event code for {name}")
            call = f"invoke-static {{{receiver}, {constant[1]}}}, {BRIDGE}.lifecycle:{methods['lifecycle']}"
        else:
            call = f"invoke-super {{{receiver}}}, Landroid/app/Activity;.onDestroy:()V"
        require(ops[0][1] == call, f"Wrong DEX dispatch for {name}")
        if name != "onDestroy":
            require(len(ops) == 2 and ops[1][1] == "return-void" and re.search(r"catches\s+:\s+\(none\)", method),
                    f"Unexpected DEX control flow after {name}")
            continue

        # D8 emits separate finally copies. Only the dispatch is protected,
        # so a failing cleanup cannot re-enter the handler and release twice.
        cleanup = f"invoke-static {{{receiver}}}, {BRIDGE}.destroy:{methods['destroy']}"
        handler = re.search(r"catches\s+:\s+1\s+0x(\w+) - 0x(\w+)\s+<any> -> 0x(\w+)", method)
        require(len(ops) == 6 and handler, "Missing DEX onDestroy finally block")
        start, end, target = (int(n, 16) for n in handler.groups())
        require((start, end, target) == (ops[0][0], ops[1][0], ops[3][0]), "Invalid DEX onDestroy exception region")
        caught = re.fullmatch(r"move-exception (v\d+)", ops[3][1])
        require(caught and caught[1] != receiver and [op for _, op in ops[1:]] ==
                [cleanup, "return-void", caught[0], cleanup, f"throw {caught[1]}"],
                "Expected one ActivityBridge.destroy on each onDestroy exit")


def check_activity_dex(dexes, tools, activity):
    # A class reference may also appear in a DEX that does not define the class.
    launcher = "L" + activity["javaClass"].replace(".", "/") + ";"
    layout = "Lorg/windaot/host/R$layout;"
    bridge_dex = None
    classes = {}
    for dex in dexes:
        for body in re.split(r"(?m)^Class #\d+\s+-", dump_dex(dex, tools, "-d"))[1:]:
            name = re.search(r"Class descriptor\s+:\s+'([^']+)'", body)[1]
            require(name not in classes, f"Duplicate DEX class {name}")
            classes[name] = body
            if name == BRIDGE:
                bridge_dex = dex
    require({launcher, BRIDGE, layout} <= classes.keys() and "Lmono/MonoRuntimeProvider;" not in classes,
            "Missing SDK Activity classes or unexpected Mono runtime")
    require(re.search(r"Superclass\s+:\s+'Landroid/app/Activity;'", classes[launcher]),
            "SDK launcher must extend android.app.Activity")
    bridge = classes[BRIDGE]
    methods = bridge_methods(activity)
    for name, signature in methods.items():
        dex_method(bridge, name, signature, "PUBLIC STATIC NATIVE")
    require(bridge.count("PUBLIC STATIC NATIVE") == len(methods), "Unexpected native bridge method")
    init = dex_method(bridge, "<clinit>", "()V", "STATIC CONSTRUCTOR")
    require(0 <= init.find('"windaot_app"') < init.find("Ljava/lang/System;.loadLibrary:")
            < init.find(BRIDGE + ".start:()V"), "Missing native Activity startup")
    check_callbacks(classes[launcher], activity)

    view = dex_method(bridge, "setContentView", "(Landroid/app/Activity;I)V", "PUBLIC STATIC")
    check_layout_switch(view, bridge_dex, activity["layouts"])
    require("Landroid/app/Activity;.setContentView:(I)V" in view, "Missing DEX setContentView call")

    # Non-final R fields carry the new IDs. AGP can populate the static
    # values table directly or emit a class initializer.
    constants = re.findall(DEX_CONST + r"[^\n]*\bsput \2, Lorg/windaot/host/R\$layout;\.(\w+):I", classes[layout])
    initial = re.findall(r"name\s+:\s+'(\w+)'\s+type\s+:\s+'I'\s+access\s+:[^\n]*\s+value\s+:\s+(\d+)",
                         classes[layout])
    values = {name: int(number) for name, number in initial}
    values.update({name: int(bits, 16) << (16 if high else 0) for high, _, bits, name in constants})
    require(values == {name: int(value, 16) for name, value in activity["linkedLayouts"].items()},
            "DEX R.layout IDs differ from the APK resource table")


def check_activity_export(main, project):
    activity = project["activity"]
    require(isinstance(activity, dict) and not project.get("arguments"), "Invalid Activity export")
    dotted = r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*"
    require(re.fullmatch(dotted, activity["managedType"], re.ASCII) and UUID(activity["mvid"]).int,
            "Invalid managed Activity identity")
    java = activity["javaClass"]
    require("." in java and re.fullmatch(dotted, java, re.ASCII), "Invalid Java Activity name")
    require(project["minSdk"] >= activity["minSdk"] and project["targetSdk"] >= activity["targetSdk"],
            "SDK requirements lowered in Activity export")
    layouts = activity["layouts"]
    require(isinstance(layouts, dict) and layouts and len(set(layouts.values())) == len(layouts)
            and all(re.fullmatch(r"0x7f[0-9a-f]{6}", key) and re.fullmatch(r"[A-Za-z_]\w*", name, re.ASCII)
                    for key, name in layouts.items()), "Invalid SDK layout IDs")
    bridge = (main / "java/org/windaot/host/ActivityBridge.java").read_text(encoding="utf-8")
    cases = re.findall(r"case\s+(0x[0-9a-f]{8}):\s*activity\.setContentView\(R\.layout\.(\w+)\);", bridge)
    require(sorted(cases) == sorted(layouts.items()), "ActivityBridge layout cases differ from SDK IDs")
    sources = {path.stem for path in (main / "res").glob("layout*/*.xml")}
    require(sources == set(layouts.values()), "Exported layout XML differs from the SDK layout map")


def check_activity_apk(args, apk, activity):
    def dump(kind, *options):
        return subprocess.check_output([args.tools / "aapt2", "dump", kind, args.apk, *options], encoding="utf-8")

    main = args.project / "app/src/main"
    source = ElementTree.parse(main / "AndroidManifest.xml")
    android = "{http://schemas.android.com/apk/res/android}"
    permissions = sorted(e.attrib[android + "name"] for e in source.findall("uses-permission"))
    packaged = sorted(re.findall(r"uses-permission[^:]*: name='([^']+)'", dump("permissions")))
    require(packaged == permissions, "Packaged permissions differ from the exported manifest")
    table = dump("resources")
    resources = {name: uid for uid, name in re.findall(r"resource (0x[0-9a-f]{8}) (\w+/\w+)", table)}
    linked = {name[7:]: uid for name, uid in resources.items() if name.startswith("layout/")}
    require(linked.keys() == set(activity["layouts"].values()), "Unexpected packaged layout names")
    for name in linked:
        require(any(re.fullmatch(rf"res/layout(?:-[^/]+)?/{name}\.xml", path) for path in apk.namelist()),
                f"Missing packaged layout XML for {name}")
    require("res/raw/windaot_arguments.json" not in apk.namelist(), "Unexpected console arguments")

    xml = dump("xmltree", "--file", "AndroidManifest.xml")
    require("mono.MonoRuntimeProvider" not in xml, "Unexpected Mono runtime provider")
    # Compare resource references by the ID from this APK, including separate
    # launcher and application labels. The application ID may be overridden.
    for element in (source.getroot(), source.find("application"), source.find("application/activity")):
        sections = re.findall(rf"E: {element.tag} [^\n]*\n((?:[ \t]+A: [^\n]*\n)*)", xml)
        require(len(sections) == 1, f"Expected one {element.tag} in the APK")
        attrs = dict(re.findall(r":(\w+)\(0x[0-9a-f]+\)=([^\n]*)", sections[0]))
        for key, value in element.attrib.items():
            name = key.removeprefix(android)
            if value.startswith("@"):
                value = "@" + resources[value[1:]]
            elif name in ("name", "versionName", "label"):
                value = '"' + value + '"'
            require(attrs.get(name, "").partition(" (Raw: ")[0] == value, f"Wrong {element.tag} {name}")
        if element.tag == "application":
            extract = attrs.get("extractNativeLibs") == "true"
    return {**activity, "linkedLayouts": linked, "permissions": permissions, "extractNativeLibs": extract}


def exported_project(args, abis):
    project = json.loads((args.project / "windaot.json").read_text(encoding="utf-8"))
    require(project["platform"] == "android" and project["minSdk"] == args.min_sdk,
            "Unexpected project platform or minSdk")
    require([t["targetProfile"]["abi"] for t in project["targets"]] == abis, "Unexpected ABI selection")
    if "activity" in project:
        check_activity_export(args.project / "app/src/main", project)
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
        if "activity" in project:
            require(UUID(member["assemblies"][0]["Mvid"]) == UUID(project["activity"]["mvid"]),
                    f"{abi}: Activity MVID differs from the input DLL")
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
    return project, assets, pals


def check(args):
    abis = args.abis.split(",")
    project, assets, pals = exported_project(args, abis) if args.exported else (
        {"applicationId": APP_ID, "app": LABEL, "targetSdk": 36}, ASSETS, {})
    activity = project.get("activity")
    badging = subprocess.check_output(
        [args.tools / "aapt2", "dump", "badging", args.apk], encoding="utf-8")
    launcher = activity["javaClass"] if activity else "org.windaot.host.MainActivity"
    for item in [f"package: name='{project['applicationId']}'", f"minSdkVersion:'{args.min_sdk}'",
                 f"targetSdkVersion:'{project['targetSdk']}'", f"launchable-activity: name='{launcher}'"]:
        require(item in badging, f"Missing manifest entry {item}")
    if not activity:
        label = project["app"].replace('"', '\\"')
        require(f"application-label:'{label}'" in badging, "Unexpected application label")
    subprocess.run([args.tools / "zipalign", "-c", "-P", "16", "4", args.apk], check=True)
    libraries = {}
    with zipfile.ZipFile(args.apk) as apk:
        require(len(set(apk.namelist())) == len(apk.namelist()), "Duplicate APK entry")
        files = {f for f in apk.namelist() if f.startswith("lib/")}
        expected = {f"lib/{abi}/libwindaot_app.so" for abi in abis} | {f"lib/{abi}/{PAL}" for abi in pals}
        require(files == expected, f"Unexpected libraries {files ^ expected}")
        # D8 may split the launcher, bridge and R classes in a debug build.
        dexes = (apk.read(name) for name in apk.namelist() if re.fullmatch(r"classes(?:[2-9]|[1-9]\d+)?\.dex", name))
        if activity:
            activity = check_activity_apk(args, apk, activity)
            check_activity_dex(dexes, args.tools, activity)
        else:
            hosts = [dex for dex in dexes if b"Lorg/windaot/host/MainActivity;" in dex and b"windaot_app" in dex]
            require(len(hosts) == 1, "Expected one DEX containing the Java host")
            check_host(hosts[0], args.tools)
            if "arguments" in project:
                args_resource = json.loads(apk.read("res/raw/windaot_arguments.json"))
                require(args_resource == project["arguments"] and all(isinstance(v, str) for v in args_resource),
                        "Packaged program arguments differ from the project")
        allow_compression = args.min_sdk < 23 or (activity and activity["extractNativeLibs"])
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
            library = check_library(abi, apk.read(name), args.readelf, args.exported, activity=activity)
            require(library["nativeApi"] == args.min_sdk, f"{abi}: native API differs from manifest")
            library["stored"] = apk.getinfo(name).compress_type == zipfile.ZIP_STORED
            require(allow_compression or library["stored"], f"{abi}: compressed library without extraction")
            if abi in pals:
                path = f"lib/{abi}/{PAL}"
                pal = check_library(abi, apk.read(path), args.readelf, True, pal=True)
                require(pal["sha256"] == pals[abi], f"{abi}: incorrect packaged PAL")
                require(pal["nativeApi"] <= args.min_sdk, f"{abi}: PAL exceeds minimum OS")
                require(allow_compression or apk.getinfo(path).compress_type == zipfile.ZIP_STORED,
                        f"{abi}: compressed PAL without extraction")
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
    result = {"sha256": hashlib.sha256(args.apk.read_bytes()).hexdigest(), "minSdk": args.min_sdk,
              "targets": targets, "libraries": libraries, "assets": sorted(assets)}
    if activity:
        result["activity"] = activity
    print(json.dumps(result, indent=2))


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
