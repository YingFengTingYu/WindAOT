"""Capture a single .NET 11 Android SDK NativeAOT response and its pre-link inputs."""
import argparse
import csv
import hashlib
import json
import re
import shutil
import struct
import subprocess
import tempfile
from collections import defaultdict
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree
from zipfile import BadZipFile, ZipFile


# The 37.2.31 NativeAOT SDK has no android-x86 runtime pack.
ABIS = {"arm64-v8a": ("arm64", 2, 183), "armeabi-v7a": ("arm", 1, 40), "x86_64": ("x64", 2, 62)}
# An APK input can include x86 libraries even though this workload cannot
# generate the main NativeAOT image for x86. Validate them before filtering.
ELF_ABIS = {abi: info[1:] for abi, info in ABIS.items()} | {"x86": (1, 3)}
ANDROID = "{http://schemas.android.com/apk/res/android}"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def single(items, label):
    values = list(items)
    require(len(values) == 1, f"Expected one {label}, got {len(values)}")
    return values[0]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def lines(path):
    return path.read_text(encoding="utf-8-sig").splitlines()


def portable(value):
    return PurePosixPath(value.strip('"').replace("\\", "/"))


def response(path, abi):
    flags = defaultdict(list)
    for line in lines(path):
        if line.startswith("-"):
            key, _, value = line.partition(":")
            flags[key].append(value)
        elif line:
            flags["input"].append(line)
    arch = ABIS[abi][0]
    rid = "android-" + arch
    # Microsoft.DotNet.ILCompiler.SingleEntry.targets uses armel for Bionic
    # ARM (softfp calling convention). The SDK and runtime packs use android-arm.
    ilc_arch = "armel" if abi == "armeabi-v7a" else arch
    require(flags["--targetos"] == ["android"] and flags["--targetarch"] == [ilc_arch],
            f"Response does not target {abi} (expected --targetos:android --targetarch:{ilc_arch})")
    require("--nativelib" in flags and "--export-unmanaged-entrypoints" in flags,
            "Expected an SDK NativeAOT shared-library input")
    entry = portable(single(flags["input"], "managed entry assembly"))
    require(entry.suffix == ".dll" and path.name == entry.stem + ".ilc.rsp", "Mismatched main assembly")
    mapping = single(flags["--typemap-entry-assembly"], "type map entry")
    settings = {}
    for option, key in (("--feature", "features"), ("--runtimeknob", "runtimeKnobs")):
        values = settings[key] = {}
        for text in flags[option]:
            name, separator, value = text.partition("=")
            require(name and separator and values.setdefault(name, value) == value, f"Conflicting {option}: {text}")
    knobs = settings["runtimeKnobs"]
    require(knobs.get("RUNTIME_IDENTIFIER") == rid and
            knobs.get("System.Runtime.InteropServices.TypeMappingEntryAssembly") == mapping,
            "SDK RID or type map disagrees with ILC")
    for key in ("IsNativeAotRuntime", "TrimmableTypeMap"):
        require(settings["features"].get("Microsoft.Android.Runtime.RuntimeFeature." + key) == "true",
                f"Missing SDK feature {key}")
    visible, hidden = [], []
    for value in flags["--generateunmanagedentrypoints"]:
        name, _, mode = value.partition(",")
        require(mode in ("", "HIDDEN"), f"Unexpected unmanaged export mode: {value}")
        (hidden if mode else visible).append(name)
    require("Microsoft.Android.Runtime.NativeAOT" in visible, "Missing Android unmanaged runtime entry")
    refs = {}
    for raw in flags["-r"]:
        source = portable(raw)
        require(source.suffix == ".dll" and source.stem and ":" not in source.name, f"Invalid reference: {raw}")
        require(refs.setdefault(source.name.casefold(), source) == source, f"Conflicting references: {source.name}")
    require(refs.get(entry.name.casefold()) == entry, "Main assembly absent from references")
    for name in [mapping, *visible, *hidden, *flags["--root"], *flags["--initassembly"]]:
        require((name + ".dll").casefold() in refs, f"Unknown root assembly: {name}")
    return dict(format="windaot-android-sdk-v1", abi=abi, rid=rid, assembly=entry.stem,
                typeMapEntryAssembly=mapping, unmanagedEntrypoints=visible, hiddenUnmanagedEntrypoints=hidden,
                roots=flags["--root"], initAssemblies=flags["--initassembly"],
                directPInvokes=flags["--directpinvoke"], **settings), list(refs.values())


def pack(source, rid):
    # Classify implementation packs by path, never by a DLL's System.* or Microsoft.* prefix.
    parts = [p.lower() for p in source.parts]
    require("microsoft.netcore.app" not in parts and "microsoft.netcore.app.ref" not in parts,
            f"Host framework or reference assembly: {source}")
    if "runtimes" not in parts:
        return None
    index = len(parts) - 1 - parts[::-1].index("runtimes")
    require(index + 2 < len(parts), f"Invalid runtime path: {source}")
    target = parts[index + 1]
    require(target in ("android", rid), f"Foreign runtime {target}: {source.name}")
    if index < 2:
        return None
    package, version = parts[index - 2:index]
    if package.startswith("microsoft.netcore.app.runtime."):
        require(package == "microsoft.netcore.app.runtime.nativeaot." + rid and target == rid
                and version.startswith("11.0."), f"Mixed .NET implementation pack: {source}")
        return "bcl", version
    if package.startswith("microsoft.android.runtime."):
        require(package in ("microsoft.android.runtime.37.android", "microsoft.android.runtime.nativeaot.37." + rid)
                and package.endswith("." + target), f"Mixed Android runtime pack: {source}")
        return "android", version
    return None


def read_managed(data, refs, root, project, maps):
    archive = project is None
    catalog = {}
    if archive:
        with (root / "origin/ilc-inputs.csv").open(encoding="utf-8-sig", newline="") as stream:
            for row in csv.DictReader(stream):
                require(row["file"] not in catalog, "Duplicate reference catalog row")
                catalog[row["file"]] = row
        require(set(catalog) == {r.name for r in refs}, "RSP and reference catalog differ")
    paths, selected, versions = {}, [], {}
    for ref in refs:
        if archive:
            row = catalog[ref.name]
            require(portable(row["source"]).parts[-len(ref.parts):] == ref.parts, f"Wrong source for {ref.name}")
            path = root / "managed" / ref.name
        else:
            path = project / Path(str(ref))
        sha = digest(path)
        if archive:
            require(row["sha256"].lower() == sha, f"Reference digest mismatch: {ref.name}")
        provenance = pack(ref, data["rid"])
        if provenance:
            kind, version = provenance
            key = kind + "Version"
            require(versions.setdefault(key, version) == version, f"Mixed {kind} versions")
        elif ref.stem == data["assembly"]:
            kind = "application"
        elif ref.name in maps:
            kind = "typeMap"
        elif ref.stem == "_Microsoft.Android.Resource.Designer":
            kind = "designer"
        else:
            kind = "dependency"
        require(ref.name not in ("System.Private.CoreLib.dll", "System.Runtime.dll") or kind == "bcl",
                f"Unexpected BCL origin: {ref}")
        item = dict(name=ref.stem, kind=kind, sha256=sha)
        if kind != "bcl":
            item["path"] = "managed/" + ref.name
            paths[item["path"]] = path
        selected.append(item)
    by_kind = {row["name"]: row["kind"] for row in selected}
    require(by_kind.get("System.Private.CoreLib") == "bcl" and by_kind.get("Mono.Android") == "android"
            and by_kind.get("Microsoft.Android.Runtime.NativeAOT") == "android"
            and by_kind.get(data["assembly"]) == "application"
            and by_kind.get(data["typeMapEntryAssembly"]) == "typeMap"
            and maps == {row["name"] + ".dll" for row in selected if row["kind"] == "typeMap"},
            "Incomplete SDK assembly set")
    data.update(versions, assemblies=selected)
    return paths


def manifest(data, path):
    xml = ElementTree.parse(path).getroot()
    sdk = single(xml.findall("uses-sdk"), "uses-sdk")
    data.update(packageName=xml.attrib["package"], minSdk=int(sdk.attrib[ANDROID + "minSdkVersion"]),
                targetSdk=int(sdk.attrib[ANDROID + "targetSdkVersion"]),
                permissions=[node.attrib[ANDROID + "name"] for node in xml if node.tag.startswith("uses-permission")])
    require(0 < data["minSdk"] <= data["targetSdk"], "Invalid SDK range")


def item_list(path):
    items = defaultdict(list)
    for line in lines(path):
        key, value = line.split("|", 1)
        items[key].append(value)
    return items


def check_elf(header, abi, kind, path):
    bits, machine = ELF_ABIS[abi]
    require(len(header) >= 20 and header[:6] == b"\x7fELF" + bytes([bits, 1]) and
            struct.unpack_from("<HH", header, 16) == (kind, machine), f"Wrong ELF type or ABI: {path}")
    if abi == "armeabi-v7a":
        # ELF32 e_flags. Require EABI5 and reject EF_ARM_ABI_FLOAT_HARD,
        # as in AndroidPackPal. Relocatable objects may have neither FP bit.
        require(len(header) >= 40 and struct.unpack_from("<I", header, 36)[0] & 0xff000400 == 0x05000000,
                f"Expected ARM EABI5 without hard-float calling convention: {path}")


def check_archive(path, abi):
    # The workload ships regular GNU archives. Check all object members,
    # including those referenced through the long filename table.
    with path.open("rb") as stream:
        require(stream.read(8) == b"!<arch>\n", f"Invalid SDK archive: {path}")
        count = 0
        while header := stream.read(60):
            require(len(header) == 60 and header[-2:] == b'`\n', f"Bad archive member: {path}")
            size = int(header[48:58])
            end = stream.tell() + size + size % 2
            require(size >= 0 and end <= path.stat().st_size, f"Truncated archive: {path}")
            if header[:16].strip() not in (b"/", b"//", b"/SYM64/"):
                check_elf(stream.read(min(size, 40)), abi, 1, path)
                count += 1
            stream.seek(end)
        require(count, f"Empty SDK archive: {path}")


def native_dependencies(items, app_outputs, soname, abi):
    # _IncludeNativeSystemLibraries promotes a previous SDK publish's .so to
    # FrameworkNativeLibrary. Only the SDK-declared output of this RID can be
    # discarded. Preserve explicit inputs even if the physical path is equal.
    output = Path(single(app_outputs, "SDK application output")) if app_outputs else None
    if output is not None:
        require(output.is_absolute() and output.name == soname, f"Wrong SDK application output: {output}")
    selected = {}
    for kind in ("native", "frameworkNative"):
        for raw in dict.fromkeys(items.get(kind, [])):
            # Older SDK captures stored only a path. Such inputs still have
            # to match the selected ABI, never infer a different ABI from ELF.
            declared, archive, source = raw.split("|", 2) if "|" in raw else (abi, "", raw)
            path = Path(source)
            name = archive or path.name
            require(declared in ELF_ABIS, f"Unknown SDK library ABI {declared}: {path}")
            require(path.is_absolute() and path.suffix == ".so" and name.endswith(".so")
                    and not any(c in name for c in "/\\:|"), f"Unsupported native input: {raw}")
            if kind == "frameworkNative" and path == output and declared == abi and name == soname:
                continue
            if declared == abi:
                require(name.casefold() != soname.casefold() and path != output,
                        f"Native input {path} conflicts with application library {soname}. "
                        "Check explicit JNI dependencies and regenerate SDK inputs in a clean copy.")
            # AndroidNativeLibrary collects all ABI directories. Reject mislabeled
            # or malformed libraries even if another ABI would normally omit them.
            with path.open("rb") as stream:
                check_elf(stream.read(40), declared, 3, path)
            if declared != abi:
                continue
            key = name.casefold()
            require(selected.setdefault(key, (path, name)) == (path, name),
                    f"Duplicate APK library {name}: {selected[key][0]} and {path}")
    return list(selected.values())


def native_link(data, paths, root, items):
    abi = data["abi"]
    info = dict(androidCodegenTarget=single(items["codegen"], "Java codegen"),
                nativeApi=int(single(items["nativeApi"], "workload API")),
                compileSdk=int(single(items["compileSdk"], "compile SDK")),
                objects=[], sources=[], archives=[], licenses=[])
    require(items["rid"] == [data["rid"]] and info["androidCodegenTarget"] == "XAJavaInterop1" and
            0 < info["nativeApi"] <= data["minSdk"] <= data["targetSdk"] <= info["compileSdk"],
            "Incompatible SDK native target, deployment level or Java generator")

    def add(path, key):
        name = f"native/{abi}/{path.name}"
        paths[name] = path
        info[key].append(name)

    for key, kind, suffix in (("objects", "object", "o"), ("sources", "source", "ll")):
        expected = [root / "android" / f"{stem}.{abi}.{suffix}" for stem in ("environment", "jni_init_funcs")]
        require([Path(p) for p in items[kind]] == expected, f"Missing or mixed SDK {key}")
        for path in expected:
            if kind == "object":
                with path.open("rb") as stream:
                    check_elf(stream.read(40), abi, 1, path)
            add(path, key)

    xa = Path(single(items["xa"], "Android native host archive"))
    crypto = Path(single(items["crypto"], "Android crypto PAL"))
    runtime_jar = single((paths[k] for k in data["jars"] if k.endswith("/java_runtime_trimmable.jar")), "runtime jar")
    require(xa.name == "libnaot-android.release-static-release.a" and
            pack(xa, data["rid"]) == ("android", data["androidVersion"]) and
            runtime_jar.parents[1].name == data["androidVersion"], "Mixed Android support packs")
    require(crypto.name == "libSystem.Security.Cryptography.Native.Android.a" and
            pack(crypto, data["rid"]) == ("bcl", data["bclVersion"]) and
            crypto.with_suffix(".jar") in [paths[k] for k in data["jars"]], "Mixed Android crypto PAL or jar")
    for path in (xa, crypto):
        check_archive(path, abi)
        add(path, "archives")
    for category, folder in (("host", xa.parents[3]), ("crypto", crypto.parents[3]), ("sdk", runtime_jar.parents[1])):
        for file in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
            name = f"licenses/{category}/{file}"
            paths[name] = folder / file
            info["licenses"].append(name)
    data["nativeLink"] = info


def collect(args):
    project_file = args.project.resolve(strict=True) if args.project else None
    project = project_file.parent if project_file else None
    require(bool(project) == bool(args.obj), "Use --project <csproj> and --obj <RID directory> together")
    root = (args.obj or args.reference).resolve(strict=True)
    rsp = single((root / ("native" if project else "link")).glob("*.ilc.rsp"), "ILC response")
    data, refs = response(rsp, args.abi)
    if project:
        require(project_file.is_file() and project_file.suffix == ".csproj", "Expected an Android .csproj")
        entry = single((p for p in refs if p.stem == data["assembly"]), "entry reference")
        require((project / str(entry)).resolve().parent == root, "Response belongs to another intermediate directory")
    bindings = root if project else root / "bindings"
    maps = root / "typemap" if project else bindings
    map_names = {portable(s).name for s in lines(maps / "typemap-assemblies.txt")}
    paths = read_managed(data, refs, root, project, map_names)
    runtime_peers = {portable(s).stem for s in lines(maps / "runtime-only-assemblies.txt")}
    require(runtime_peers <= {p.stem for p in refs}, "Missing runtime-only peer assembly")
    paths["manifest/AndroidManifest.xml"] = root / ("android" if project else "manifest") / "AndroidManifest.xml"
    manifest(data, paths["manifest/AndroidManifest.xml"])
    for name in ("acw-map.txt", "R.txt"):
        paths["bindings/" + name] = bindings / name
    java = [root / "android/src", root / "typemap/java"] if project else [root / "java"]
    for folder in java:
        for path in sorted(folder.rglob("*.java")):
            key = "java/" + path.relative_to(folder).as_posix()
            require(key not in paths, f"Duplicate generated wrapper: {key}")
            paths[key] = path
    for wrapper in lines(maps / "java-files.txt"):
        relative = portable(wrapper).as_posix().rpartition("/typemap/java/")[2]
        require("java/" + relative in paths, f"Missing generated Java wrapper: {relative}")
    for path in sorted((root / "res").rglob("*")):
        if path.is_file():
            paths[path.relative_to(root).as_posix()] = path
    runtime = paths["java/net/dot/jni/nativeaot/JavaInteropRuntime.java"].read_text(encoding="utf-8-sig")
    module = single(re.findall(r'NativeLibraryHelper\.loadLibrary\(\s*"([^"]+)"', runtime), "Java runtime module")
    require(module == data["assembly"], "Java loader and managed entry module disagree")
    data.update(module=module, soname="lib" + module + ".so", resourcePackage=None,
                source="sdk" if project else "reference", jars=[], referenceJars=[], nativeLibraries=[])
    if project:
        items = item_list(root / "windaot-sdk.txt")
        require(items["target"] == [module] and items["rid"] == [data["rid"]] and
                single(items["tfm"], "TFM").startswith("net11.0-android"), "SDK target mismatch")
        package = project / single(items["resources"], "packaged resources")
        with ZipFile(package) as archive:
            require({"resources.arsc", "AndroidManifest.xml"} <= set(archive.namelist()), "Invalid resource package")
        data["resourcePackage"] = "resources/packaged_resources"
        paths[data["resourcePackage"]] = package
        native = item_list(root / "windaot-native.txt")
        libraries = native_dependencies(items, native["appOutput"], data["soname"], args.abi)
        for index, (path, name) in enumerate(libraries):
            dest = f"nativeLibraries/{index}/{name}"
            paths[dest] = path
            data["nativeLibraries"].append(dest)
        for kind, key in (("jar", "jars"), ("referenceJar", "referenceJars"), ("source", "additionalJava")):
            for index, raw in enumerate(dict.fromkeys(items[kind])):
                path = project / raw
                dest = f"{key}/{index}/{path.name}"
                paths[dest] = path
                data.setdefault(key, []).append(dest)
        native_link(data, paths, root, native)
    else:
        # The frozen comparison archive lacks the original MSBuild Java input
        # list and packaged_resources. Never infer them from the signed APK.
        for jar in sorted((root / "java").glob("*.jar")):
            key = "jars" if jar.name == "java_runtime_trimmable.jar" else "referenceJars"
            dest = f"{key}/{len(data[key])}/{jar.name}"
            paths[dest] = jar
            data[key].append(dest)
        linker = single((root / "link").glob("ld.*.rsp"), "Android link response")
        require("-soname " + data["soname"] in lines(linker), "Wrong NativeAOT soname")
    require(any(name.endswith("/java_runtime_trimmable.jar") for name in data["jars"]), "Missing SDK runtime jar")
    data["javaSources"] = sum(key.startswith("java/") for key in paths)
    return data, paths


def write(data, paths, destination):
    output = destination.absolute()
    require(not output.exists(), f"Use a fresh capture directory: {output}")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        stage = Path(tmp) / "capture"
        hashes = {}
        for name, source in sorted(paths.items()):
            dest = stage / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            with source.open("rb") as src, dest.open("xb") as dst:
                shutil.copyfileobj(src, dst)
            hashes[name] = digest(dest)
        inputs = Path(tmp) / "inputs.txt"
        inputs.write_text("".join(str(stage / n) + "\n" for n in hashes if n.startswith("managed/")), encoding="utf-8")
        metadata = Path(tmp) / "metadata.json"
        subprocess.run(["dotnet", "run", "--file", Path(__file__).resolve().with_name("Inspect.cs"),
                        "--no-launch-profile", "--", inputs, metadata], cwd=tmp, check=True)
        details = json.loads(metadata.read_bytes())
        for item in data["assemblies"]:
            if "path" in item:
                require(item["sha256"] == hashes[item["path"]], f"Input changed: {item['name']}")
                item.update(details[item["name"]])
        (stage / "capture.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
        hashes["capture.json"] = digest(stage / "capture.json")
        (stage / "SHA256SUMS").write_text("".join(f"{sha}  {key}\n" for key, sha in sorted(hashes.items())),
                                            encoding="utf-8", newline="\n")
        stage.rename(output)
    print(f"Captured {data['assembly']} for {data['rid']} in {output}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--reference", type=Path)
    source.add_argument("--project", type=Path)
    parser.add_argument("--obj", type=Path)
    parser.add_argument("--abi", required=True, choices=ABIS)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        data, paths = collect(args)
        write(data, paths, args.output)
    except (KeyError, ValueError, OSError, BadZipFile, ElementTree.ParseError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"SDK capture failed: {error}\n")


if __name__ == "__main__":
    main()
