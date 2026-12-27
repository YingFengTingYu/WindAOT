#!/usr/bin/env python3
"""Index ILC DGML in SQLite and trace bounded retention witnesses by numeric ID.

The official writer emits reasons in the direction depender -> dependency.
See https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.DependencyAnalysisFramework/DgmlWriter.cs
"""

import argparse
import hashlib
import json
from array import array
from contextlib import closing
import os
from pathlib import Path
import sqlite3
import sys
from xml.parsers import expat


SCHEMA = 1
NS = "http://schemas.microsoft.com/vs/2009/dgml"
UNKNOWN, NODE, ROOT, CONDITION = range(4)
KINDS = ("isolated", "node", "root", "condition")
BATCH = 4096

DDL = """
CREATE TABLE nodes (
    id INTEGER PRIMARY KEY,
    label TEXT NOT NULL,
    labelHash TEXT NOT NULL,
    kind TEXT NOT NULL DEFAULT 'node'
);
CREATE TABLE edges (
    source INTEGER NOT NULL REFERENCES nodes(id),
    target INTEGER NOT NULL REFERENCES nodes(id),
    reason TEXT NOT NULL,
    kind TEXT NOT NULL,
    copies INTEGER NOT NULL DEFAULT 1,
    PRIMARY KEY(target,source,reason,kind)
) WITHOUT ROWID;
CREATE TABLE witness (
    id INTEGER PRIMARY KEY REFERENCES nodes(id),
    depth INTEGER NOT NULL,
    source INTEGER REFERENCES nodes(id),
    incoming INTEGER NOT NULL
);
CREATE TABLE summary (json TEXT NOT NULL);
"""
UPSERT = """
INSERT INTO edges(source,target,reason,kind) VALUES(?,?,?,?)
ON CONFLICT(target,source,reason,kind) DO UPDATE SET copies=copies+1
"""


def node_id(value):
    if not value.isascii() or not value.isdecimal() or len(value) > 10 or int(value) > 0x7fffffff:
        raise ValueError(f"Invalid DGML node ID {value!r}")
    return int(value)


class Ids:
    """Validate an optional ILC observer export in lockstep with the node stream."""

    def __init__(self, stream):
        self.stream = stream
        self.digest = hashlib.sha256()
        header = self.line().decode("utf-8-sig").rstrip("\r\n").split("\t")
        if any(header.count(k) != 1 for k in ("id", "labelHash")) or header.count("kind") > 1:
            raise ValueError("Expected unambiguous id and labelHash columns in the observer TSV")
        self.id = header.index("id")
        self.label_hash = header.index("labelHash")
        self.kind = header.index("kind") if "kind" in header else None

    def line(self):
        line = self.stream.readline()
        self.digest.update(line)
        return line

    def check(self, number, label_hash):
        parts = self.line().decode("utf-8").rstrip("\r\n").split("\t")
        if (len(parts) <= max(self.id, self.label_hash, self.kind or 0)
                or parts[self.id] != str(number) or parts[self.label_hash] != label_hash):
            raise ValueError(f"Observer id or labelHash mismatch at node {number}")
        kind = parts[self.kind] if self.kind is not None else ""
        return {"root": ROOT, "condition": CONDITION}.get(kind, UNKNOWN)


def edge_kind(attributes, reason):
    stroke = attributes.get("Stroke", "").upper()
    if not stroke and not reason:
        return "root", ROOT, NODE
    if stroke == "#FF0000":
        return "direct", NODE, NODE
    if stroke == "#0000FF":
        return "combined", CONDITION, NODE
    if stroke == "#00FF00" and reason in ("Primary", "Secondary"):
        return reason.lower(), NODE, CONDITION
    raise ValueError(f"Unknown ILC link stroke {stroke!r}, reason {reason!r}")


class Importer:
    def __init__(self, db, ids):
        self.db, self.ids = db, ids
        self.roles = bytearray()
        self.outgoing = bytearray()
        self.pending = []
        self.raw_links = 0
        self.stack = []
        self.sections = []

    def flush(self):
        if self.pending:
            sql = UPSERT if self.raw_links else "INSERT INTO nodes(id,label,labelHash) VALUES(?,?,?)"
            self.db.executemany(sql, self.pending)
            self.pending.clear()

    def add_node(self, a):
        number = node_id(a["Id"])
        if number != len(self.roles):
            raise ValueError(f"Expected contiguous, ordered IDs starting at zero, got {number}")
        label = a["Label"]
        label_hash = hashlib.sha256(label.encode("utf-8")).hexdigest()
        self.roles.append(self.ids.check(number, label_hash) if self.ids else UNKNOWN)
        self.outgoing.append(0)
        self.pending.append((number, label, label_hash))

    def role(self, number, expected):
        if number >= len(self.roles):
            raise ValueError(f"Missing edge endpoint {number}")
        if self.roles[number] not in (UNKNOWN, expected):
            raise ValueError(f"Conflicting roles for node {number}")
        self.roles[number] = expected

    def add_link(self, a):
        source, target = node_id(a["Source"]), node_id(a["Target"])
        reason = a["Reason"]
        kind, left, right = edge_kind(a, reason)
        self.role(source, left)
        self.role(target, right)
        self.outgoing[source] = 1
        self.raw_links += 1
        self.pending.append((source, target, reason, kind))

    def start(self, tag, a):
        namespace, _, name = tag.partition(" ")
        if namespace != NS:
            raise ValueError(f"Expected the ILC DGML namespace at {tag}")
        parent = self.stack[-1] if self.stack else None
        if parent is None and name == "DirectedGraph":
            pass
        elif parent == "DirectedGraph" and name in ("Nodes", "Links", "Properties"):
            self.sections.append(name)
            if self.sections != ["Nodes", "Links", "Properties"][:len(self.sections)]:
                raise ValueError("Expected Nodes, Links and optional Properties sections in order")
        elif parent == "Nodes" and name == "Node":
            self.add_node(a)
        elif parent == "Links" and name == "Link":
            self.add_link(a)
        elif parent != "Properties" or name != "Property":
            raise ValueError(f"Unexpected DGML element {name}")
        if len(self.pending) >= BATCH:
            self.flush()
        self.stack.append(name)

    def end(self, tag):
        if self.stack.pop() in ("Nodes", "Links"):
            self.flush()

    def read(self, stream):
        def reject_doctype(*_):
            raise ValueError("DTD is not part of ILC DGML")

        parser = expat.ParserCreate(namespace_separator=" ")
        parser.StartDoctypeDeclHandler = reject_doctype
        parser.StartElementHandler = self.start
        parser.EndElementHandler = self.end
        digest = hashlib.sha256()
        try:
            for chunk in iter(lambda: stream.read(1 << 20), b""):
                digest.update(chunk)
                parser.Parse(chunk, False)
            parser.Parse(b"", True)
        except KeyError as e:
            raise ValueError(f"Missing attribute {e} at line {parser.CurrentLineNumber}") from e
        if not self.raw_links or self.sections[:2] != ["Nodes", "Links"]:
            raise ValueError("No ILC dependency links")
        if self.ids and self.ids.line():
            raise ValueError("Observer contains extra rows")
        return digest.hexdigest()

    def ground(self, mode):
        """Compute a rooted DAG witness with linear ID state and disk-backed edges.

        An ordinary node needs one reached predecessor. A condition becomes
        available only after BOTH inputs have been reached. Processing nodes in
        depth order gives min+1 for ordinary causes, max+1 for conditions. This
        rejects self-justifying cycles, including through a condition.
        """
        db, roles = self.db, self.roles
        n = len(roles)
        db.execute("CREATE INDEX edges_from ON edges(source,target)")
        incoming = array("I", [0]) * n
        alternatives = unique = 0
        for v, count, primary, secondary in db.execute("""
                SELECT target,count(*),sum(kind='primary'),sum(kind='secondary')
                FROM edges GROUP BY target"""):
            unique += count
            incoming[v] = count
            if roles[v] == CONDITION:
                if primary != 1 or secondary != 1 or count != 2:
                    raise ValueError(f"Expected one Primary and one Secondary input at condition {v}")
            elif count > 1:
                alternatives += 1
                if mode == "first":
                    raise ValueError(f"Node {v} has multiple recorded causes in First mode")
        if mode == "auto":
            mode = "all" if alternatives else "unspecified"

        depth = array("i", [-1]) * n
        predecessor = array("i", [-1]) * n
        queue = array("I")
        unused_roots = 0
        remaining = bytearray(n)
        for v, role in enumerate(roles):
            if role == ROOT:
                depth[v] = 0
                queue.append(v)
                unused_roots += not self.outgoing[v]
            elif role == CONDITION:
                if incoming[v] != 2 or not self.outgoing[v]:
                    raise ValueError(f"Incomplete condition {v}")
                remaining[v] = 2
            elif role == NODE:
                if not incoming[v]:
                    raise ValueError(f"Unexplained dependency node {v}")
                remaining[v] = 1
        roots = len(queue)
        if not roots:
            raise ValueError("Missing ILC roots")

        cursor = db.cursor()
        position = 0
        while position < len(queue):
            u = queue[position]
            position += 1
            level = depth[u] + 1
            for (v,) in cursor.execute("SELECT target FROM edges WHERE source=? ORDER BY target", (u,)):
                if remaining[v]:
                    remaining[v] -= 1
                    if remaining[v] == 0:
                        depth[v] = level
                        if roles[v] == NODE:
                            predecessor[v] = u
                        queue.append(v)
                elif depth[v] == level and u < predecessor[v]:
                    predecessor[v] = u

        isolated = roles.count(UNKNOWN)
        if len(queue) + isolated != n:
            v = next(i for i in range(n) if roles[i] and depth[i] == -1)
            raise ValueError(f"Node {v} has no root-supported explanation")
        db.executemany("UPDATE nodes SET kind=? WHERE id=?",
                       ((KINDS[r], i) for i, r in enumerate(roles) if r != NODE))
        db.executemany("INSERT INTO witness VALUES(?,?,?,?)",
                       ((i, depth[i], predecessor[i] if predecessor[i] >= 0 else None, incoming[i])
                        for i in range(n)))

        db.execute("CREATE INDEX nodes_label ON nodes(label)")
        groups, excess = db.execute("""
            SELECT count(*),coalesce(sum(c-1),0)
            FROM (SELECT count(*) c FROM nodes GROUP BY label HAVING count(*) > 1)""").fetchone()
        return dict(mode=mode, nodes=n, ordinary=roles.count(NODE), roots=roots, unusedRoots=unused_roots,
                    conditions=roles.count(CONDITION), isolated=isolated, grounded=len(queue),
                    maxDepth=max(depth), multipleCauses=alternatives, links=self.raw_links, edges=unique,
                    duplicateLinks=self.raw_links-unique, duplicateLabels=groups, excessLabels=excess)


def build(dgml, database, mode="auto", ids=None):
    """Create a new validated database. An adjacent .dgml.ids.tsv is checked automatically."""
    if mode not in ("auto", "first", "all"):
        raise ValueError("Expected mode auto, first, or all")
    dgml, database = Path(dgml), Path(database)
    adjacent = Path(str(dgml) + ".ids.tsv")
    ids = Path(ids) if ids is not None else adjacent if adjacent.exists() else None
    with database.open("xb") as created:
        reserved = os.fstat(created.fileno())
    try:
        with closing(sqlite3.connect(database, isolation_level=None)) as db:
            db.execute("PRAGMA temp_store=FILE")
            db.execute("PRAGMA cache_size=-32768")
            db.executescript("BEGIN IMMEDIATE;\n" + DDL)
            with dgml.open("rb") as source:
                if ids is None:
                    importer = Importer(db, None)
                    digest = importer.read(source)
                else:
                    with ids.open("rb") as observer:
                        importer = Importer(db, Ids(observer))
                        digest = importer.read(source)
            report = importer.ground(mode)
            report.update(schema=SCHEMA, complete=True, dgmlSha256=digest,
                          idsSha256=importer.ids.digest.hexdigest() if importer.ids else None)
            db.execute("INSERT INTO summary VALUES(?)", (json.dumps(report),))
            db.execute(f"PRAGMA user_version={SCHEMA}")
            db.commit()
            return report
    except BaseException:
        # Only the new database reserved exclusively above can be removed.
        if database.exists() and os.path.samestat(reserved, database.stat()):
            database.unlink()
        raise


def summary(db):
    if db.execute("PRAGMA user_version").fetchone()[0] != SCHEMA:
        raise ValueError("Not a completed ILC graph index")
    row = db.execute("SELECT json FROM summary").fetchone()
    info = json.loads(row[0]) if row else {}
    if info.get("schema") != SCHEMA or info.get("complete") is not True:
        raise ValueError("Missing completion record")
    return info


def readonly(database):
    db = sqlite3.connect(Path(database).resolve().as_uri() + "?mode=ro", uri=True)
    db.execute("PRAGMA trusted_schema=OFF")
    db.execute("PRAGMA query_only=ON")
    # Keep a single snapshot for the entire trace, including shared subpaths.
    db.execute("BEGIN")
    return db


def trace(database, targets, max_nodes=2048, max_depth=256):
    """Return a shared proof DAG rather than enumerating all possible paths."""
    targets = list(dict.fromkeys(targets))
    if (not targets or len(targets) > 128 or not len(targets) <= max_nodes <= 50000
            or not 0 <= max_depth <= 50000):
        raise ValueError("Use 1..128 targets, sufficient node capacity and bounds up to 50000")
    with closing(readonly(database)) as db:
        report = summary(db)
        chosen = "recorded-first" if report["mode"] == "first" else "possible-min-depth"
        pending = [(number, 0) for number in targets]
        seen = set(targets)
        nodes, edges, roots, cuts = [], [], [], []
        for v, steps in pending:
            row = db.execute("""
                SELECT n.label,n.labelHash,n.kind,w.depth,w.source,w.incoming
                FROM nodes n JOIN witness w ON n.id=w.id WHERE n.id=?""", (v,)).fetchone()
            if not row:
                raise ValueError(f"Unknown node {v}")
            label, label_hash, kind, depth, source, count = row
            nodes.append(dict(id=v, label=label, labelHash=label_hash, kind=kind,
                              depth=depth, incoming=count))
            if kind == "root":
                roots.append(v)
                continue
            if kind == "isolated" or steps >= max_depth:
                cuts.append(dict(id=v, limit="isolated" if kind == "isolated" else "depth"))
                continue
            if kind == "condition":
                causes = db.execute("""
                    SELECT source,reason,kind,copies FROM edges WHERE target=? ORDER BY kind""",
                                    (v,)).fetchall()
                if [c[2] for c in causes] != ["primary", "secondary"]:
                    raise ValueError(f"Invalid condition witness at node {v}")
            else:
                causes = db.execute("""
                    SELECT source,reason,kind,copies FROM edges
                    WHERE target=? AND source=? ORDER BY reason,kind LIMIT 1""",
                                    (v, source)).fetchall()
                if not causes:
                    raise ValueError(f"Missing witness at node {v}")

            # Never emit just one input to a condition, even near a limit.
            extra = set(c[0] for c in causes) - seen
            if len(seen) + len(extra) > max_nodes:
                cuts.append(dict(id=v, limit="nodes"))
                continue
            for u, reason, role, copies in causes:
                edges.append(dict(source=u, target=v, reason=reason, kind=role, copies=copies))
                if u not in seen:
                    seen.add(u)
                    pending.append((u, steps + 1))
        return dict(dgmlSha256=report["dgmlSha256"], mode=report["mode"], witness=chosen,
                    targets=targets, complete=not cuts, boundary=cuts, nodes=nodes, edges=edges, roots=roots)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest="action", required=True)
    create = actions.add_parser("build", help="validate and index an ILC graph")
    create.add_argument("dgml", type=Path)
    create.add_argument("database", type=Path)
    create.add_argument("--ids", type=Path, help="observer TSV (defaults to adjacent .dgml.ids.tsv)")
    create.add_argument("--mode", choices=("auto", "first", "all"), default="auto",
                        help="declare the ILC log strategy if known")
    inspect = actions.add_parser("summary", help="read the completed import summary")
    inspect.add_argument("database", type=Path)
    show = actions.add_parser("trace", help="trace recorded First causes or a possible rooted witness")
    show.add_argument("database", type=Path)
    show.add_argument("targets", type=node_id, nargs="+", metavar="ID")
    show.add_argument("--max-nodes", type=int, default=2048, help="maximum distinct nodes (default 2048)")
    show.add_argument("--max-depth", type=int, default=256, help="reverse traversal edge limit (default 256)")
    args = parser.parse_args(argv)
    try:
        if args.action == "build":
            result = build(args.dgml, args.database, args.mode, args.ids)
        elif args.action == "summary":
            with closing(readonly(args.database)) as db:
                result = summary(db)
        else:
            result = trace(args.database, args.targets, args.max_nodes, args.max_depth)
        print(json.dumps(result, indent=2))
        return 0 if result["complete"] else 3
    except (OSError, ValueError, sqlite3.Error, expat.ExpatError) as exc:
        print(f"ilc_graph: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
