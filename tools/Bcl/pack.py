"""Audit upstream implementation packages and assemble offline WindAOT runtime packs."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import tempfile
import urllib.request
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
LOCK = HERE.parents[1] / "src/WindAOT/Targets/net11.0.lock.json"
PREFIX = "microsoft.netcore.app.runtime."
CORE = "System.Private.CoreLib.dll"
NOTICES = ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")
ANDROID = ("libSystem.Native.so", "libSystem.Globalization.Native.so")
ANDROID_X86_PAL = "mono.android-x86"
ANDROID_CRYPTO = ("libSystem.Security.Cryptography.Native.Android.so",
                  "libSystem.Security.Cryptography.Native.Android.jar")
X86_GROUPS = {"native": ANDROID_CRYPTO, "globalization": ("libSystem.Globalization.Native.so",)}
LINUX = ("libSystem.Native.a", "libSystem.Globalization.Native.a",
         "libSystem.Security.Cryptography.Native.OpenSsl.a")
APPLE = ("libaotminipal.a", "libSystem.Native.a", "libSystem.Globalization.Native.a",
         "libSystem.Security.Cryptography.Native.Apple.a", "libSystem.Net.Security.Native.a")
APPLE_TARGETS = ("osx-arm64", "osx-x64", "ios-arm64", "iossimulator-arm64", "iossimulator-x64",
                 "maccatalyst-arm64", "maccatalyst-x64", "tvos-arm64", "tvossimulator-arm64", "tvossimulator-x64")
SOURCES = {"win": "win-x64", "linux": "linux-x64", "android": "android-arm64",
           "osx": "osx-arm64", "ios": "ios-arm64", "iossimulator": "iossimulator-arm64",
           "maccatalyst": "maccatalyst-arm64", "tvos": "tvos-arm64", "tvossimulator": "tvossimulator-arm64"}
# Only audited pure IL is shared on Apple platforms without workload packs.
# watchOS and tvOS lack GSS.framework. Their System.Net.Security IL must
# not import GSS for SslStream. Always build CoreLib and PAL for the exact RID.
MOBILE_IL = {"visionos": "ios", "visionossimulator": "iossimulator",
             "watchos": "tvos", "watchossimulator": "tvossimulator"}
CONTROLS = ("win-x64", "win-x86", "win-arm64", "linux-x64", "linux-arm", "linux-arm64",
            "android-arm", "android-arm64", "android-x64", *APPLE_TARGETS,
            "linux-musl-x64", "linux-musl-arm64", "linux-musl-arm", "linux-bionic-x64", "linux-bionic-arm64")
HEADER = ("version", "tfm", "runtimeCommit", "vmrCommit", "contract")
FORMAT = "windaot-runtime-v1"


def require(value, message):
    if not value:
        raise ValueError(message)


def unique(items):
    result = {}
    for key, value in items:
        require(key not in result, f"Duplicate property: {key}")
        result[key] = value
    return result


def read(file):
    return json.loads(file.read_bytes(), object_pairs_hook=unique)


def write(file, data):
    with file.open("x", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, sort_keys=True, indent=2)
        f.write("\n")


def digest(data):
    return hashlib.sha256(data).hexdigest()


def inventory(files):
    h = hashlib.sha256()
    for name, sha in sorted(files.items()):
        h.update(name.encode() + b"\0" + bytes.fromhex(sha))
    return h.hexdigest()


def package(args, lock, suffix, *, audit=False):
    version = lock["version"]
    name = PREFIX + suffix
    rel = Path(name) / version / f"{name}.{version}.nupkg"
    paths = [root / rel for root in args.packages]
    path = next((p for p in paths if p.is_file()), paths[0])
    def check(p):
        if audit:
            subprocess.run(["dotnet", "nuget", "verify", p, "--all", "--certificate-fingerprint",
                            lock["authorCertificate"], "-v:q"], check=True)
        else:
            require(sha512(p) == lock["packages"][suffix]["sha512"], f"Package digest mismatch: {p}")
    if path.is_file():
        check(path)
    else:
        require(args.download, f"Missing {rel}. Supply --packages or opt into --download.")
        # Do not install partial packages into a global NuGet cache.
        path = args.download / rel
        if path.is_file():
            check(path)
            return path
        path.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=path.parent) as tmp:
            candidate = Path(tmp) / path.name
            url = "https://api.nuget.org/v3-flatcontainer/" + rel.as_posix()
            print("Fetching", url, flush=True)
            with urllib.request.urlopen(url, timeout=90) as r, candidate.open("xb") as w:
                shutil.copyfileobj(r, w)
            check(candidate)
            candidate.rename(path)
    return path


def sha512(file):
    # Xcode's command-line tools can still ship Python 3.9 without file_digest.
    h = hashlib.sha512()
    with file.open("rb") as f:
        for block in iter(lambda: f.read(1024 * 1024), b""):
            h.update(block)
    return base64.b64encode(h.digest()).decode()


def x86_groups(args, baseline=None):
    # An audit must retain every previously locked group, even without
    # command-line switches. Only creation has an empty default selection.
    existing = (baseline or {}).get("packages", {}).get(ANDROID_X86_PAL, {})
    requested = {"native": getattr(args, "android_x86_crypto", False),
                 "globalization": getattr(args, "android_x86_globalization", False)}
    return [key for key in X86_GROUPS if key in existing or requested[key]]


def payload(nupkg, lock, suffix):
    rid = "android-x86" if suffix == ANDROID_X86_PAL else suffix.removeprefix("nativeaot.")
    native = "runtimes/" + rid + "/native/"
    managed = "runtimes/" + rid + "/lib/" + lock["tfm"] + "/"
    with ZipFile(nupkg) as z:
        require(len(set(z.namelist())) == len(z.namelist()), "Duplicate ZIP entry")
        rev = z.read("Microsoft.NETCore.App.versions.txt").decode("utf-8-sig").splitlines()
        require(rev == [lock["vmrCommit"], lock["version"]], f"Wrong product revision: {nupkg}")
        if suffix == ANDROID_X86_PAL:
            # Only native assets. Keep the source CoreLib and both existing IL layers.
            pal = {name: z.read(native + name) for names in X86_GROUPS.values() for name in names}
            return {}, pal, {name: z.read(name) for name in NOTICES}
        libraries = {}
        for entry in z.namelist():
            if entry.startswith(managed) and entry.endswith(".dll"):
                name = entry[len(managed):]
                require(name.isascii() and name[0].isalnum() and
                        all(c.isalnum() or c in "-_." for c in name), f"Invalid name {entry}")
                libraries[name] = z.read(entry)
        aot = suffix != rid
        require((CORE in libraries) != aot and len(libraries) == (180 if aot else 181),
                f"Unexpected library inventory: {suffix}")
        pal = ANDROID if rid.startswith("android-") else ()
        if pal:
            # The XA host uses the NativeAOT archive. Standalone exports load
            # the CoreCLR shared library only after its Java classes are present.
            pal += ("libSystem.Security.Cryptography.Native.Android.a",) if aot else ANDROID_CRYPTO
        if rid.startswith("linux-"):
            # OPENSSL is a separately deployed, lazy PAL. Pin it to the CoreCLR
            # runtime package. AUTO archives come from the NativeAOT package.
            pal = LINUX if aot else ("libSystem.Security.Cryptography.Native.OpenSsl.so",)
        if aot and rid in APPLE_TARGETS:
            # No GSS.framework or libSystem.Net.Security.Native on tvOS.
            pal = tuple(name for name in APPLE if not (
                rid.startswith("tvos") and name == "libSystem.Net.Security.Native.a"))
        return libraries, {name: z.read(native + name) for name in pal}, {name: z.read(name) for name in NOTICES}


def hashes(data):
    return {name: digest(blob) for name, blob in data.items()}


def stage(folder, files):
    folder.mkdir(parents=True)
    for name, contents in files.items():
        (folder / name).write_bytes(contents)


def platform(rid):
    return "android" if rid.startswith("windaot-experimental-android-") else rid.split("-")[0]


def audited_cores(root, lock):
    records = {}
    for file in sorted(root.glob("*/corelib.json")):
        rid = file.parent.name
        record = read(file)
        for key in ("version", "runtimeCommit", "vmrCommit"):
            require(record[key] == lock[key], f"Wrong {key} for {rid}")
        require(record["target"] == rid and record["delaySigned"] is True and "CORECLR" in record["defines"]
                and "MONO" not in record["defines"], f"Wrong CoreLib flavor or identity for {rid}")
        audit_file = file.with_name("audit.json")
        require(digest(audit_file.read_bytes()) == record["auditSha256"], f"Changed audit for {rid}")
        metadata = read(audit_file)["metadata"]
        require(metadata["WindAOT.Target"] == rid and metadata["WindAOT.RuntimeCommit"] == lock["runtimeCommit"]
                and metadata["WindAOT.VmrCommit"] == lock["vmrCommit"], f"Wrong CoreLib audit identity for {rid}")
        sha = digest(file.with_name(CORE).read_bytes())
        require(sha == record["sha256"], f"Changed source CoreLib for {rid}")
        records[rid] = sha
    require(records and len(records) == len(list(root.glob("*/" + CORE))), "Missing source build records")
    return records


def audit_x86_pals(args, lock, candidate):
    groups = x86_groups(args, lock)
    if not groups:
        return
    path = package(args, lock, ANDROID_X86_PAL, audit=True)
    _, pal, notices = payload(path, lock, ANDROID_X86_PAL)
    donor = candidate["packages"]["nativeaot." + SOURCES["android"]]
    require(hashes(notices) == donor["notices"], "Different notices for the Android x86 PAL")
    item = {key: {name: digest(pal[name]) for name in X86_GROUPS[key]} for key in groups}
    candidate["packages"][ANDROID_X86_PAL] = dict(sha512=sha512(path), **item)


def audit(args, lock):
    # The audit writes an unapproved candidate. An upgrade must review the
    # inventory and pin fresh CoreLib builds before replacing the embedded lock.
    candidate = {key: lock[key] for key in (*HEADER, "authorCertificate")}
    candidate.update(packages={}, layers={}, coreLibs={})
    args.out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(dir=args.out) as tmp:
        inputs = []
        for rid in CONTROLS:
            for suffix in (rid, "nativeaot." + rid):
                path = package(args, lock, suffix, audit=True)
                dlls, pal, notices = payload(path, lock, suffix)
                item = dict(sha512=sha512(path), managed=inventory(hashes(dlls)),
                            native=hashes(pal), notices=hashes(notices))
                if CORE in dlls:
                    item["coreLib"] = digest(dlls[CORE])
                else:
                    stage(Path(tmp) / rid, dlls)
                    inputs.append(f"{rid}={Path(tmp) / rid}")
                candidate["packages"][suffix] = item
        audit_x86_pals(args, lock, candidate)
        raw = args.out / "libraries.json"
        subprocess.run(["dotnet", args.auditor, "--out", raw, *inputs], check=True)
        report = read(raw)
        tables = report["packs"]
        common = report["candidates"]
        for os_name, source in SOURCES.items():
            group = [name for name in CONTROLS if platform(name) == os_name]
            table = tables[source]
            for rid in group:
                require(table.keys() == tables[rid].keys(), f"Different library inventories for {source}/{rid}")
                for name, row in table.items():
                    for field in ("portable", "metadata", "il", "resources", "fieldData"):
                        require(row["portable"] and row[field] == tables[rid][name][field],
                                f"Review platform-specific library {rid}/{name}: {field}")
        for layer, source in {"common": "linux-x64", **SOURCES}.items():
            members = {name: row["sha256"] for name, row in tables[source].items()
                       if (name in common) == (layer == "common")}
            candidate["layers"][layer] = dict(source="nativeaot." + source, sha256=inventory(members))
        for name, donor in MOBILE_IL.items():
            candidate["layers"][name] = candidate["layers"][donor]
        candidate["common"] = common
        # Names define the net11.0 compatibility boundary, independently of file
        # hashes. The facades also forward types from optional NuGet packages.
        names = set(tables["linux-x64"]) | {CORE}
        candidate["platformLibraries"] = sorted(names - set(common))
        references = {ref for table in tables.values() for row in table.values() for ref in row["references"]}
        candidate["optionalReferences"] = sorted(references - {name[:-4] for name in names})
        if args.cores:
            candidate["coreLibs"] = audited_cores(args.cores, lock)
        write(args.out / "candidate.lock.json", candidate)


def manifest(lock, rids, source):
    result = {key: lock[key] for key in HEADER}
    result.update(format=FORMAT, targets={})
    for rid in rids:
        require(rid not in result["targets"], f"Repeated target: {rid}")
        origin = "source" if source else "official"
        if source:
            require(rid in lock["coreLibs"], f"No audited source CoreLib for {rid}")
            core = lock["coreLibs"][rid]
            layers = [lock["layers"][name]["sha256"] for name in ("common", platform(rid))]
        else:
            require(rid in CONTROLS, f"No official package for {rid}. Supply --cores.")
            item = lock["packages"][rid]
            core = item["coreLib"]
            layers = [item["managed"]]
        result["targets"][rid] = dict(origin=origin, coreLib=core, layers=layers)
    return result


def native_package(rid, x86_pal=False):
    if rid == "android-x86" and x86_pal:
        return ANDROID_X86_PAL
    if rid in CONTROLS:
        if rid.startswith("android-"):
            return rid
        if rid.startswith("linux-") or rid in APPLE_TARGETS:
            return "nativeaot." + rid
    return None


def create(args, lock):
    if args.all:
        args.target = list(lock["coreLibs"]) if args.cores else CONTROLS
    doc = manifest(lock, args.target, args.cores is not None)
    require(doc["targets"], "No audited targets for the selected flavor")
    groups = x86_groups(args)
    require(not groups or (args.cores is not None and "android-x86" in doc["targets"]),
            "--android-x86-crypto/--android-x86-globalization require --cores and an android-x86 target")
    args.out.parent.mkdir(parents=True, exist_ok=True)
    require(not args.out.exists(), f"Output exists: {args.out}")
    with tempfile.TemporaryDirectory(dir=args.out.parent) as tmp:
        root = Path(tmp) / "pack"
        staged, notices, natives = set(), {}, {}

        def load(suffix):
            libs, natives[suffix], notices[suffix] = payload(package(args, lock, suffix), lock, suffix)
            return libs

        for rid, target in sorted(doc["targets"].items()):
            base = root / "targets" / rid
            if args.cores:
                for layer in ("common", platform(rid)):
                    info = lock["layers"][layer]
                    if info["sha256"] in staged:
                        continue
                    suffix = info["source"]
                    libs = load(suffix)
                    selected = {name: value for name, value in libs.items()
                                if (name in lock["common"]) == (layer == "common")}
                    require(inventory(hashes(selected)) == info["sha256"], f"Layer mismatch: {layer}")
                    stage(root / "layers" / info["sha256"], selected)
                    staged.add(info["sha256"])
                src = args.cores / rid / CORE
                data = src.read_bytes()
                require(not src.is_symlink() and digest(data) == target["coreLib"], f"Unapproved source build: {src}")
                stage(base, {CORE: data})
                suffix = lock["layers"][platform(rid)]["source"]
            else:
                libs = load(rid)
                stage(root / "layers" / target["layers"][0], libs)
                suffix = rid
            stage(base / "notices", notices[suffix])
            if native := native_package(rid, bool(groups)):
                if native not in natives:
                    load(native)
                pal = natives[native]
                if native == ANDROID_X86_PAL:
                    pal = {name: pal[name] for key in groups for name in X86_GROUPS[key]}
                stage(base / "native", pal)
        write(root / "windaot-runtime.json", doc)
        verify(root, lock)
        root.rename(args.out)


def verify(root, lock):
    def scan(folder):
        for path in folder.iterdir():
            info = path.lstat()
            require(not stat.S_ISLNK(info.st_mode) and
                    not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
                    f"Unexpected link in runtime pack: {path}")
            if stat.S_ISDIR(info.st_mode):
                yield from scan(path)
            else:
                require(stat.S_ISREG(info.st_mode), f"Unexpected pack entry: {path}")
            yield path

    require(root.is_dir() and not root.is_symlink() and
            not getattr(root.lstat(), "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT,
            f"Expected a runtime pack directory: {root}")
    entries = set(scan(root))
    doc = read(root / "windaot-runtime.json")
    require(doc["targets"], "Empty target catalogue")
    layouts = {t["origin"] for t in doc["targets"].values()}
    require(len(layouts) == 1 and doc == manifest(lock, doc["targets"], layouts == {"source"}),
            "Manifest differs from the locked baseline")
    files = {"windaot-runtime.json"}
    layers = {}
    for rid, target in doc["targets"].items():
        base = root / "targets" / rid
        for sha in target["layers"]:
            if sha not in layers:
                folder = root / "layers" / sha
                rows = {path.name: digest(path.read_bytes()) for path in folder.glob("*.dll")}
                require(inventory(rows) == sha, f"Invalid layer {folder}")
                layers[sha] = rows
                files.update(f"layers/{sha}/{name}" for name in rows)
        suffix = rid
        if target["origin"] == "source":
            suffix = lock["layers"][platform(rid)]["source"]
            require(digest((base / CORE).read_bytes()) == target["coreLib"], f"Wrong CoreLib for {rid}")
            files.add(f"targets/{rid}/{CORE}")
        groups = [("notices", lock["packages"][suffix]["notices"])]
        if native := native_package(rid, (base / "native").exists()):
            record = lock["packages"][native]
            if native == ANDROID_X86_PAL:
                for key, names in X86_GROUPS.items():
                    if any((base / "native" / name) in entries for name in names):
                        groups.append(("native", record[key]))
            else:
                groups.append(("native", record["native"]))
        for folder, group in groups:
            for name, sha in group.items():
                require(digest((base / folder / name).read_bytes()) == sha, f"{rid}: changed {name}")
                files.add(f"targets/{rid}/{folder}/{name}")
    expected = {root / name for name in files}
    expected.update(root / p for name in files for p in Path(name).parents if p != Path("."))
    require(entries == expected, f"Unexpected or missing pack entries: {sorted(entries ^ expected)[:3]}")
    print(f"PASS {lock['version']}, {len(doc['targets'])} targets, {len(layers)} layers, {len(files)} files")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    scan = commands.add_parser("audit", help="Verify official packages and produce a candidate lock for review")
    scan.add_argument("--auditor", type=Path, required=True)
    scan.add_argument("--baseline", type=Path, default=LOCK, help="Reviewed version/commit/certificate header")
    build = commands.add_parser("create", help="Assemble pinned packages into a new, movable directory")
    targets = build.add_mutually_exclusive_group(required=True)
    targets.add_argument("--target", action="append", help="Repeat for multiple implementation IDs")
    targets.add_argument("--all", action="store_true", help="Include all targets in the selected flavor")
    for cmd in (scan, build):
        cmd.add_argument("--android-x86-crypto", action="store_true",
                         help="Include the API 24 Android x86 JNI cryptography PAL for source-built packs")
        cmd.add_argument("--android-x86-globalization", action="store_true",
                         help="Include the API 24 Android x86 ICU PAL for source-built packs")
        cmd.add_argument("--packages", type=Path, action="append", default=[], help="NuGet-format cache, repeatable")
        cmd.add_argument("--download", type=Path, help="Opt into fetching missing archives into a separate directory")
        cmd.add_argument("--cores", type=Path, help="Root of audited CoreCLR IL-only source builds")
        cmd.add_argument("--out", type=Path, required=True)
    commands.add_parser("verify").add_argument("directory", type=Path)
    args = parser.parse_args()
    if args.command == "verify":
        verify(args.directory, read(LOCK))
        return
    if not args.packages:
        args.packages = [Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages")]
    if args.command == "audit":
        audit(args, read(args.baseline))
    else:
        create(args, read(LOCK))


if __name__ == "__main__":
    main()
