#!/usr/bin/env python3
"""Audit final ILC node identities against MstatReader's MSTAT 2.2 rows.

Both tables must come from the same build. Only the observer has the input
MVID and definition token. MSTAT tokens are local to the statistics file.
"""

import argparse
from collections import Counter, defaultdict
from contextlib import ExitStack, closing
import hashlib
import json
from pathlib import Path
import re
import sqlite3
import sys
import tempfile


FULL = ("assembly", "definition", "owner", "name", "arity", "arguments", "signature", "header")
OBS = FULL + ("token", "mvid", "flags", "kind", "role", "labelHash")
STATS = FULL + ("kind", "token", "canonical", "bytes", "gc", "eh", "relatedToken",
                "symbol", "flags", "relatedOwner")
HASH = re.compile("[0-9a-f]{64}")
TOKEN = re.compile("0x[0-9a-f]{8}")
MVID = re.compile("[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}")
ESCAPE = re.compile(r"\\(.)")
ESCAPES = {"n": "\n", "r": "\r", "t": "\t", "\\": "\\"}
MODIFIER = re.compile(r"mod(?:opt|req)\(\[[^()]+\)")
FUNCTION_POINTER = re.compile(r"fnptr\[[0-9a-f]{2},[0-9]+\]")
PREFIX_BITS = 22
GROUP_LIMIT = 64


def symbol_hash(text):
    # Hash the UTF-8 label itself, not its TSV representation.
    if "\\" in text:
        text = ESCAPE.sub(lambda match: ESCAPES[match[1]], text)
    return hashlib.sha256(text.encode("utf-8")).digest()


def prefix(digest):
    return int.from_bytes(digest[:3], "big") >> (24 - PREFIX_BITS)


def key(row, columns=FULL):
    return hashlib.sha256(pack(row, columns).encode("utf-8")).digest()


def pack(row, columns):
    return "\t".join(row[c] for c in columns)


def unpack(data, columns):
    return dict(zip(columns, data.split("\t")))


def read(path, required, checksum):
    with Path(path).open("rb") as stream:
        first = stream.readline()
        checksum.update(first)
        columns = first.decode("utf-8-sig").rstrip("\r\n").split("\t")
        if not set(required).issubset(columns) or len(set(columns)) != len(columns):
            raise ValueError("Unexpected TSV header")
        for line, data in enumerate(stream, 2):
            checksum.update(data)
            fields = data.decode("utf-8").rstrip("\r\n").split("\t")
            if len(fields) != len(columns):
                raise ValueError(f"Malformed TSV at line {line}")
            yield line, dict(zip(columns, fields))


def category(o):
    if o["role"] == "body":
        if o["kind"] == "ScannedMethodNode":
            raise ValueError("Expected a final graph, got a scanner body")
        return "method"
    if o["role"] in ("type", "constructed"):
        return "type"
    if o["kind"] == "FieldRvaDataNode":
        return "field"
    if o["kind"] in ("FrozenObjectNode", "FrozenStringNode", "SerializedFrozenObjectNode",
                     "FrozenRuntimeTypeNode"):
        return "frozen"
    return "other"


def projected(signature):
    # The observer exposes the underlying signature, not the custom modifier
    # sequence or the calling convention embedded in a function pointer.
    return FUNCTION_POINTER.sub("fnptr:", MODIFIER.sub("", signature))


def compare(m, o):
    """A node class and a symbol are not by themselves a managed identity."""
    kind = m["kind"]
    if kind == "frozen" or (kind == "field" and not o["role"]):
        return "symbol-class-only"
    flags = o["flags"].split(",")
    if "synthetic" in flags:
        if o["token"] or m["name"] != o["name"] or any(
                o[f] and o[f] != m[f] for f in ("assembly", "definition")):
            return None
        if m["owner"] == o["owner"]:
            return "synthetic-owner"
        generated = "[<synthetic>][S.P.CompilerGenerated]" + m["definition"]
        if m["assembly"] == "System.Private.CompilerGenerated" and (
                o["owner"] == generated or o["owner"].startswith(generated + "<")):
            return "synthetic-name"
        if kind == "type" and m["owner"].startswith("fnptr[") and projected(m["owner"]) == o["owner"]:
            return "function-pointer"
        return None
    table_id = {"method": "06", "alias": "06", "type": "02", "field": "04"}[kind]
    if not MVID.fullmatch(o["mvid"]) or not re.fullmatch(table_id + "[0-9a-f]{6}", o["token"]):
        return None
    fields = FULL if kind in ("method", "alias") else FULL[:3] if kind == "type" else FULL[:4] + ("signature",)
    differences = [f for f in fields if m[f] != o[f]]
    if not differences:
        return "structural"
    if differences == ["signature"] and projected(m["signature"]) == o["signature"]:
        return "embedded-signature"
    return None


class Audit:
    def __init__(self, db, pairs):
        self.db = db
        self.pairs = pairs
        self.counts = Counter()
        self.flags = Counter()
        self.raw = Counter()
        self.by_assembly = defaultdict(Counter)
        self.blobs = Counter()
        self.matches = defaultdict(Counter)
        self.match_bytes = defaultdict(Counter)
        self.modules = {}
        self.conflicts = set()
        self.node_classes = defaultdict(Counter)
        self.collision_rows = Counter()
        self.problems = Counter()
        self.examples = []
        self.schema = None
        self.nodes = 0
        self.used = bytearray()
        if pairs:
            pairs.write("row\tkind\ttoken\tid\tmatch\tassembly\tmvid\tdefinitionToken\tflags\t"
                        "relatedToken\ttargetId\tbytes\tgc\teh\tlabelHash\n")
        db.executescript("""
            PRAGMA cache_size=-16384;
            PRAGMA temp_store=FILE;
            CREATE TABLE obs(id INTEGER PRIMARY KEY, digest BLOB, category TEXT, payload TEXT);
            CREATE TABLE target(token TEXT, digest BLOB, owner TEXT, id INTEGER);
            CREATE TABLE alias(line INTEGER PRIMARY KEY, payload TEXT);
            CREATE TABLE residual(id INTEGER PRIMARY KEY, exact BLOB, anchor BLOB, payload TEXT);
        """)

    def problem(self, reason, line=None):
        self.problems[reason] += 1
        if len(self.examples) < 12:
            self.examples.append({"issue": reason, "row": line})

    def index(self, ids, rows, schema, graph):
        # A fixed-size prefix filter drops irrelevant non-body nodes. Lookups
        # below always check all 256 bits, category and available signature.
        prefixes = bytearray(1 << PREFIX_BITS)
        first = hashlib.sha256()
        for _, m in read(rows, STATS, first):
            if m["symbol"]:
                prefixes[prefix(symbol_hash(m["symbol"]))] = 1
        self.rows_hash = first.hexdigest()

        digest = hashlib.sha256()
        v2 = False
        self.dgml_hash = None
        if graph is not None:
            record = json.loads(graph.execute("SELECT json FROM summary").fetchone()[0])
            if record.get("complete") is not True:
                raise ValueError("Incomplete DGML index")
            self.dgml_hash = record["dgmlSha256"]
            labels = graph.execute("SELECT id,label,labelHash FROM nodes ORDER BY id")
        for line, o in read(ids, OBS + ("id",), digest):
            if o["id"] != str(self.nodes) or not HASH.fullmatch(o["labelHash"]):
                raise ValueError(f"Invalid node ID or label hash at line {line}")
            if graph is not None:
                vertex = next(labels, None)
                if (vertex is None or vertex[0] != self.nodes or vertex[2] != o["labelHash"]
                        or hashlib.sha256(vertex[1].encode("utf-8")).hexdigest() != vertex[2]):
                    raise ValueError(f"DGML label or ID differs at node {self.nodes}")
            self.nodes += 1
            label = bytes.fromhex(o["labelHash"])
            family = category(o)
            self.raw[family] += 1
            if o["assembly"] and o["mvid"] and self.modules.setdefault(o["assembly"], o["mvid"]) != o["mvid"]:
                self.conflicts.add(o["assembly"])
            if o["role"] in ("field-rva", "vtable-slice", "virtual-use"):
                v2 = True
            if family == "method":
                flags = o["flags"].split(",")
                if "folded" in flags or "shared" in flags:
                    v2 = True
                for flag in ("folded", "shared", "synthetic", "embedded-signature"):
                    if flag in flags:
                        self.flags[flag] += 1
            elif not prefixes[prefix(label)]:
                continue
            payload = pack(o, OBS) if family != "other" else ""
            self.db.execute("INSERT INTO obs VALUES(?,?,?,?)", (self.nodes - 1, label, family, payload))

        self.ids_hash = digest.hexdigest()
        if graph is not None and next(labels, None) is not None:
            raise ValueError("DGML has additional nodes")
        self.schema = ("v2" if v2 else "v1") if schema == "auto" else schema
        if self.schema == "v1" and v2:
            raise ValueError("The requested v1 schema would discard v2 evidence")
        if not self.raw["method"]:
            raise ValueError("No final ILC method bodies")
        self.used = bytearray(self.nodes)
        self.db.execute("CREATE INDEX by_label ON obs(digest)")

    def record(self, line, m):
        kind, assembly = m["kind"], m["assembly"] or "<unassigned>"
        local = self.by_assembly[assembly] if kind != "blob" else None
        if kind not in ("method", "type", "alias", "field", "frozen", "resource", "blob"):
            raise ValueError(f"Unknown MSTAT row kind at line {line}")
        if kind != "blob" and not TOKEN.fullmatch(m["token"]):
            raise ValueError(f"Invalid MSTAT token at line {line}")
        if kind not in ("blob", "resource") and not m["symbol"]:
            raise ValueError(f"Missing MSTAT symbol at line {line}")
        if ((kind == "alias") != bool(m["relatedToken"] and kind != "frozen")
                or (m["relatedToken"] and not TOKEN.fullmatch(m["relatedToken"]))):
            raise ValueError(f"Invalid related token at line {line}")
        if m["canonical"] not in ("none", "specific", "universal", "mixed"):
            raise ValueError(f"Unknown canonical form at line {line}")
        if (kind == "alias") != ("target-symbol" in m["flags"].split(",")):
            raise ValueError(f"Unexpected symbol ownership at line {line}")
        values = Counter({kind: 1})
        for field, expected in (("bytes", kind != "alias"), ("gc", kind == "method"), ("eh", kind == "method")):
            value = m[field]
            if (expected and not re.fullmatch("[0-9]+", value)) or (not expected and value):
                raise ValueError(f"Unexpected {field} at line {line}")
            if expected:
                values[(kind if field == "bytes" else field) + "Bytes"] += int(value)
        if kind in ("method", "alias") and m["canonical"] != "none":
            values[kind + "Canonical"] += 1
        for flag in ("ambiguous-display", "ambiguous-signature", "duplicate-symbol", "ambiguous-assembly"):
            if flag in m["flags"].split(","):
                self.collision_rows[kind + "." + flag] += 1
        self.counts.update(values)
        if kind == "blob":
            self.blobs[m["name"]] += int(m["bytes"])
        else:
            local.update(values)

    def select(self, line, m, candidates):
        kind = m["kind"]
        if len(candidates) > GROUP_LIMIT:
            self.problem(kind + ".oversized-collision", line)
            return None
        if len(candidates) > 1:
            self.collision_rows[kind + ".observer-candidates"] += 1
        accepted = []
        for number, family, payload in candidates:
            if family != ("method" if kind == "alias" else kind):
                continue
            o = unpack(payload, OBS)
            if self.schema == "v2" and ("folded" in o["flags"].split(",")) != (kind == "alias"):
                continue
            level = compare(m, o)
            if level:
                accepted.append((number, o, level))
        if len(accepted) != 1:
            reason = "ambiguous" if accepted else "identity-mismatch" if candidates else "no-candidate"
            self.problem(kind + "." + reason, line)
            return None
        number, o, level = accepted[0]
        if self.used[number]:
            self.problem(kind + ".node-reuse", line)
            return None
        self.used[number] = 1
        self.matches[kind][level] += 1
        self.match_bytes[kind][level] += int(m["bytes"] or 0)
        self.node_classes[kind][o["kind"]] += 1
        if kind in ("method", "alias"):
            flags = o["flags"].split(",")
            if "synthetic" in flags:
                local = self.by_assembly[m["assembly"] or "<unassigned>"]
                local[kind + "Synthetic"] += 1
                local[kind + "SyntheticBytes"] += int(m["bytes"] or 0)
            if self.schema == "v2" and ("shared" in flags) != (m["canonical"] != "none"):
                self.flags["sharedVsCanonicalDifference"] += 1
        return number, o, level

    def emit(self, line, m, match, target=None):
        if not self.pairs:
            return
        oid, o, level = match if match else ("", {}, "unresolved")
        row = [str(line), m["kind"], m["token"], str(oid), level, m["assembly"],
               o.get("mvid", ""), o.get("token", ""), o.get("flags", ""),
               m["relatedToken"], "" if target is None else str(target), m["bytes"], m["gc"], m["eh"],
               o.get("labelHash", "")]
        self.pairs.write("\t".join(row) + "\n")

    def physical(self, rows):
        digest = hashlib.sha256()
        for line, m in read(rows, STATS, digest):
            self.record(line, m)
            if m["kind"] == "alias":
                self.db.execute("INSERT INTO alias VALUES(?,?)", (line, pack(m, STATS)))
            elif m["kind"] not in ("resource", "blob"):
                label = symbol_hash(m["symbol"])
                candidates = self.db.execute(
                    "SELECT id,category,payload FROM obs WHERE digest=? LIMIT ?",
                    (label, GROUP_LIMIT + 1)).fetchall()
                selected = self.select(line, m, candidates)
                self.emit(line, m, selected)
                if selected and m["kind"] == "method":
                    self.db.execute("INSERT INTO target VALUES(?,?,?,?)",
                                    (m["token"], label, m["owner"], selected[0]))
        if digest.hexdigest() != self.rows_hash:
            raise ValueError("MSTAT rows changed during the audit")
        self.db.execute("CREATE INDEX by_token ON target(token)")

    def aliases(self):
        # A folded source has no symbol in MSTAT. Never match it with the
        # target symbol. Resolve it from the unclaimed bodies, checking the
        # observer's folded flag where available.
        for number, data in self.db.execute("SELECT id,payload FROM obs WHERE category='method'"):
            if not self.used[number]:
                o = unpack(data, OBS)
                self.db.execute("INSERT INTO residual VALUES(?,?,?,?)",
                                (number, key(o), key(o, ("owner", "name")), data))
        self.db.execute("CREATE INDEX by_full ON residual(exact)")
        self.db.execute("CREATE INDEX by_anchor ON residual(anchor)")
        for line, payload in self.db.execute("SELECT line,payload FROM alias"):
            m = unpack(payload, STATS)
            target = self.db.execute("""
                SELECT id FROM target WHERE token=? AND digest=? AND owner=? LIMIT 2""",
                (m["relatedToken"], symbol_hash(m["symbol"]), m["relatedOwner"])).fetchall()
            if len(target) != 1:
                self.problem("alias.invalid-target", line)
            else:
                self.flags["verifiedTargets"] += 1
            candidates = self.db.execute(
                "SELECT id,'method',payload FROM residual WHERE exact=? LIMIT ?",
                (key(m), GROUP_LIMIT + 1)).fetchall()
            if not candidates:
                candidates = self.db.execute(
                    "SELECT id,'method',payload FROM residual WHERE anchor=? LIMIT ?",
                    (key(m, ("owner", "name")), GROUP_LIMIT + 1)).fetchall()
            selected = self.select(line, m, candidates)
            self.emit(line, m, selected, target[0][0] if len(target) == 1 else None)

    def report(self):
        if self.conflicts:
            self.problem("same-assembly-different-mvid")
        if self.raw["method"] != self.counts["method"] + self.counts["alias"]:
            self.problem("body-count")
        if self.schema == "v2" and self.flags["folded"] != self.counts["alias"]:
            self.problem("folded-count")
        missing = self.raw["method"] - sum(self.matches["method"].values()) - sum(self.matches["alias"].values())
        if missing:
            self.problems["unmatched-observer-bodies"] = missing
        # Frozen segments can include extra bytes beyond the reported objects.
        # These three detailed categories are already included in blobBytes.
        deltas = {k: self.blobs[name] - self.counts[k + "Bytes"]
                  for k, name in (("frozen", "ArrayOfFrozenObjects"), ("field", "FieldRvaData"),
                                  ("resource", "ResourceData"))}
        return dict(schema=1, observerSchema=self.schema, reconciled=not self.problems,
                    idsSha256=self.ids_hash, rowsSha256=self.rows_hash, dgmlSha256=self.dgml_hash, nodes=self.nodes,
                    observer=self.raw, checks=self.flags, totals=self.counts, blobs=self.blobs,
                    blobMinusDetail=deltas, byAssembly=self.by_assembly, matched=self.matches,
                    matchedBytes=self.match_bytes, ambiguousAssemblies=sorted(self.conflicts),
                    observerClasses=self.node_classes, collisions=self.collision_rows,
                    issues=self.problems, examples=self.examples)


def audit(ids, rows, work, schema="auto", pairs=None, graph=None):
    with tempfile.TemporaryDirectory(dir=work) as temp:
        with closing(sqlite3.connect(Path(temp) / "audit.sqlite")) as db:
            check = Audit(db, pairs)
            check.index(ids, rows, schema, graph)
            check.physical(rows)
            check.aliases()
            return check.report()


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("ids", type=Path, help="final.dgml.ids.tsv from the ILC observer")
    parser.add_argument("rows", type=Path, help="MstatReader rows.tsv from the same compilation")
    parser.add_argument("report", type=Path, help="new JSON audit file")
    parser.add_argument("--pairs", type=Path, help="new TSV of candidates keyed by MSTAT row number")
    parser.add_argument("--schema", choices=("auto", "v1", "v2"), default="auto")
    parser.add_argument("--graph", type=Path, help="also verify every id and label against an ilc_graph.py index")
    args = parser.parse_args(argv)
    try:
        if args.report.exists() or (args.pairs and (args.pairs.exists() or args.pairs.resolve() == args.report.resolve())):
            raise ValueError("Choose new, distinct output paths")
        with ExitStack() as files:
            graph = None
            if args.graph:
                graph = files.enter_context(closing(sqlite3.connect(args.graph.resolve().as_uri() + "?mode=ro", uri=True)))
                graph.execute("PRAGMA trusted_schema=OFF")
                graph.execute("BEGIN")
            pairs = files.enter_context(args.pairs.open("x", encoding="utf-8", newline="\n")) if args.pairs else None
            report = audit(args.ids, args.rows, args.report.parent, args.schema, pairs, graph)
        with args.report.open("x", encoding="utf-8", newline="\n") as output:
            json.dump(report, output, sort_keys=True, indent=2, ensure_ascii=False)
            output.write("\n")
        print(json.dumps({k: report[k] for k in ("observerSchema", "reconciled", "totals", "matched", "issues")}))
        return 0 if report["reconciled"] else 3
    except (OSError, sqlite3.Error, ValueError, KeyError) as exc:
        print(f"audit_ilc: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
