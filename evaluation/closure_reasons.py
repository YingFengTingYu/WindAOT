#!/usr/bin/env python3
"""Keep the dependency witnesses for a same-input difference as a small subgraph."""

import argparse
from collections import Counter
from contextlib import closing
import json
from pathlib import Path
import sqlite3


def connect(path):
    return sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True)


def verify(db, graph, phase):
    name = phase + ".dgml.ids.tsv"
    row = db.execute("SELECT sha256 FROM provenance WHERE file=?", (name,)).fetchone()
    summary = json.loads(graph.execute("SELECT json FROM summary").fetchone()[0])
    if not row or not summary.get("complete") or row[0] != summary.get("idsSha256"):
        raise ValueError(f"the graph index and comparison must use the same {name}")
    return summary


def graph_step(graph, node):
    """One first-mark / minimum-depth witness, including both sides of an AND."""
    row = graph.execute("""SELECT n.kind, n.label, w.source, w.depth FROM nodes n
                           JOIN witness w USING(id) WHERE id=?""", (node,)).fetchone()
    if row is None:
        raise ValueError(f"unknown ILC node {node}")
    kind, label, source, depth = row
    if kind == "condition":
        edges = graph.execute("""SELECT source,reason,kind FROM edges WHERE target=?
                                 AND kind IN ('primary','secondary') ORDER BY kind""", (node,)).fetchall()
        if [e[2] for e in edges] != ["primary", "secondary"]:
            raise ValueError("incomplete combined condition")
    elif source is None:
        edges = []
    else:
        edge = graph.execute("""SELECT source,reason,kind FROM edges WHERE target=? AND source=?
                                ORDER BY reason,kind LIMIT 1""", (node, source)).fetchone()
        if edge is None:
            raise ValueError("witness does not have an edge")
        edges = [edge]
    return dict(kind=kind, label=label, depth=depth, parents=edges)


def wind_step(db, method):
    row = db.execute("SELECT importer,reason,line,phase FROM causes WHERE method=?", (method,)).fetchone()
    if row is None:
        return dict(kind="unrecorded", parents=[])
    source, reason, line, phase = row
    return dict(kind="scan" if source else "outside-scan", phase=phase, reason=reason,
                line=line, parents=[] if not source else [(source, reason, "importer")])


def collect(db, graph, phase):
    summary = verify(db, graph, phase)
    selected = []
    histogram = {"wind": Counter(), "ilc": Counter()}
    nodes = {"wind": {}, "ilc": {}}
    data = db.execute("""SELECT assembly,token,declaringType,name,side,windWitness,ilcWitness,
                                 windRows,ilcRows FROM comparison
                          WHERE section=? AND side!='both' ORDER BY assembly,token""", (phase + "-methods",))
    for assembly, token, declaring, name, side, wind, ilc, wc, ic in data:
        witness = wind if side == "wind" else ilc
        visited = nodes[side]
        pending = [witness]
        while pending:
            index = pending.pop()
            if index in visited:
                continue
            step = wind_step(db, index) if side == "wind" else graph_step(graph, index)
            visited[index] = step
            pending.extend(e[0] for e in step["parents"])
        first = visited[witness]
        if side == "wind":
            reason = first.get("reason", first["kind"])
        elif first["parents"]:
            reason = first["parents"][0][1] or "root"
        else:
            reason = first["kind"]
        histogram[side][reason] += 1
        selected.append(dict(assembly=assembly, token=token, owner=declaring, name=name, side=side,
                             witness=witness, observations=wc + ic, reason=reason))
    return dict(schema=1, phase=phase, graphMode=summary["mode"], graphSha256=summary["dgmlSha256"],
                selected=selected, directReasons=histogram, nodes=nodes)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("sets", type=Path)
    p.add_argument("graph", type=Path)
    p.add_argument("out", type=Path)
    p.add_argument("--phase", choices=("scan", "final"), default="scan")
    args = p.parse_args()
    with closing(connect(args.sets)) as db, closing(connect(args.graph)) as graph:
        result = collect(db, graph, args.phase)
    with args.out.open("x", encoding="utf-8", newline="\n") as out:
        json.dump(result, out, ensure_ascii=False)
        out.write("\n")
    for side, counts in result["directReasons"].items():
        print(side, sum(counts.values()), "definitions,", len(result["nodes"][side]), "witness nodes")
        for reason, count in counts.most_common(10):
            print(f"  {count:6d} {reason}")


if __name__ == "__main__":
    main()
