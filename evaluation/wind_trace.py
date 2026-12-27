#!/usr/bin/env python3
"""Trace static retention witnesses in a WindAOT --closure directory.

Run wind_trace.py DIRECTORY METHOD_ID [METHOD_ID ...] [--last]. The path for
each request follows admissions only. Links in the graph also explain slot
activation, receiver construction, scan reuse, and shared implementations.
IDs in this report are local to this conversion. Cross-build comparisons
should use the original MVID and token together with the exact arguments.
"""

import argparse
from array import array
from collections import deque
from contextlib import ExitStack
import json
from pathlib import Path
import sys


# A report can contain millions of strings. Keep numeric positions, seek to
# selected rows, and stream the token and body tables once at the end.
class Table:
    MAX_DENSE_ID = 4_194_304

    def __init__(self, stack, root, name, columns, key=None):
        self.name = name
        path = root / (name + ".tsv")
        self.file = None
        if not path.exists() and name != "methods":
            return
        self.file = stack.enter_context(path.open("rb"))
        self.header = self.file.readline().decode("utf-8-sig").rstrip("\r\n").split("\t")
        missing = set(columns.split()) - set(self.header)
        if missing or len(set(self.header)) != len(self.header):
            raise ValueError(f"Invalid {path.name} header, missing {sorted(missing)} or duplicate columns")
        self.start = self.file.tell()
        if key is None:
            return
        self.key = self.header.index(key)
        self.max_id = 0
        # Numeric IDs are dense in a normal closure. Very sparse IDs fall back
        # to streaming so a single corrupt ID cannot force a huge allocation.
        self.head = array("I", [0])
        self.prev = array("I", [0])
        self.offsets = array("I" if path.stat().st_size < 2**32 else "Q", [0])
        pos = self.start
        for line in self.file:
            parts = line.split(b"\t", self.key + 1)
            if len(parts) <= self.key:
                raise ValueError(f"Short {name}.tsv row at byte {pos}")
            try:
                number = int(parts[self.key])
            except ValueError as error:
                raise ValueError(f"Invalid {key} in {name}.tsv at byte {pos}") from error
            if number > self.max_id:
                self.max_id = number
            if 0 < number < self.MAX_DENSE_ID:
                if number >= len(self.head):
                    self.head.extend(array("I", [0]) * (number - len(self.head) + 4096))
                self.prev.append(self.head[number])
                self.head[number] = len(self.offsets)
                self.offsets.append(pos)
            pos += len(line)

    def decode(self, values):
        if len(values) != len(self.header):
            raise ValueError(f"Wrong column count in {self.name}.tsv")
        return dict(zip(self.header, (v.decode("utf-8") for v in values)))

    def stream(self):
        if self.file:
            self.file.seek(self.start)
            for line in self.file:
                cells = line.rstrip(b"\r\n").split(b"\t")
                if len(cells) != len(self.header):
                    raise ValueError(f"Wrong column count in {self.name}.tsv")
                yield cells

    def matches(self, number):
        """Yield (file order, row) without materializing the matching set."""
        if not self.file or number <= 0 or number > self.max_id:
            return
        if number >= self.MAX_DENSE_ID:
            for index, values in enumerate(self.stream()):
                if int(values[self.key]) == number:
                    yield index, self.decode(values)
            return
        index = self.head[number] if number < len(self.head) else 0
        while index:
            pos = self.offsets[index]
            self.file.seek(pos)
            yield pos, self.decode(self.file.readline().rstrip(b"\r\n").split(b"\t"))
            index = self.prev[index]


def select(rows, last, valid=None):
    """Keep one applicable witness and expose multiplicity, without a row list."""
    chosen = order = None
    count = 0
    for pos, row in rows:
        if valid and not valid(row):
            continue
        count += 1
        if order is None or (pos > order if last else pos < order):
            chosen, order = row, pos
    if chosen is not None and count != 1:
        chosen["matches"] = count
    return chosen


def numbers(row, fields):
    if row is not None:
        for key in fields.split():
            if key in row:
                row[key] = int(row[key]) if row[key] != "" else None
    return row


def dispatch_witness(tables, method, importer, last):
    # Only dispatch.tsv establishes that this receiver/slot/target survived.
    # A site sharing the slot alone cannot prove it caused the admission.
    pair = select(tables["dispatch"].matches(method), last,
                  lambda r: int(r["slot"]) > 0 and int(r["receiver"]) > 0)
    if not pair:
        return None
    numbers(pair, "slot receiver target caller offset")
    slot, caller, offset = pair["slot"], pair["caller"], pair["offset"]

    def site(who, where):
        return numbers(select(tables["sites"].matches(slot), last,
                              lambda r: int(r["caller"]) > 0
                              and (not who or int(r["caller"]) == who)
                              and (where is None or r["offset"] != "" and int(r["offset"]) == where)),
                       "slot caller offset")

    pair["site"] = site(caller, offset)
    pair["siteMatch"] = ("missing" if pair["site"] is None else
                         "slot-only" if not caller else
                         "slot-caller" if offset is None else "exact")
    if importer and importer != caller:
        pair["importerSite"] = site(importer, None)
    return pair


def allocation(tables, type_id, last):
    return numbers(select(tables["allocations"].matches(type_id), last), "type importer line")


def read_node(tables, mid, depth, last):
    row = select(tables["methods"].matches(mid), last)
    node = numbers(row, "id owner module hasIL reachable scanned body canonical sharedOwner sharedImpl entry rgctx synthetic")
    if node is None:
        return {"id": mid, "depth": depth, "boundary": "method-not-recorded"}, []
    node["depth"] = depth
    admission = numbers(select(tables["admissions"].matches(mid), last), "method importer line")
    node["admission"] = admission
    importer = admission["importer"] if admission else None
    if importer is None:
        node["boundary"] = "admission-not-recorded"
    elif importer == 0:
        node["boundary"] = "no-importer"
    links = [("importer", importer)]
    pair = dispatch_witness(tables, mid, importer, last)
    node["dispatch"] = pair
    if pair:
        site = pair["site"]
        links.append(("dispatch-caller", pair["caller"]))
        if not pair["caller"] and site:
            links.append(("slot-site", site["caller"]))
        cause = allocation(tables, pair["receiver"], last)
        pair["allocation"] = cause
        if cause:
            links.append(("receiver-allocation", cause["importer"]))
        links.append(("slot-declaration", pair["slot"]))
    reuse = numbers(select(tables["reuse"].matches(mid), last), "method representative")
    node["reuse"] = reuse
    if reuse:
        links.append(("scan-representative", reuse["representative"]))
    for field in ("entry", "sharedImpl", "sharedOwner"):
        if node.get(field) != mid:
            links.append((field, node.get(field)))
    return node, links


def graph(tables, requested, max_depth, max_nodes, last):
    depths = dict.fromkeys(requested, 0)
    queue = deque(requested)
    nodes = {}
    truncated = False
    while queue:
        mid = queue.popleft()
        depth = depths[mid]
        node, candidates = read_node(tables, mid, depth, last)
        nodes[mid] = node
        links = node["links"] = []
        for relation, target in candidates:
            if not target:
                continue
            if target in depths:
                state = "self" if target == mid else "seen"
            elif depth >= max_depth:
                state = "depth-limit"
                truncated = True
            elif len(depths) >= max_nodes:
                state = "node-limit"
                truncated = True
            else:
                state = "followed"
                depths[target] = depth + 1
                queue.append(target)
            links.append({"relation": relation, "method": target, "state": state})
    return nodes, truncated


def admission_path(nodes, root, max_depth):
    chain, seen = [], set()
    current = root
    while current not in seen:
        seen.add(current)
        chain.append(current)
        node = nodes[current]
        if "boundary" in node:
            return {"method": root, "chain": chain, "boundary": node["boundary"]}
        link = next(edge for edge in node["links"] if edge["relation"] == "importer")
        current = link["method"]
        if len(chain) > max_depth or current not in nodes:
            return {"method": root, "chain": chain, "next": current,
                    "boundary": "depth-limit" if len(chain) > max_depth else link["state"]}
    return {"method": root, "chain": chain, "next": current, "boundary": "cycle"}


def read_types(tables, nodes, last):
    wanted = set()
    for node in nodes.values():
        if node.get("owner"):
            wanted.add(node["owner"])
        if node.get("dispatch"):
            wanted.add(node["dispatch"]["receiver"])
    types = {}
    # Owner aliases are type IDs, never method IDs.
    for _ in range(2):
        aliases = set()
        for tid in sorted(wanted):
            item = numbers(select(tables["types"].matches(tid), last),
                           "id module model constructed typeInfo valueType interface sharedOwner")
            types[tid] = item or {"id": tid, "boundary": "type-not-recorded"}
            if item and item.get("sharedOwner"):
                aliases.add(item["sharedOwner"])
        wanted = aliases - types.keys()
    return types


def symbols(tables, nodes, last):
    table = tables["bodies"]
    found = {}
    if table.file:
        wanted = {n.get(k) for n in nodes.values() for k in ("id", "entry", "sharedImpl")}
        column = table.header.index("method")
        for cells in table.stream():
            mid = int(cells[column])
            if mid in wanted and (last or mid not in found):
                found[mid] = table.decode(cells)["symbol"]
    for mid, node in nodes.items():
        node["symbol"] = found.get(mid)
        if node.get("entry"):
            node["entrySymbol"] = found.get(node["entry"])
        if node.get("sharedImpl"):
            node["sharedSymbol"] = found.get(node["sharedImpl"])


def definition_tokens(tables, nodes, types):
    # Module ID zero is valid. The token by itself is only module-local.
    module_ids = {n["module"] for group in (nodes, types) for n in group.values() if "module" in n}
    table = tables["modules"]
    modules = {}
    if table.file:
        index = table.header.index("id")
        for raw in table.stream():
            mid = int(raw[index])
            if mid in module_ids:
                if mid in modules:
                    raise ValueError(f"Duplicate module ID {mid}")
                modules[mid] = numbers(table.decode(raw), "id framework diet")
    keys = {}
    for group, kind in ((nodes, "MethodDef"), (types, "TypeDef")):
        for item in group.values():
            token = item.get("token", "")
            module = modules.get(item.get("module"))
            if not token or token == "00000000":
                item["tokenStatus"] = "no-token"
            elif not module:
                item["tokenStatus"] = "module-not-recorded"
            else:
                item["tokenStatus"] = "unmapped"
                key = (module["assembly"], module["mvid"].lower(), kind, token.lower())
                keys.setdefault(key, []).append(item)
    table = tables["tokens"]
    if table.file and keys:
        columns = [table.header.index(name) for name in ("assembly", "outputMvid", "kind", "outputToken")]
        wanted = {tuple(part.encode() for part in key): targets for key, targets in keys.items()}
        a, m, k, t = columns
        for raw in table.stream():
            targets = wanted.get((raw[a], raw[m].lower(), raw[k], raw[t].lower()))
            if not targets:
                continue
            row = table.decode(raw)
            if (row["action"] == "removed" or not row["inputMvid"]
                    or row["inputToken"] in ("", "00000000")):
                continue
            original = {"mvid": row["inputMvid"], "token": row["inputToken"], "action": row["action"]}
            for target in targets:
                if target["tokenStatus"] == "unmapped":
                    target["original"] = original
                    target["tokenStatus"] = "mapped"
                elif target.get("original") != original:
                    target.pop("original", None)
                    target["tokenStatus"] = "ambiguous"
    return [modules[i] for i in sorted(modules)]


def trace(directory, method_ids, *, max_depth=16, max_nodes=96, last=False):
    root = Path(directory)
    requested = list(dict.fromkeys(method_ids))
    if not requested or any(i <= 0 for i in requested):
        raise ValueError("Provide positive method IDs")
    if max_depth < 0 or max_nodes < len(requested):
        raise ValueError("Use a nonnegative depth and allow at least one node per requested ID")
    summary = root / "summary.json"
    info = json.loads(summary.read_text(encoding="utf-8-sig")) if summary.is_file() else {}
    if info.get("schema", 1) != 1:
        raise ValueError("Unsupported closure schema")
    with ExitStack() as stack:
        tables = {}
        for name, key, columns in (
            ("methods", "id", "id owner module token name"),
            ("admissions", "method", "method importer origin line phase"),
            ("dispatch", "target", "kind slot receiver target caller offset"),
            ("sites", "slot", "kind slot caller offset"),
            ("allocations", "type", "type importer origin line phase"),
            ("reuse", "method", "method representative"),
            ("types", "id", "id module token owner"),
            ("modules", None, "id assembly mvid"),
            ("bodies", None, "method symbol"),
            ("tokens", None, "assembly inputMvid outputMvid kind inputToken outputToken action"),
        ):
            tables[name] = Table(stack, root, name, columns, key)
        nodes, truncated = graph(tables, requested, max_depth, max_nodes, last)
        paths = [admission_path(nodes, i, max_depth) for i in requested]
        types = read_types(tables, nodes, last)
        symbols(tables, nodes, last)
        modules = definition_tokens(tables, nodes, types)
        return {
            "schema": 1, "stage": info.get("stage"), "selection": "last" if last else "first",
            "meaning": [
                "Static retention witnesses. Dynamic calls and their order cannot be inferred.",
                "Paths follow admissions. No importer can also mean compiler planning or runtime support.",
                "Admissions may be provisional. Inspect reachable for final membership and body for compiled code.",
                "Dispatch joins a slot and receiver. An importer site is additional evidence for that slot.",
                "Projected names describe a comparison model. Entry and sharedImpl describe code generation.",
                "Check-stage reports do not establish that a native build ran. Node and depth limits count methods.",
            ],
            "limits": {"maxDepth": max_depth, "maxNodes": max_nodes},
            "missingTables": [name for name, table in tables.items() if not table.file],
            "truncated": truncated or any(p["boundary"].endswith("-limit") for p in paths),
            "paths": paths, "methods": list(nodes.values()), "types": list(types.values()), "modules": modules,
        }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("closure", type=Path)
    parser.add_argument("method", type=int, nargs="+", metavar="METHOD_ID")
    parser.add_argument("--max-depth", type=int, default=16)
    parser.add_argument("--max-nodes", type=int, default=96)
    parser.add_argument("--last", action="store_true", help="Select the last applicable row in each table")
    args = parser.parse_args(argv)
    try:
        report = trace(args.closure, args.method, max_depth=args.max_depth,
                       max_nodes=args.max_nodes, last=args.last)
    except (OSError, ValueError, IndexError) as error:
        parser.error(str(error))
    print(json.dumps(report, ensure_ascii=True, indent=2))


if __name__ == "__main__":
    main()
