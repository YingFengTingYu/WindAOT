"""Stage a JNI fixture or verify a WindAOT Android export and its packaged APK."""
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
MODERN = {"armeabi-v7a": (1, 40), "arm64-v8a": (2, 183), "x86": (1, 3), "x86_64": (2, 62)}
ARCH = {**MODERN, "riscv64": (2, 243)}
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
    if "riscv64" in abis and args.min_sdk < 35:
        raise ValueError("Experimental riscv64 requires --min-sdk 35 or later")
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
MAIN = "Lorg/windaot/host/MainActivity;"
WINDOW = "Lorg/windaot/host/WindowActivity;"
WINDOW_METHODS = {"attachWindow": "(Z)I", "publish": "(IIIIIILjava/lang/String;)V",
                  "surface": "(ILandroid/view/Surface;III)V"}
ANDROID = "{http://schemas.android.com/apk/res/android}"


def launcher_name(project):
    if "activity" in project:
        return project["activity"]["javaClass"]
    return "org.windaot.host.WindowActivity" if "window" in project else "org.windaot.host.MainActivity"


def bridge_methods(activity):
    methods = {"start": "()V", "create": "(Landroid/app/Activity;Landroid/os/Bundle;)V",
               "destroy": "(Landroid/app/Activity;)V"}
    # An empty map still uses the new bridge. Older exports omit the key.
    if "lifecycle" in activity:
        methods["lifecycle"] = "(Landroid/app/Activity;I)V"
    return methods


def check_library(abi, data, readelf, exported, pal=False, activity=None, window=None, embedded=False):
    require(len(data) >= 20 and data[:4] == b"\x7fELF" and data[5] == 1, f"{abi}: not a little-endian ELF")
    kind, machine = struct.unpack_from("<HH", data, 16)
    require(kind == 3 and (data[4], machine) == ARCH[abi], f"{abi}: incorrect ELF architecture")
    if abi == "riscv64":
        require(struct.unpack_from("<I", data, 48)[0] == 5, "riscv64: expected LP64D and RVC")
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
        exports = {s for s in symbols if s.startswith("Java_org_windaot_host_")}
        expected = ({f"Java_org_windaot_host_ActivityBridge_{name}" for name in bridge_methods(activity)}
                    if activity else {"Java_org_windaot_host_MainActivity_nativeMain"})
        if window is not None:
            expected.update(f"Java_org_windaot_host_WindowActivity_{name}" for name in WINDOW_METHODS)
            require(re.search(r"\(NEEDED\)[^\n]*\[libandroid\.so\]", report),
                    f"{abi}: window host does not link libandroid")
        require(exports == expected, f"{abi}: unexpected JNI host exports {exports ^ expected}")
        if exported:
            require(("windaot_main" in symbols) == (activity is None), f"{abi}: wrong program entry point")
            require(("windaot_android_run" in symbols) == embedded, f"{abi}: wrong embeddable JNI entry point")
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


def dex_classes(dexes, tools):
    # A class reference may also appear in a DEX that does not define the class.
    classes = {}
    bridge_dex = None
    for dex in dexes:
        for body in re.split(r"(?m)^Class #\d+\s+-", dump_dex(dex, tools, "-d"))[1:]:
            name = re.search(r"Class descriptor\s+:\s+'([^']+)'", body)[1]
            require(name not in classes, f"Duplicate DEX class {name}")
            classes[name] = body
            if name == BRIDGE:
                bridge_dex = dex
    return classes, bridge_dex


def check_host(classes, window):
    require(MAIN in classes and BRIDGE not in classes and '"windaot_app"' in classes[MAIN],
            "Missing MainActivity or unexpected SDK bridge")
    main = classes[MAIN]
    dex_method(main, "nativeMain", "(Ljava/lang/String;[Ljava/lang/String;)I", "PRIVATE STATIC NATIVE")
    dex_method(main, "onOutput", "(Ljava/lang/String;)V", "PUBLIC STATIC(?: DECLARED_SYNCHRONIZED)?")
    require((WINDOW in classes) == (window is not None), "Unexpected WindowActivity selection in DEX")
    if window is None:
        return

    body = classes[WINDOW]
    require(re.search(rf"Superclass\s+:\s+'{MAIN}'", body), "WindowActivity must extend MainActivity")
    for name, descriptor in WINDOW_METHODS.items():
        dex_method(body, name, descriptor, "PRIVATE NATIVE")
    require(body.count(" NATIVE)") == len(WINDOW_METHODS), "Unexpected WindowActivity native methods")
    dex_method(body, "enqueue", "(IILjava/lang/String;)Z", "PRIVATE")
    for host in (main, body):
        dex_method(host, "programStatus", "(II)V", "PROTECTED")
    create = dex_method(body, "onCreate", "(Landroid/os/Bundle;)V", "PROTECTED")
    require(0 <= create.find(MAIN + ".onCreate:(Landroid/os/Bundle;)V") < create.find('"windaot_app"')
            < create.find("Ljava/lang/System;.loadLibrary:") < create.find(WINDOW + ".attachWindow:(Z)I"),
            "WindowActivity must start MainActivity and load the library before attaching")
    init = dex_method(body, "<clinit>", "()V", "STATIC CONSTRUCTOR")
    permissions = re.findall(r'const-string(?:/jumbo)? v\d+, "([^"]+)"', init)
    require(sorted(permissions) == sorted(window["permissions"]), "DEX window permission list differs")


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


def check_activity_dex(classes, bridge_dex, activity):
    launcher = "L" + activity["javaClass"].replace(".", "/") + ";"
    layout = "Lorg/windaot/host/R$layout;"
    require(not classes.keys() & ({WINDOW, MAIN} - {launcher}), "Unexpected executable host in SDK Activity")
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


def check_window_export(main, project):
    window = project["window"]
    require("activity" not in project and project["minSdk"] >= 24 and isinstance(window, dict)
            and type(window.get("abiVersion")) is int and window["abiVersion"] == 1,
            "Expected a window v1 executable export for API 24 or later")
    permissions = window.get("permissions")
    require(isinstance(permissions, list)
            and all(isinstance(p, str) and len(p) <= 255 and re.fullmatch(r"android\.permission\.[A-Z0-9_]+", p)
                    for p in permissions)
            and len(set(permissions)) == len(permissions), "Invalid or duplicate window permissions")

    manifest = ElementTree.parse(main / "AndroidManifest.xml")
    activities = manifest.findall("application/activity")
    require(len(activities) == 1 and not manifest.findall("application/activity-alias")
            and activities[0].get(ANDROID + "name") == launcher_name(project)
            and activities[0].get(ANDROID + "exported") == "true"
            and activities[0].get(ANDROID + "windowSoftInputMode") == "adjustResize",
            "Incorrect WindowActivity manifest")
    declared = [node for node in manifest.getroot() if node.tag.startswith("uses-permission")]
    require(all(node.tag == "uses-permission" and node.attrib.keys() == {ANDROID + "name"} for node in declared)
            and sorted(node.get(ANDROID + "name") for node in declared) == sorted(permissions),
            "Window permissions differ from the exported manifest")
    java = main / "java/org/windaot/host"
    source = (java / "WindowActivity.java").read_text(encoding="utf-8")
    require((java / "MainActivity.java").is_file()
            and re.search(r"class\s+WindowActivity\s+extends\s+MainActivity\b", source),
            "Missing MainActivity or incorrect WindowActivity base")
    values = re.search(r"\bPERMISSIONS\s*=\s*\{([^}]*)\}", source)
    require(values and sorted(json.loads("[" + values[1] + "]")) == sorted(permissions),
            "Java window permission list differs from the export")


def dump_apk(args, kind, *options):
    return subprocess.check_output([args.tools / "aapt2", "dump", kind, args.apk, *options], encoding="utf-8")


def resource_files(apk, table, name):
    # AAPT2 may shorten ZIP paths in Release, while the table still uses
    # the original resource name. Check the actual file for every variant.
    current = False
    files = {}
    for line in table.splitlines():
        header = re.match(r"\s*resource 0x[\da-fA-F]{8} (\S+)", line)
        if header:
            current = header[1] == name
        elif current:
            item = re.fullmatch(r"\s*\(([^)]*)\) \(file\) (\S+)(?: type=\S+)?\s*", line)
            if item:
                config, path = item.groups()
                require(config not in files and path.startswith("res/") and path in apk.namelist(),
                        f"Duplicate or missing {name} resource for ({config})")
                files[config] = path
    require(files, f"Missing packaged resource {name}")
    return files


def manifest_attrs(xml, tag):
    sections = re.findall(rf"E: {tag} [^\n]*\n((?:[ \t]+A: [^\n]*\n)*)", xml)
    require(len(sections) == 1, f"Expected one {tag} in the APK")
    return {name: value.partition(" (Raw: ")[0] for name, value in
            re.findall(r":(\w+)\(0x[0-9a-f]+\)=([^\n]*)", sections[0])}


def check_window_apk(args, project):
    xml = dump_apk(args, "xmltree", "--file", "AndroidManifest.xml")
    attrs = manifest_attrs(xml, "activity")
    require(attrs.get("name") == '"' + launcher_name(project) + '"' and attrs.get("exported") == "true"
            and "E: activity-alias " not in xml and int(attrs.get("windowSoftInputMode", "0"), 0) == 0x10,
            "Incorrect packaged WindowActivity or adjustResize setting")
    permissions = re.findall(r"^uses-permission: name='([^']+)'", dump_apk(args, "permissions"), re.MULTILINE)
    require(xml.count("E: uses-permission") == len(permissions)
            and sorted(permissions) == sorted(project["window"]["permissions"]),
            "Packaged permissions differ from the window export")


def check_activity_apk(args, apk, activity):
    main = args.project / "app/src/main"
    source = ElementTree.parse(main / "AndroidManifest.xml")
    permissions = sorted(e.attrib[ANDROID + "name"] for e in source.findall("uses-permission"))
    packaged = sorted(re.findall(r"uses-permission[^:]*: name='([^']+)'", dump_apk(args, "permissions")))
    require(packaged == permissions, "Packaged permissions differ from the exported manifest")
    table = dump_apk(args, "resources")
    resources = {name: uid for uid, name in re.findall(r"resource (0x[0-9a-f]{8}) (\w+/\w+)", table)}
    linked = {name[7:]: uid for name, uid in resources.items() if name.startswith("layout/")}
    require(linked.keys() == set(activity["layouts"].values()), "Unexpected packaged layout names")
    for name in linked:
        variants = resource_files(apk, table, "layout/" + name)
        require(all(p.endswith(".xml") for p in variants.values()), f"Expected layout XML for {name}")
    require("raw/windaot_arguments" not in resources and "res/raw/windaot_arguments.json" not in apk.namelist(),
            "Unexpected console arguments")

    xml = dump_apk(args, "xmltree", "--file", "AndroidManifest.xml")
    require("mono.MonoRuntimeProvider" not in xml, "Unexpected Mono runtime provider")
    # Compare resource references by the ID from this APK, including separate
    # launcher and application labels. The application ID may be overridden.
    for element in (source.getroot(), source.find("application"), source.find("application/activity")):
        attrs = manifest_attrs(xml, element.tag)
        for key, value in element.attrib.items():
            name = key.removeprefix(ANDROID)
            if value.startswith("@"):
                value = "@" + resources[value[1:]]
            elif name in ("name", "versionName", "label"):
                value = '"' + value + '"'
            require(attrs.get(name) == value, f"Wrong {element.tag} {name}")
        if element.tag == "application":
            extract = attrs.get("extractNativeLibs") == "true"
    return {**activity, "linkedLayouts": linked, "permissions": permissions, "extractNativeLibs": extract}


def check_host_cmake(native, arch, window):
    text = (native / "CMakeLists.txt").read_text(encoding="utf-8")
    require('set(_platform "android")' in text and f'set(_arch "{arch}")' in text
            and f'set(_abi "{native.name}")' in text, f"{native.name}: incorrect CMake target")
    require((native / "AndroidHost.cpp").is_file()
            and re.search(r'target_sources\(program PRIVATE "[^"]*/AndroidHost\.cpp"\)', text),
            f"{native.name}: missing Android host")
    # SDK Activity and older console exports do not provide the embedding header.
    host = (native / "AndroidHost.cpp").read_text(encoding="utf-8")
    header = native / "AndroidHost.h"
    require(header.is_file() == ('#include "AndroidHost.h"' in host), f"{native.name}: missing or extra host header")
    if header.is_file():
        declarations = header.read_text(encoding="utf-8")
        require(all(entry in declarations and entry in host for entry in ("windaot_main(", "windaot_android_run(")),
                f"{native.name}: incomplete native host entries")
    require((native / "AndroidWindow.cpp").is_file() == window,
            f"{native.name}: unexpected AndroidWindow.cpp selection")
    # Older console and SDK exports have no window block. New exports keep
    # both the source and the android link dependency inside the same guard.
    block = re.search(r'if\("(ON|OFF)" STREQUAL "ON"\)\s+'
                      r'target_sources\(program PRIVATE "[^"]*/AndroidWindow\.cpp"\)(.*?)endif\(\)', text, re.DOTALL)
    if window or "AndroidWindow.cpp" in text:
        require(block and (block[1] == "ON") == window
                and "target_link_libraries(program PRIVATE android)" in block[2],
                f"{native.name}: incorrect CMake window selection or android link")


def exported_project(args, abis):
    project = json.loads((args.project / "windaot.json").read_text(encoding="utf-8"))
    require(project["platform"] == "android" and project["minSdk"] == args.min_sdk,
            "Unexpected project platform or minSdk")
    require(len(set(abis)) == len(abis) and [t["targetProfile"]["abi"] for t in project["targets"]] == abis,
            "Unexpected ABI selection")
    selection = ",".join(abis)
    cmake = (args.project / "CMakeLists.txt").read_text(encoding="utf-8")
    gradle = (args.project / "app/build.gradle").read_text(encoding="utf-8")
    require(f'exported_abis "{selection}"' in cmake and f"abiFilters.addAll('{selection}'.split(',')" in gradle,
            "Gradle or CMake ABI selection differs from the export")
    main = args.project / "app/src/main"
    if "window" in project:
        check_window_export(main, project)
    elif "activity" in project:
        check_activity_export(main, project)
    else:
        activities = ElementTree.parse(main / "AndroidManifest.xml").findall("application/activity")
        require(not (main / "java/org/windaot/host/WindowActivity.java").exists()
                and len(activities) == 1 and activities[0].get(ANDROID + "name") == launcher_name(project),
                "Unexpected launcher in console export")
    rid_arch = {"arm64-v8a": "arm64", "armeabi-v7a": "arm", "x86": "x86", "x86_64": "x64", "riscv64": "riscv64"}
    pals = {}
    headers = [(args.project / "native" / abi / "AndroidHost.h").is_file() for abi in abis]
    require(not any(headers) or ("activity" not in project and all(headers)), "Inconsistent Android host headers")
    for abi, target in zip(abis, project["targets"]):
        manifest = f"native/{abi}/windaot.json"
        require(abi in ARCH and target["manifest"] == manifest, f"{abi}: bad ABI manifest")
        member = json.loads((args.project / manifest).read_text(encoding="utf-8"))
        profile = target["targetProfile"]
        arch = "arm32" if abi == "armeabi-v7a" else rid_arch[abi]
        check_host_cmake(args.project / "native" / abi, arch, "window" in project)
        require(target["platform"] == member["platform"] == "android" and target["target"] == member["target"] == arch
                and profile == member["targetProfile"] and int(profile["minOS"]) == args.min_sdk
                and profile["pointerBits"] == ARCH[abi][0] * 32 and profile["byteOrder"] == "little"
                and member["standard"] == "c++11",
                f"{abi}: inconsistent profile")
        rid = "android-" + rid_arch[abi]
        if abi == "riscv64":
            rid = "windaot-experimental-" + rid
            require(args.min_sdk >= 35 and profile["experimental"] is True
                    and profile["instructionSet"] == "rv64gcv_zba_zbb_zbs"
                    and member["invariantGlobalization"]
                    and (target["flavor"] == "Mono" or (target["flavor"] == "CoreCLR"
                         and member["runtimePack"]["origin"] in ("source", "external"))),
                    "riscv64: invalid experimental profile or framework")
        require(profile["runtimeIdentifier"] == rid and member["runtimePack"]["rid"] == rid
                and target["flavor"] == member["runtimePack"]["flavor"]
                and target.get("origin") == member["runtimePack"].get("origin")
                and target.get("managedSha256") == member["runtimePack"].get("managedSha256")
                and ("coreLibSha256" not in target or target["coreLibSha256"] == member["runtimePack"]["coreLibSha256"])
                and target["framework"] == member["runtimePack"]["version"],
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
    if pals or "riscv64" in abis:
        for notice in ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]:
            require(any(path.startswith("licenses/dotnet/") and path.endswith("/" + notice) for path in assets),
                    f"Missing .NET pack notice {notice}")
    return project, assets, pals


def check_export(args):
    abis = args.abis.split(",")
    project, _, _ = exported_project(args, abis)
    print(json.dumps({"launcher": launcher_name(project), "abis": abis, "minSdk": args.min_sdk,
                      "inputSha256": project["inputSha256"], "window": project.get("window")}, indent=2))


def check(args):
    abis = args.abis.split(",")
    project, assets, pals = exported_project(args, abis) if args.exported else (
        {"applicationId": APP_ID, "app": LABEL, "targetSdk": 36}, ASSETS, {})
    activity = project.get("activity")
    window = project.get("window")
    badging = dump_apk(args, "badging")
    launcher = launcher_name(project)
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
        classes, bridge_dex = dex_classes(dexes, args.tools)
        if activity:
            activity = check_activity_apk(args, apk, activity)
            check_activity_dex(classes, bridge_dex, activity)
        else:
            if window is not None:
                check_window_apk(args, project)
            check_host(classes, window)
            if "arguments" in project:
                variants = resource_files(apk, dump_apk(args, "resources"), "raw/windaot_arguments")
                require(variants.keys() == {""}, "Expected only default arguments for all configurations")
                args_resource = json.loads(apk.read(variants[""]))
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
            embedded = (args.project / "native" / abi / "AndroidHost.h").is_file()
            library = check_library(abi, apk.read(name), args.readelf, args.exported,
                                    activity=activity, window=window, embedded=embedded)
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

    targets = compiled_targets(args, abis, window is not None)
    result = {"sha256": hashlib.sha256(args.apk.read_bytes()).hexdigest(), "minSdk": args.min_sdk,
              "targets": targets, "libraries": libraries, "assets": sorted(assets)}
    if activity:
        result["activity"] = activity
    if window is not None:
        result["window"] = window
    print(json.dumps(result, indent=2))


def compiled_targets(args, abis, window):
    sources = {"generated/generated.cpp", "AndroidHost.cpp"} if args.exported else {"fixture.cpp"}
    if window:
        sources.add("AndroidWindow.cpp")
    arches = {"arm64-v8a": "aarch64", "armeabi-v7a": "armv7", "x86": "i686", "x86_64": "x86_64",
              "riscv64": "riscv64"}
    targets = {}
    native = args.project.resolve() / "native"
    for path in (args.project / "app/.cxx").rglob("compile_commands.json"):
        abi = path.parent.name
        inputs = set()
        for entry in json.loads(path.read_text(encoding="utf-8")):
            src = Path(entry["file"])
            if src.name not in {"generated.cpp", "AndroidHost.cpp", "AndroidWindow.cpp", "fixture.cpp"}:
                continue
            require(abi in abis and src.is_relative_to(native / abi),
                    f"{src}: wrong ABI source directory for {path}")
            inputs.add(src.relative_to(native / abi).as_posix())
            command = entry["command"]
            require(re.findall(r"-std=(\S+)", command)[-1:] == ["c++11"], f"{src}: expected C++11")
            match = re.search(r"--target=(\S+android(?:eabi)?(\d+))\b", command)
            require(match and int(match[2]) == args.min_sdk and match[1].startswith(arches[abi] + "-"),
                    f"{src}: compiler target differs from manifest")
            require(targets.setdefault(abi, match[1]) == match[1], f"{src}: conflicting compiler targets")
        require(inputs == sources, f"{path}: unexpected compiled sources {inputs ^ sources}")
    require(targets.keys() == set(abis), f"Unexpected compiled ABIs {targets}")
    return targets


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(required=True)
    prepare = commands.add_parser("stage")
    prepare.set_defaults(action=stage)
    export = commands.add_parser("check-export", help="Check generated files before the Gradle build")
    export.set_defaults(action=check_export)
    inspect = commands.add_parser("check")
    inspect.set_defaults(action=check)
    inspect.add_argument("--exported", action="store_true",
                         help="Verify a WindAOT --android-project export instead of the JNI fixture")
    for command in (prepare, export, inspect):
        command.add_argument("project", type=Path)
        command.add_argument("--min-sdk", default=24, type=int)
        command.add_argument("--abis", default=",".join(MODERN))
    inspect.add_argument("apk", type=Path)
    inspect.add_argument("--tools", required=True, type=Path, help="Android SDK build-tools directory")
    inspect.add_argument("--readelf", required=True, type=Path, help="NDK llvm-readelf executable")
    args = parser.parse_args()
    args.action(args)


if __name__ == "__main__":
    main()
