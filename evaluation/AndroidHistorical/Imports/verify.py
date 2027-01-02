"""Compare an Android library's direct imports to r16b or unified NDK stubs."""
import argparse
from dataclasses import asdict, dataclass
import os
from pathlib import Path
import re
import struct
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Toolchain.run import ROOT, TARGETS, digest, require, save

CHECK = ROOT / "src/WindAOT/templates/CheckElf.cmake"
REVISION = "16.1.4479499"
LOOKUPS = {"dlopen", "android_dlopen_ext", "dlsym", "dlvsym"}
TRIPLES = {
    "armeabi-v7a": "arm-linux-androideabi", "arm64-v8a": "aarch64-linux-android",
    "x86": "i686-linux-android", "x86_64": "x86_64-linux-android",
    "riscv64": "riscv64-linux-android",
}
ELF = {abi: (cpu, width, machine) for abi, (cpu, _, width, machine) in TARGETS.items()}
ELF["riscv64"] = ("riscv64", 8, 243)
ANDROID_PALS = {"libSystem.Globalization.Native.so", "libSystem.Security.Cryptography.Native.Android.so"}


@dataclass(frozen=True)
class Import:
    name: str
    binding: str
    version: str = ""
    provider: str = ""


def output(*cmd):
    result = subprocess.run(cmd, stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8",
                            env={**os.environ, "LC_ALL": "C"})
    require(not result.returncode and not result.stderr, f"{cmd[0]}: {result.stderr or result.stdout}")
    return result.stdout


def symbols(text):
    table = re.search(r"^Symbol table '\.dynsym' contains (\d+) entries:\n[^\n]*\n", text, re.M)
    require(table, "Missing .dynsym")
    count = int(table[1])
    rows = text[table.end():].splitlines()[:count]
    require(len(rows) == count and count, "Incomplete .dynsym")
    for i, row in enumerate(rows):
        fields = row.split()
        require(len(fields) >= 7 and fields[0] == f"{i}:", f"Unexpected dynamic symbol: {row}")
        if not i:
            require(fields[4] == "LOCAL" and fields[6] == "UND", "Missing null symbol")
            continue
        if fields[4] == "LOCAL":
            continue
        require(len(fields) == 8 and fields[4] in ("GLOBAL", "WEAK"), f"Unsupported dynamic symbol: {row}")
        yield i, fields[4], fields[5], fields[6], fields[7]


def versions(text, needed):
    # libc and libdl can both define LIBC. LLVM omits the version index from
    # --dyn-syms, so join .gnu.version to .gnu.version_r by numeric index.
    providers = {}
    pending = files = 0
    for row in text.splitlines():
        file = re.search(r"Version: 1\s+File: (\S+)\s+Cnt: (\d+)$", row)
        if file:
            require(not pending and file[1] in needed, f"Unexpected version need: {row}")
            library, pending = file[1], int(file[2])
            files += 1
        item = re.search(r"Name: (\S+)\s+Flags: .*?\s+Version: (\d+)$", row)
        if item:
            index = int(item[2])
            require(pending and index > 1 and index not in providers, f"Invalid version need: {row}")
            providers[index] = (library, item[1])
            pending -= 1
    count = re.findall(r"\(VERNEEDNUM\)\s+(\d+)", text)
    require(not pending and count == ([str(files)] if files else []), "Incomplete version requirements")
    if not providers:
        return {}, ()
    raw = text.partition("Hex dump of section '.gnu.version':\n")[2].partition("\n\n")[0]
    # Each hex dump line has four 8-digit words then ASCII. The last version
    # index may occupy only half a word. All seven ABIs are little-endian.
    words = "".join(re.findall(r"^[ \t]*0x[0-9a-f]+[ \t]+(.{35})", raw, re.M))
    data = bytes.fromhex(words)
    size = re.search(r"Symbol table '\.dynsym' contains (\d+) entries", text)
    require(size and len(data) == 2 * int(size[1]), "Incomplete version symbol table")
    return providers, struct.unpack(f"<{len(data) // 2}H", data)


def imports(text):
    needed = re.findall(r"\(NEEDED\)\s+Shared library: \[(.*?)\]", text)
    require(needed and len(needed) == text.count("(NEEDED)"), "Incomplete DT_NEEDED")
    providers, indices = versions(text, needed)
    result = []
    for i, binding, visibility, section, symbol in symbols(text):
        if section != "UND":
            continue
        require(visibility == "DEFAULT", f"Unexpected undefined visibility: {symbol}")
        name, _, version = symbol.partition("@")
        index = indices[i] & 0x7fff if indices else 1
        provider, tag = providers.get(index, ("", ""))
        require((index <= 1 or provider) and tag == version, f"Inconsistent symbol version: {symbol}")
        result.append(Import(name, binding, version, provider))
    return needed, result


def exports(reader, path, abi):
    with path.open("rb") as stream:
        header = stream.read(20)
    _, width, machine = ELF[abi]
    require(header[:7] == b"\x7fELF" + bytes([width // 4, 1, 1]) and
            struct.unpack_from("<HH", header, 16) == (3, machine), f"Wrong stub architecture: {path}")
    text = output(reader, "-W", "-d", "--dyn-syms", path)
    require(re.findall(r"\(SONAME\)\s+Library soname: \[(.*?)\]", text) == [path.name],
            f"Invalid stub SONAME: {path}")
    names = set()
    for _, _, visibility, section, symbol in symbols(text):
        if section == "UND" or visibility not in ("DEFAULT", "PROTECTED"):
            continue
        name, _, version = symbol.partition("@")
        # A single @ denotes a non-default version. An unversioned lookup
        # can use an unversioned definition or a default (@@) version.
        if not version or version.startswith("@"):
            names.add((name, ""))
        if version:
            names.add((name, version.lstrip("@")))
    return names


def catalog(ndk, reader, abi, api, needed):
    require(re.search(r"^Pkg\.Revision\s*=\s*16\.1\.4479499\s*$", (ndk / "source.properties").read_text(), re.M),
            f"Expected NDK {REVISION}")
    arch = {"armeabi": "arm", "armeabi-v7a": "arm", "arm64-v8a": "arm64"}.get(abi, abi)
    lib = "lib64" if arch in ("x86_64", "mips64") else "lib"
    folders = [(int(p.name[8:]), p / f"arch-{arch}" / "usr" / lib)
               for p in sorted((ndk / "platforms").glob("android-[0-9][0-9]"))]
    return inspect_folders(ndk, reader, abi, api, needed, folders)


def unified_catalog(ndk, reader, abi, api, needed):
    require(abi in TRIPLES, f"No unified NDK triple for {abi}")
    revision = re.search(r"^Pkg\.Revision\s*=\s*(\d+\.\d+\.\d+)\s*$",
                         (ndk / "source.properties").read_text(), re.M)
    require(revision and int(revision[1].split(".")[0]) >= 22, "Expected NDK r22 or newer")
    prebuilt = ndk / "toolchains" / "llvm" / "prebuilt"
    roots = list(prebuilt.glob("*/sysroot/usr/lib/" + TRIPLES[abi]))
    require(len(roots) == 1, f"Expected one installed sysroot for {abi}")
    folders = [(int(p.name), p) for p in roots[0].iterdir() if p.name.isdecimal()]
    levels, stubs = inspect_folders(ndk, reader, abi, api, needed, sorted(folders))
    return revision[1], levels, stubs


def inspect_folders(ndk, reader, abi, api, needed, folders):
    levels, stubs = {}, {}
    for level, folder in folders:
        if not folder.is_dir():
            continue
        paths = {p.name: p for p in folder.glob("*.so")}
        require("libc.so" in paths, f"Missing Bionic stubs: {folder}")
        levels[level], stubs[level] = {}, {}
        for name in needed:
            if name in paths:
                path = paths[name]
                levels[level][name] = exports(reader, path, abi)
                stubs[level][name] = dict(path=path.relative_to(ndk).as_posix(), sha256=digest(path))
    require(api in levels, f"Missing exact API {api} stubs for {abi}")
    return levels, stubs


def resolve(levels, needed, requirements, api):
    libraries = {}
    for library in needed:
        available = [level for level, libs in levels.items() if library in libs]
        libraries[library] = dict(present=api in available, firstSeen=min(available, default=None))
    strong, weak = [], []
    for item in requirements:
        candidates = [item.provider] if item.provider else needed
        matches, by_name = {}, []
        for level, libs in levels.items():
            for name in candidates:
                if name not in libs:
                    continue
                if (item.name, item.version) in libs[name]:
                    matches.setdefault(level, []).append(name)
                if (item.name, "") in libs[name]:
                    by_name.append(level)
        if api in matches:
            status = "matched"
        elif any(not libraries[name]["present"] for name in candidates):
            status = "missing-provider"
        elif api in by_name:
            status = "version-mismatch"
        elif matches and min(matches) > api:
            status = "later-stub"
        else:
            status = "not-in-selected-stubs"
        row = dict(**asdict(item), status=status, matchedBy=matches.get(api, []),
                   firstExact=min(matches, default=None), firstDefault=min(by_name, default=None))
        (weak if item.binding == "WEAK" else strong).append(row)
    passed = all(d["present"] for d in libraries.values()) and all(r["matchedBy"] for r in strong)
    return dict(passed=passed, needed=libraries, strong=strong, weak=weak,
                dynamicLookupImports=sorted({item.name for item in requirements} & LOOKUPS))


def verify(image, ndk, reader, abi, api, unified=False, pals=()):
    require(abi in (TRIPLES if unified else TARGETS), "Unsupported ABI for the selected NDK layout")
    before = digest(image)
    checked = output("cmake", f"-DWINDAOT_IMAGE={image}", f"-DWINDAOT_READELF={reader}",
                     "-DWINDAOT_PLATFORM=android", "-DLEGACY=" + ("OFF" if unified else "ON"),
                     f"-DWINDAOT_CPU={ELF[abi][0]}",
                     f"-DWINDAOT_ABI={abi}", f"-DWINDAOT_MIN_OS={api}", "-P", CHECK)
    text = output(reader, "-W", "-d", "--dyn-syms", "-V", image)
    if "(VERNEED)" in text:
        text += "\n" + output(reader, "-W", "-x", ".gnu.version", image)
    needed, requirements = imports(text)
    if unified:
        revision, levels, stubs = unified_catalog(ndk, reader, abi, api, needed)
    else:
        revision = REVISION
        levels, stubs = catalog(ndk, reader, abi, api, needed)
    bundled = {}
    for path in pals:
        name = path.name
        require(unified and name in ANDROID_PALS and name in needed and name not in bundled,
                f"Unexpected or repeated Android PAL: {name}")
        require(not any(name in libs for libs in levels.values()), f"Cannot replace an NDK library: {name}")
        # The locked Android PALs target API 24. Verify their own NDK imports
        # independently, then use only definitions exported by this exact file.
        require(api >= 24, "Android PAL requires API 24 or later")
        pal = verify(path, ndk, reader, abi, 24, unified=True)
        require(pal["passed"], f"Unresolved NDK dependency of {name}")
        levels[api][name] = exports(reader, path, abi)
        require(digest(path) == pal["sha256"], f"Changed Android PAL: {name}")
        bundled[name] = dict(sha256=pal["sha256"], api=pal["api"], strong=len(pal["strong"]),
                             weak=pal["weak"], stubs=pal["stubs"][24],
                             dynamicLookupImports=pal["dynamicLookupImports"])
    require(before == digest(image), "Image changed during inspection")
    report = dict(abi=abi, api=api, image=image.name, sha256=before, ndk=revision, stubs=stubs,
                  elfCheck=checked.strip(), checkSha256=digest(CHECK), readerSha256=digest(reader),
                  **resolve(levels, needed, requirements, api))
    if bundled:
        report["bundled"] = bundled
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--image", required=True, type=Path)
    parser.add_argument("--ndk", required=True, type=Path)
    parser.add_argument("--llvm-readelf", required=True, type=Path)
    parser.add_argument("--abi", required=True, choices=ELF)
    parser.add_argument("--unified", action="store_true", help="Use the unified LLVM sysroot (r22+)")
    parser.add_argument("--pal", action="append", type=Path, default=[],
                        help="Also check a bundled Android globalization or crypto .so (repeatable)")
    parser.add_argument("--api", required=True, type=int)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    report = verify(args.image.resolve(), args.ndk.resolve(), args.llvm_readelf.resolve(),
                    args.abi, args.api, args.unified, [p.resolve() for p in args.pal])
    save(args.out, report)
    for library, data in report["needed"].items():
        if not data["present"]:
            print("Missing DT_NEEDED stub:", library, "first seen:", data["firstSeen"])
    for kind in ("strong", "weak"):
        rows = report[kind]
        missing = [row for row in rows if not row["matchedBy"]]
        print(f"{kind}: {len(rows)} imports, {len(missing)} unmatched")
        for row in missing:
            print(" ", row["name"], row["version"], row["status"], "first exact:", row["firstExact"])
    print("Dynamic lookup targets not checked. Direct stub check:", "PASS" if report["passed"] else "FAIL")
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, RuntimeError, ValueError, struct.error) as error:
        print(f"Cannot verify imports: {error}", file=sys.stderr)
        sys.exit(2)
