"""Index generated desktop resolver calls before discarding generated C++."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import struct

from catalog import digest, require
from coff import BIGOBJ, MACHINE, tsv


# These describe the emitter's literal forms. Account for an unfamiliar
# form as a separate unresolved observation rather than guessing its name.
RESOLVER = re.compile(rb'\b(dn2cpp_pinvoke_resolve|dn2cpp_win_require_bcrypt|GetProcAddress|'
                      rb'GetModuleHandle(?:Ex)?[AW]?|LoadLibrary(?:Ex)?[AW]?)\s*\(')
LITERAL = rb'"((?:\\.|[^"\\])*)"'
LAZY = re.compile(rb'\s*' + LITERAL + rb',\s*' + LITERAL + rb',\s*' + LITERAL +
                  rb',\s*([01]),\s*(-?\d+),\s*([012])\s*[,)]')
HEADERS = "arch module entry assembly hasPath flags spelling cases resolver file line sha256 stdcall layout expression"
SIZE = re.compile(r"\(\(sizeof\(([a-zA-Z_0-9: *]+)\) \+ 3u\) & ~3u\)")


def stack_bytes(expression, sizes=None):
    """Recognize only the x86 expressions emitted by MethodCompiler.Newobj.cs."""
    found = LAZY.match(expression.encode(), len("dn2cpp_pinvoke_resolve("))
    if not found or found[0].endswith(b")"):
        return ""
    tail = expression.encode()[found.end():].decode().strip()
    if tail == "0);":
        return "0"
    if not tail.endswith(");"):
        return "?"
    size = 0
    for arg in re.split(r" \+ (?=\(\()", tail[:-2]):
        match = SIZE.fullmatch(arg)
        if not match:
            return "?"
        name = match[1].strip()
        if name.endswith("*") or re.fullmatch(r"u?int(?:8|16|32|ptr)_t|float|char16_t|bool", name):
            size += 4
        elif name in {"int64_t", "uint64_t", "double"}:
            size += 8
        elif sizes and name in sizes:
            size += (sizes[name] + 3) & ~3
        else:
            # In particular, don't guess the size of a marshalled struct.
            return "?"
    return str(size)


def calls(data):
    previous = 0
    line = 1
    for site in RESOLVER.finditer(data):
        line += data.count(b"\n", previous, site.start())
        previous = site.start()
        resolver = site[1].decode()
        end = data.find(b"\n", site.end())
        text = data[site.start():end if end >= 0 else len(data)].decode("utf-8").strip()
        fields = ("", "", "", "", "", "0")
        if resolver == "dn2cpp_pinvoke_resolve":
            if found := LAZY.match(data, site.end()):
                try:
                    fields = (*[json.loads(b'"' + raw + b'"') for raw in found.groups()[:3]],
                              *[raw.decode() for raw in found.groups()[3:]])
                except (UnicodeError, ValueError):
                    pass  # Non-JSON C++ escaping. Keep the complete expression for review.
        elif resolver == "dn2cpp_win_require_bcrypt":
            if found := re.compile(rb'\s*"(\w+)"\)').match(data, site.end()):
                fields = ("bcrypt.dll", found[1].decode(), "", "1", "2048", "0")
            elif data.startswith(b"const char*", site.end()):
                continue  # Forward declaration of the runtime helper.
        elif resolver == "GetProcAddress":
            if found := re.compile(rb'[^,\n]+,\s*"([-\w@?$]+)"\)').match(data, site.end()):
                fields = ("", found[1].decode(), "", "", "", "0")
        elif found := re.compile(rb'\s*L?"([\w.-]+\.dll)"', re.I).match(data, site.end()):
            fields = (found[1].decode(), "@load", "", "", "", "0")
        yield fields, resolver, line, text


def layout_key(root, types):
    key = digest(root / "generated.h") + "\n" + "\n".join(types)
    return hashlib.sha256(key.encode()).digest()


def layout_source(key, types):
    # Compile this small translation unit with the same include paths,
    # definitions and packing as the generated program. No linking or execution.
    values = [hex(v) + "u" for v in struct.unpack("<8I", key)]
    values.extend("sizeof(" + name + ")" for name in types)
    return ('#include "generated.h"\n'
            'static_assert(sizeof(void*) == 4, "Expected x86");\n'
            '#pragma section(".wsize", read)\n'
            '__declspec(allocate(".wsize")) extern const unsigned int windaot_sizes[] = {\n    ' +
            ",\n    ".join(values) + "\n};\n")


def layout_sizes(data, key, types):
    if data.startswith(b"\0\0\xff\xff"):
        require(data[12:28] == BIGOBJ, "Expected a COFF bigobj")
        machine, = struct.unpack_from("<H", data, 6)
        count, = struct.unpack_from("<I", data, 44)
        start = 56
    else:
        machine, count, _, _, _, optional = struct.unpack_from("<HHIIIH", data)
        require(not optional, "Expected an ordinary COFF object")
        start = 20
    require(machine == MACHINE["x86"] and start + count * 40 <= len(data), "Expected an x86 layout object")
    matches = []
    for i in range(count):
        pos = start + 40 * i
        if data[pos:pos+8] == b".wsize\0\0":
            size, offset = struct.unpack_from("<II", data, pos + 16)
            require(size == len(key) + 4 * len(types) and offset + size <= len(data),
                    "Wrong layout section size")
            matches.append(data[offset:offset+size])
    require(len(matches) == 1 and matches[0].startswith(key), "Wrong generated header or layout type list")
    values = struct.unpack_from(f"<{len(types)}I", matches[0], len(key))
    require(all(values), "Empty C++ type")
    return dict(zip(types, values))


def scan(projects, arch, output, source=None, obj=None):
    if source or obj:
        require(arch == "x86" and len(projects) == 1, "Layout evidence is per x86 desktop project")

    def records():
        for project in projects:
            spec = json.loads((project / "windaot.json").read_bytes())
            require(spec.get("platform") == "windows" and spec["target"] == arch and
                    spec["targetProfile"]["appModel"] == "desktop", f"Wrong target in {project}")
            root = project / "generated"
            files = sorted(path for path in root.rglob("*") if path.suffix in {".cpp", ".cc", ".c", ".h", ".hpp"})
            require(files, f"No generated sources under {root}")
            records = []
            for path in files:
                data = path.read_bytes()
                if not any(key in data for key in (b"dn2cpp_pinvoke_resolve", b"dn2cpp_win_require_bcrypt",
                                                    b"GetProcAddress", b"GetModuleHandle", b"LoadLibrary")):
                    continue
                checksum = digest(path)
                for fields, resolver, line, text in calls(data):
                    records.append((fields, resolver, path.relative_to(root).as_posix(), line, checksum, text))
            sizes, layout = {}, ""
            if source or obj:
                types = sorted({t for _, resolver, _, _, _, text in records if resolver == "dn2cpp_pinvoke_resolve"
                                and stack_bytes(text) == "?" for t in SIZE.findall(text)
                                if re.fullmatch(r"[A-Za-z_]\w*", t, re.ASCII)})
                key = layout_key(root, types)
                if source:
                    source.write_text(layout_source(key, types), encoding="ascii")
                if obj:
                    sizes = layout_sizes(obj.read_bytes(), key, types)
                    layout = digest(obj)
            for fields, resolver, file, line, checksum, text in records:
                stdcall = stack_bytes(text, sizes) if arch == "x86" and resolver == "dn2cpp_pinvoke_resolve" else ""
                yield (arch, *fields, spec["app"], resolver, file, line, checksum, stdcall, layout, text)
    tsv(output, HEADERS, records())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--arch", choices=("x86", "x64"), required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--layout-source", type=Path, help="Write x86 sizeof checks for one generated project")
    parser.add_argument("--layout-object", type=Path, help="Read the x86 COFF object from those checks")
    parser.add_argument("project", type=Path, nargs="+", help="Export directories containing windaot.json")
    args = parser.parse_args()
    scan(args.project, args.arch, args.out, args.layout_source, args.layout_object)
