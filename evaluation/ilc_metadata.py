#!/usr/bin/env python3
"""Export NativeAOT ILC --metadatalog descriptions in owner/member order.

The CSV-like log contains shared NativeFormat records. A Method handle is NOT
an ECMA token, a machine-code body, a closed instantiation or an InvokeMap
entry. Retain each TypeDefinition -> member edge, even for shared records.
Compatible with .NET 11.0.1. Sources under src/coreclr/tools/aot/
ILCompiler.MetadataTransform/Internal/Metadata/NativeFormat/Writer:
NativeMetadataWriter.cs (Write, WriteChildrenVisitor, ToString),
NativeFormatWriterGen.cs (Visit order) and ConstantValues.cs.

WindAOT is based on dn2cpp (https://github.com/takuma-komatsu/dn2cpp)
solely to support older platforms.
"""

import argparse
import collections
import contextlib
import functools
import json
from pathlib import Path
import re
import shutil
import sqlite3
import sys
import tempfile


COLUMNS = ("kind", "token", "assembly", "definition", "owner", "name", "arity",
           "arguments", "signature", "canonical", "ownerToken", "flags", "header")
MEMBERS = {"Method": "method", "Field": "field", "Property": "property", "Event": "event"}
PREFIX = re.compile(r'^([0-9a-fA-F]{8}), ([A-Za-z][A-Za-z0-9_]*), "')
LINKS = re.compile(r'(?:[0-9a-fA-F]{1,8}(?: [0-9a-fA-F]{1,8})*)?')
TOKEN = "0x{:08x}".format


def records(stream):
    """Do not unescape backslashes or quotes in already-quoted string constants."""
    if next(stream, "").rstrip("\r\n") != "Handle, Kind, Name, Children":
        raise ValueError("Not an ILC metadata log.")
    lines = enumerate(stream, 2)
    for number, line in lines:
        match = PREFIX.match(line)
        if not match:
            raise ValueError(f"Invalid metadata record at line {number}.")
        handle, kind = int(match[1], 16), match[2]
        if not handle:
            raise ValueError(f"Null record at line {number}.")
        line = line[match.end():]
        parts = []
        while True:
            name, separator, suffix = line.rstrip("\r\n").rpartition('", "')
            if separator and suffix.endswith('"') and LINKS.fullmatch(suffix[:-1]):
                parts.append(name)
                break
            # A name (in particular a string constant) can contain newlines.
            parts.append(line)
            _, line = next(lines, (None, ""))
            if not line or PREFIX.match(line):
                raise ValueError(f"Unterminated metadata record at line {number}.")
        value = "".join(parts)
        if kind != "ConstantStringValue":
            # The writer applies these escapes only to non-quoted names. Scope
            # names are obtained from the original ConstantStringValue child.
            value = re.sub(r'\\(["\\])', r'\1', value)
        yield handle, kind, value, suffix[:-1]


def import_log(db, source):
    # SQLite's unnamed on-disk temporary database keeps the working set small
    # and is discarded at close. The input may contain forward references.
    db.execute("CREATE TABLE rec(id INTEGER PRIMARY KEY, kind TEXT, label TEXT, links TEXT)")
    db.execute("CREATE TABLE used(id INTEGER PRIMARY KEY)")
    db.execute("CREATE TABLE owned(id INTEGER PRIMARY KEY)")

    def rows():
        for handle, kind, label, children in records(source):
            db.executemany("INSERT OR IGNORE INTO used VALUES(?)",
                           ((int(c, 16),) for c in children.split()))
            yield handle, kind, label, children

    db.executemany("INSERT INTO rec VALUES(?,?,?,?)", rows())
    missing = db.execute("SELECT id FROM used LEFT JOIN rec USING(id) WHERE rec.id IS NULL LIMIT 1").fetchone()
    if missing:
        raise ValueError(f"Unknown child handle {TOKEN(missing[0])}.")
    db.execute("DROP TABLE used")
    return dict(db.execute("SELECT kind,count(*) FROM rec GROUP BY kind ORDER BY kind"))


def escape(text):
    return str(text).replace("\\", "\\\\").replace("\t", "\\t").replace("\r", "\\r").replace("\n", "\\n")


Record = collections.namedtuple("Record", "kind label links")


class Reader:
    def __init__(self, db):
        self.db = db
        self.record = functools.lru_cache(maxsize=16384)(self._record)
        self.scopes = collections.defaultdict(set)
        for h, in db.execute("SELECT id FROM rec WHERE kind IN ('ScopeDefinition','ScopeReference')"):
            rec = self.record(h)
            if not rec.links:
                raise ValueError(f"Missing scope name at {TOKEN(h)}.")
            self.scopes[(rec.kind, self.string(rec.links[0]))].add(h)
        self.path = set()

    def _record(self, handle):
        kind, label, links = self.db.execute("SELECT kind,label,links FROM rec WHERE id=?", (handle,)).fetchone()
        return Record(kind, label, tuple(int(v, 16) for v in links.split()))

    def string(self, handle):
        rec = self.record(handle)
        if rec.kind != "ConstantStringValue":
            raise ValueError(f"Expected a string at {TOKEN(handle)}.")
        return rec.label

    def named(self, handle, flags):
        """Walk explicit scope owners. Base types and nested-type lists are not owners."""
        leaf = []
        namespace = []
        seen = set()
        while handle not in seen:
            seen.add(handle)
            rec = self.record(handle)
            links = rec.links
            if not links:
                raise ValueError(f"Missing owner data at {TOKEN(handle)}.")
            if rec.kind == "TypeDefinition":
                ns = 0 if self.record(links[0]).kind == "NamespaceDefinition" else 1
                if len(links) < ns + 2 or self.record(links[ns]).kind != "NamespaceDefinition":
                    raise ValueError(f"Invalid owner data at {TOKEN(handle)}.")
                name = self.string(links[ns + 1])
                leaf.append(name)
                # EnclosingType, when present, is the first child after Name.
                # NestedTypes can start at the same position on a top-level type.
                # ToString(false) includes the entire parent's printed name.
                if len(links) > ns + 2:
                    possible = self.record(links[ns + 2])
                    if (possible.kind == "TypeDefinition" and
                            rec.label == possible.label + "+" + name):
                        handle = links[ns + 2]
                        continue
                handle = links[ns]
            elif rec.kind == "TypeReference":
                leaf.append(self.string(links[-1]))
                if len(links) != 2:
                    flags.add("unscoped-reference")
                    return "", "+".join(reversed(leaf))
                handle = links[0]
            elif rec.kind in ("NamespaceDefinition", "NamespaceReference"):
                if len(links) >= 2 and self.record(links[1]).kind == "ConstantStringValue":
                    namespace.append(self.string(links[1]))
                handle = links[0]
            elif rec.kind in ("ScopeDefinition", "ScopeReference"):
                assembly = self.string(links[0])
                if len(self.scopes[rec.kind, assembly]) > 1:
                    flags.add("ambiguous-assembly")
                definition = "+".join(reversed(leaf))
                if namespace:
                    definition = ".".join(reversed(namespace)) + "." + definition
                return assembly, definition
            else:
                raise ValueError(f"Unexpected scope at {TOKEN(handle)}.")
        raise ValueError(f"Cyclic scope at {TOKEN(handle)}.")

    def shape(self, handle, flags):
        if handle in self.path or len(self.path) >= 128:
            raise ValueError(f"Cyclic or deep signature at {TOKEN(handle)}.")
        self.path.add(handle)
        try:
            return self._shape(handle, flags)
        finally:
            self.path.remove(handle)

    def _shape(self, handle, flags):
        kind, label, c = self.record(handle)
        if kind in ("TypeDefinition", "TypeReference"):
            assembly, definition = self.named(handle, flags)
            return f"[{assembly}]{definition}"
        if kind in ("TypeVariableSignature", "MethodTypeVariableSignature"):
            prefix = "!!" if kind == "MethodTypeVariableSignature" else "!"
            if not re.fullmatch(prefix + "[0-9]+", label):
                raise ValueError(f"Invalid generic variable at {TOKEN(handle)}.")
            return label
        if kind == "TypeInstantiationSignature" and len(c) > 1:
            args = ",".join(self.shape(t, flags) for t in c[1:])
            return self.shape(c[0], flags) + "[" + args + "]"
        if kind == "ModifiedType" and len(c) == 2:
            prefix = "modopt" if label.startswith("[opt : ") else "modreq"
            if not label.startswith(("[req : ", "[opt : ")):
                flags.add("unknown-modifier")
            return f"{prefix}({self.shape(c[0], flags)}){self.shape(c[1], flags)}"
        if len(c) == 1:
            if kind == "FunctionPointerSignature":
                signature, header = self.signature(c[0], "Method", 0, flags)
                return f"fnptr[{header[2:]},{len(self.record(c[0]).links)-1}]{signature}"
            if kind == "ArraySignature":
                # NativeFormat text contains rank, but not explicit sizes or bounds.
                match = re.search(r"\[(,*)\]$", label)
                if not match:
                    raise ValueError(f"Unknown array rank at {TOKEN(handle)}.")
                flags.add("array-bounds-unavailable")
                return self.shape(c[0], flags) + "[" + (match[1] or "*") + "]"
            suffixes = {"TypeSpecification": "", "ByReferenceSignature": "&",
                        "PointerSignature": "*", "SZArraySignature": "[]"}
            if kind in suffixes:
                return self.shape(c[0], flags) + suffixes[kind]
        flags.add("unsupported-signature")
        return "?" + TOKEN(handle)

    def signature(self, handle, member, arity, flags):
        if member == "Event":
            return self.shape(handle, flags), ""
        kind, label, links = self.record(handle)
        if kind != member + "Signature" or not links:
            raise ValueError(f"Invalid {member} signature at {TOKEN(handle)}.")
        result = self.shape(links[0], flags)
        if member == "Field":
            if len(links) != 1:
                raise ValueError(f"Invalid field signature at {TOKEN(handle)}.")
            return result, "0x06"
        args = ",".join(self.shape(t, flags) for t in links[1:])
        header = 0
        if member == "Property":
            header = 0x08
            if label.startswith("HasThis "):
                header |= 0x20
            elif not label.startswith("Standard "):
                flags.add("unknown-convention")
        else:
            if arity:
                header |= 0x10
            match = re.match(r"^\[([A-Za-z0-9 |]+)\]  ", label)
            if match:
                bits = {"HasThis": 0x20, "ExplicitThis": 0x40, "Cdecl": 1, "StdCall": 2,
                        "ThisCall": 3, "FastCall": 4, "Vararg": 5, "Unmanaged": 9}
                for bit in match[1].split(" | "):
                    if bit not in bits or bit == "Vararg":
                        flags.add("unknown-convention")
                    header |= bits.get(bit, 0)
        return f"{result}({args})", f"0x{header:02x}"

    def arity(self, links):
        return sum(self.record(c).kind == "GenericParameter" for c in links)

    def output(self):
        for owner, in self.db.execute("SELECT id FROM rec WHERE kind='TypeDefinition' ORDER BY id"):
            flags = set()
            assembly, definition = self.named(owner, flags)
            identity = (assembly, definition, f"[{assembly}]{definition}")
            links = self.record(owner).links
            yield ("type", TOKEN(owner), *identity, "", self.arity(links), "", "",
                   "none", TOKEN(owner), flags, "")
            for handle in links:
                member = self.record(handle)
                if member.kind not in MEMBERS:
                    continue
                # A single Method or Field can occur under many owners. Record
                # existence only for orphan checks; never deduplicate the edges.
                self.db.execute("INSERT OR IGNORE INTO owned VALUES(?)", (handle,))
                yield self.member(handle, member, identity, TOKEN(owner), flags.copy())

        missing = self.db.execute("""SELECT id FROM rec LEFT JOIN owned USING(id)
            WHERE kind IN ('Method','Field','Property','Event') AND owned.id IS NULL ORDER BY id""")
        for handle, in missing:
            yield self.member(handle, self.record(handle), ("", "", ""), "", {"unowned-member"})

    def member(self, handle, member, identity, owner_token, flags):
        c = member.links
        if len(c) < 2:
            raise ValueError(f"Missing name or signature at {TOKEN(handle)}.")
        name = self.string(c[0])
        arity = self.arity(c[2:]) if member.kind == "Method" else 0
        signature, header = self.signature(c[1], member.kind, arity, flags)
        return (MEMBERS[member.kind], TOKEN(handle), *identity, name, arity, "",
                signature, "none", owner_token, flags, header)


def convert(source, target):
    """Convert decoded text streams and return record and owner-edge counts."""
    with contextlib.closing(sqlite3.connect("")) as db:
        counts = import_log(db, source)
        reader = Reader(db)
        emitted = collections.Counter()
        warnings = collections.Counter()
        target.write("\t".join(COLUMNS) + "\n")
        for row in reader.output():
            emitted[row[0]] += 1
            warnings.update(row[-2])
            values = (*row[:-2], ",".join(sorted(row[-2])), row[-1])
            target.write("\t".join(map(escape, values)) + "\n")
        return {"schema": 1, "records": counts, "rows": dict(emitted), "flags": dict(warnings)}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("output", help="New TSV file, or - for standard output")
    parser.add_argument("--summary", type=Path, help="New JSON file for counts and flags")
    options = parser.parse_args(argv)
    try:
        out = Path(options.output) if options.output != "-" else None
        if out and options.summary and out.resolve() == options.summary.resolve():
            raise ValueError("Choose different paths for the TSV and JSON.")
        for path in (options.summary, out):
            if path and path.exists():
                raise FileExistsError(f"Output already exists: {path}")
        with options.log.open(encoding="utf-8-sig", newline="") as source:
            if not out:
                sys.stdout.reconfigure(encoding="utf-8", newline="\n")
                result = convert(source, sys.stdout)
            else:
                # Validate the entire log before publishing a file. Use an
                # unnamed scratch file for the potentially large result.
                with tempfile.TemporaryFile("w+", dir=out.parent, encoding="utf-8", newline="\n") as target:
                    result = convert(source, target)
                    target.seek(0)
                    with out.open("x", encoding="utf-8", newline="\n") as destination:
                        shutil.copyfileobj(target, destination)
        if options.summary:
            with options.summary.open("x", encoding="utf-8", newline="\n") as summary:
                json.dump(result, summary, sort_keys=True, indent=2)
                summary.write("\n")
        print(json.dumps({"rows": result["rows"], "flags": result["flags"]}), file=sys.stderr)
    except (ValueError, OSError, sqlite3.Error) as e:
        parser.error(str(e))


if __name__ == "__main__":
    main()
