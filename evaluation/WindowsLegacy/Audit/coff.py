"""COFF member inventory. Undefined externals are candidates, never proof of a PE import.

See https://learn.microsoft.com/windows/win32/debug/pe-format (Archive and Import Library formats).
"""
import argparse
from collections import Counter, defaultdict
import csv
from pathlib import Path
import re
import struct

from catalog import digest, require


MACHINE = {"x86": 0x14c, "x64": 0x8664, "arm32": 0x1c4, "arm64": 0xaa64}
BIGOBJ = bytes.fromhex("c7a1bad1eebaa94baf20faf66aa4dcb8")


def tsv(path, fields, rows):
    header = fields.split()
    with path.open("w", encoding="utf-8", newline="") as output:
        writer = csv.writer(output, delimiter="\t", lineterminator="\n")
        writer.writerow(header)
        for row in rows:
            if len(row) != len(header):
                raise ValueError(f"Bad record: {row}")
            writer.writerow(row)


def cstring(data, offset):
    require(0 <= offset < len(data), "Invalid string offset")
    end = data.index(b"\0", offset)
    return data[offset:end].decode("ascii", "backslashreplace")


def members(data):
    require(data.startswith(b"!<arch>\n"), "Not an archive")
    pos = 8
    names = b""
    while pos < len(data):
        require(data[pos+58:pos+60] == b"`\n", "Invalid member header")
        name = data[pos:pos+16].rstrip().decode("ascii")
        size = int(data[pos+48:pos+58])
        pos += 60
        require(0 <= size <= len(data) - pos, "Invalid member size")
        content = data[pos:pos+size]
        if name == "//":
            names = content
        elif name not in ("/", "/<ECSYMBOLS>/"):
            if name.startswith("/"):
                start = int(name[1:])
                stop = re.search(b"\x00|/\n", names[start:])
                require(stop, "Missing long name")
                name = names[start:start+stop.start()].decode("utf-8", "backslashreplace")
            else:
                name = name.rstrip("/")
            yield name, content
        pos += size + (size & 1)


def short_import(data, machine):
    if not data.startswith(b"\0\0\xff\xff") or data[4:6] != b"\0\0":
        return None
    target, _, size, ordinal, flags = struct.unpack_from("<HIIHH", data, 6)
    require(target == machine and size <= len(data) - 20, "Invalid import machine or size")
    payload = data[20:20+size]
    public = cstring(payload, 0)
    library = cstring(payload, len(public) + 1)
    kind = (flags >> 2) & 7
    if kind == 0:
        entry = "#" + str(ordinal)
    elif kind == 1:
        entry = public
    elif kind in (2, 3):
        entry = re.sub(r"^[?@_]", "", public)
        if kind == 3:
            entry = entry.partition("@")[0]
    elif kind == 4:
        entry = cstring(payload, len(public) + len(library) + 2)
    else:
        raise ValueError(f"Unknown import kind {kind}")
    return public, library.lower(), entry


def object_data(data, machine):
    if data.startswith(b"\0\0\xff\xff"):
        require(data[12:28] == BIGOBJ, "Unsupported anonymous or LTCG object")
        target, = struct.unpack_from("<H", data, 6)
        sections, table, count = struct.unpack_from("<III", data, 44)
        start, stride = 56, 20
    else:
        target, sections, _, table, count, optional = struct.unpack_from("<HHIIIH", data)
        start, stride = 20 + optional, 18
    require(start + sections * 40 <= len(data), "Truncated section table")
    # MSVC oldnames.lib and the CRT alias members use IMAGE_FILE_MACHINE_UNKNOWN
    # for pure directives or CodeView. Never accept a neutral code or data section.
    neutral = target == 0 and sections > 0 and all(
        data[p:p+8] in (b".drectve", b".debug$S") for p in range(start, start + sections * 40, 40))
    require(target == machine or neutral, f"Wrong object machine 0x{target:x}")
    strings = table + count * stride
    require(strings <= len(data), "Truncated symbol table")
    undefined, defined = set(), set()
    i = 0
    while i < count:
        pos = table + i * stride
        storage, aux = struct.unpack_from("BB", data, pos + stride - 2)
        if storage in (2, 105):  # External and weak external
            name = data[pos:pos+8]
            if name[:4] == b"\0\0\0\0":
                name = cstring(data, strings + int.from_bytes(name[4:], "little"))
            else:
                name = name.rstrip(b"\0").decode("ascii", "backslashreplace")
            value, section = struct.unpack_from("<Ih" if stride == 18 else "<Ii", data, pos + 8)
            if section == 0 and not value:
                undefined.add((name, "weak" if storage == 105 else "undefined"))
            elif section > 0:
                defined.add(name)
        i += 1 + aux
    require(i == count, "Invalid auxiliary symbol count")
    directives, literals = set(), set()
    for pos in range(start, start + sections * 40, 40):
        label = data[pos:pos+8].rstrip(b"\0")
        size, ptr = struct.unpack_from("<II", data, pos + 16)
        if not size or not ptr:
            continue
        require(ptr + size <= len(data), "Truncated object section")
        if label == b".drectve":
            directives.update(re.findall(r'[-/](?:delayload|defaultlib|alternatename):(?:"[^"]+"|[^\s\0]+)',
                                         data[ptr:ptr+size].decode("ascii", "replace"), re.I))
        elif label.startswith((b".rdata", b".data")):
            raw = data[ptr:ptr+size]
            # Retain string candidates. The owning object may never be selected.
            for match in re.finditer(rb"[A-Za-z_][\w@.-]{2,191}\0", raw):
                literals.add(match[0][:-1].decode("ascii"))
            for match in re.finditer(rb"(?:[a-zA-Z0-9_.-]\0){3,191}\0\0", raw):
                literals.add(match[0][:-2].decode("utf-16-le"))
    return undefined, defined, directives, literals


def undress(public, arch):
    return re.sub(r"^_|@\d+$", "", public) if arch == "x86" else public


def sdk_map(root, arch, requested):
    # Prefer the same import libraries as the build. Keep all alternatives,
    # e.g. a public name provided by more than one Windows DLL.
    records = defaultdict(set)
    by_name = defaultdict(set)
    sources = []
    for path in sorted(root.glob("*.lib")):
        if path.stem.lower() not in requested:
            continue
        found = 0
        for _, data in members(path.read_bytes()):
            item = short_import(data, MACHINE[arch])
            if not item:
                continue
            public, module, entry = item
            records[public].add((module, entry))
            if not entry.startswith("#"):
                by_name[entry].add(module)
            found += 1
        sources.append((path.name, digest(path), found))
    require(records, "No short imports found in Windows SDK directory")
    return records, by_name, sources


def scan(arch, sdk, paths, out, modules):
    requested = {Path(m).stem.lower() for m in modules}
    requested.update(("synchronization", "runtimeobject", "delayimp", "mswsock", "uuid"))
    records, names, sdk_files = sdk_map(sdk, arch, requested)
    out.mkdir(parents=True, exist_ok=True)
    tsv(out / "sdk.tsv", "library sha256 short_imports", sdk_files)
    # Keep the full name index before processing the project's own libraries.
    # Source probes may reference late-bound names with no COFF relocation.
    tsv(out / "sdk-symbols.tsv", "symbol module entry",
        ((public, module, entry) for public in sorted(records)
         for module, entry in sorted(records[public])))
    candidates, directives, strings, objects, libraries = [], [], [], [], []
    defined = set()
    for path in paths:
        counters = Counter()
        for index, (member, data) in enumerate(members(path.read_bytes())):
            info = (path.name, index, member)
            try:
                imp = short_import(data, MACHINE[arch])
                if imp:
                    public, module, entry = imp
                    records[public].add((module, entry))
                    candidates.append((*info, "short-import", public, module, entry))
                    counters["import"] += 1
                    continue
                refs, defs, commands, values = object_data(data, MACHINE[arch])
            except (ValueError, struct.error) as error:
                objects.append((*info, "unverified", str(error)))
                counters["unverified"] += 1
                continue
            defined.update(defs)
            counters["object"] += 1
            objects.append((*info, "object", len(refs)))
            directives.extend((*info, flag) for flag in sorted(commands))
            resolver = any(undress(sym.removeprefix("__imp_"), arch) == "GetProcAddress" for sym, _ in refs)
            for value in sorted(values):
                if value.lower().endswith(".dll") or value in names or resolver:
                    strings.append((*info, "resolver" if resolver else "literal", value,
                                    ",".join(sorted(names.get(value, ())))))
            for symbol, kind in sorted(refs):
                public = symbol.removeprefix("__imp_")
                if public in records:
                    for module, entry in sorted(records[public]):
                        candidates.append((*info, kind, symbol, module, entry))
                elif symbol != public:
                    # Preserve both sides of CRT oldnames aliases. They refer
                    # to CRT symbols, not system DLL import descriptors.
                    scope = "crt-alias" if path.name.lower() == "oldnames.lib" else "unresolved"
                    candidates.append((*info, scope, symbol, "", undress(public, arch)))
        libraries.append((path.name, digest(path), counters["object"], counters["import"], counters["unverified"]))
    rows = [(*row[:3], "defined-in-set", *row[4:]) if row[4] in defined and row[3] != "short-import" else row
            for row in candidates]
    prefix = "archive index member "
    tsv(out / "archives.tsv", "arch archive sha256 objects imports unverified",
        ((arch, *row) for row in libraries))
    tsv(out / "objects.tsv", prefix + "state detail", objects)
    tsv(out / "candidates.tsv", prefix + "kind symbol module entry", rows)
    tsv(out / "strings.tsv", prefix + "kind literal providers", strings)
    tsv(out / "directives.tsv", prefix + "directive", directives)
    print(arch, len(libraries), "archives,", len(objects), "members,", len(rows), "potential references,",
          sum(r[-1] for r in libraries), "unverified members")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--arch", required=True, choices=MACHINE)
    parser.add_argument("--sdk", type=Path, required=True, help="SDK um/<arch> import library directory")
    parser.add_argument("--modules", type=Path, default=Path(__file__).with_name("modules.txt"))
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("libraries", nargs="+", type=Path)
    args = parser.parse_args()
    scan(args.arch, args.sdk, args.libraries, args.out, args.modules.read_text(encoding="ascii").splitlines())
