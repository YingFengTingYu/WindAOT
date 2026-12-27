#!/usr/bin/env python3
"""Join the final ILC NativeFormat log to original application IL and WindAOT.

Use a --no-ildiet closure as a declaration inventory, an observer directory
and a compare_closure.py emit database. A NativeFormat record may belong to
many owners. Neither a metadata description nor a type handle proves that a
member is invokable. Inputs must be trusted local build artifacts.
"""

import argparse
from collections import Counter, defaultdict
from contextlib import closing
import json
from pathlib import Path
import re
import sqlite3
import sys
from typing import NamedTuple

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_closure as base
import ilc_metadata as native


SECTIONS = {"type": "available-handles-vs-type-metadata", "method": "metadata-methods",
            "field": "metadata-fields", "property": "metadata-properties", "event": "metadata-events"}
MAP = "final.dgml.maps.tsv"
META = "metadata.log"


class Description(NamedTuple):
    kind: str
    assembly: str
    owner: str
    name: str
    arity: str
    signature: str
    header: str
    flags: str
    token: str

    @property
    def group(self):
        return self[:4]

    @property
    def shape(self):
        # Only MethodDef headers and arities are present in both inventories.
        # Property and event overloads still require their signature/type.
        return (self.arity, self.signature, self.header) if self.kind == "method" else (self.signature,)


def check_inputs(db, original, observer):
    _, job, apps = base.manifest(original)
    actual = {a: (m, h) for a, m, h in db.execute("SELECT * FROM inputs")}
    if apps != actual or job["ilDiet"]:
        raise ValueError("supply an original --no-ildiet closure with identical application MVIDs and hashes")
    files = dict(db.execute("SELECT file,sha256 FROM provenance"))
    if "members.tsv" not in files:
        raise ValueError("the comparison must use an emit closure with member rows")
    for file in (META, MAP):
        if files.get(file) != base.digest(observer / file):
            raise ValueError(f"missing or mismatched {file} hash; rebuild the comparison with the observer log")
    modules = {}
    for mid, asm, _, mvid, sha, _, diet in base.rows(
            original / "modules.tsv", "id assembly version mvid sha256 framework diet"):
        if asm in apps:
            if mid in modules or asm in modules.values() or diet != "0" or apps[asm] != (mvid, sha):
                raise ValueError(f"invalid original module {asm}")
            modules[mid] = asm
    if set(modules.values()) != set(apps):
        raise ValueError("incomplete application definition inventory")
    return apps, modules, {f: files[f] for f in (META, MAP, "members.tsv")}


def descriptions(observer, apps):
    # Decode the pinned log directly. Shared member handles must be paired
    # with their individual owner, including for nested types.
    with closing(sqlite3.connect("")) as db, (observer / META).open(encoding="utf-8-sig", newline="") as f:
        native.import_log(db, f)
        for row in native.Reader(db).output():
            k, handle, asm, owner, _, name, arity, _, sig, _, parent, flags, header = row
            if "unowned-member" in flags:
                raise ValueError(f"member has no scope in metadata log: {handle}")
            if asm in apps:
                d = Description(k, native.escape(asm), native.escape(owner), native.escape(name),
                                str(arity), native.escape(sig), header, ",".join(sorted(flags)), handle[2:])
                yield parent[2:], d


def maps(observer, apps):
    links = {}
    for i, r in enumerate(base.rows(observer / MAP, base.ILC_HEADER)):
        idx, _, kind, _, asm, mvid, token, owner, _, _, _, _, _, _, _, handle = r
        if int(idx) != i:
            raise ValueError("nonsequential reflection map")
        if asm not in apps or not token:
            continue
        if mvid.lower() != apps[asm][0] or base.TOKEN_KIND.get(token[:2]) != kind:
            raise ValueError(f"invalid reflection map identity {asm} {token}")
        if not handle or handle == "00000000":
            continue
        key = asm, owner, kind, handle
        if links.setdefault(key, token) != token:
            raise ValueError(f"conflicting map targets for {key}")
    return links


def inventory(original, modules, interest):
    result = defaultdict(list)
    seen = set()
    for mid, token, kind, owner, name, arity, sig, header, flags in base.rows(
            original / "definitions.tsv", "module token kind definition name arity signature header flags"):
        if mid not in modules:
            continue
        d = Description(kind, modules[mid], owner, name, arity, sig, header, flags, token)
        if d.group not in interest:
            continue
        if (not re.fullmatch("[0-9a-f]{8}", token) or token[2:] == "000000"
                or base.TOKEN_KIND.get(token[:2]) != kind or (mid, token) in seen):
            raise ValueError(f"invalid or duplicate definition {d.assembly} {token}")
        seen.add((mid, token))
        result[d.group].append(d)
    return result


def resolve(edge, candidates, mapped):
    if mapped:
        # Map tokens come from the same input module. Custom modifiers can
        # be absent from the rendered ECMA signature. Never erase them to
        # choose between overloads, even when there is just one candidate.
        target = next((x for x in candidates if x.token == mapped), None)
        if target is None:
            raise ValueError(f"reflection map contradicts original owner/name for {edge.assembly} {mapped}")
        if edge.shape == target.shape:
            return "map", mapped
        stripped = re.sub(r"mod(?:req|opt)\([^()]*\)", "", edge.signature)
        if ("embedded-signature" in target.flags.split(",") and stripped != edge.signature
                and edge._replace(signature=stripped).shape == target.shape):
            return "map-modifier", mapped
        return "map-signature-review", ""
    if edge.flags:
        return "native-flags", ""
    if not candidates:
        return "no-declaration", ""
    if any(set(d.flags.split(",")) - {"", "pinvoke", "no-il", "abstract"} for d in candidates):
        return "signature-review", ""
    matches = [d for d in candidates if d.shape == edge.shape]
    if len(matches) == 1:
        return "signature", matches[0].token
    return ("ambiguous" if matches else "signature-differs"), ""


def compare(original, observer, database, out):
    with closing(sqlite3.connect(database.resolve().as_uri() + "?mode=ro", uri=True)) as db:
        db.execute("PRAGMA query_only=ON")
        apps, modules, provenance = check_inputs(db, original, observer)
        by_kind = {}
        for kind, section in SECTIONS.items():
            by_kind[kind] = {(a, t): (w, i) for a, t, w, i in db.execute(
                "SELECT assembly,token,windRows,ilcRows FROM comparison WHERE section=?", (section,))}
    edges = list(descriptions(observer, apps))
    definitions = inventory(original, modules, {d.group for _, d in edges})
    links = maps(observer, apps)
    matches = defaultdict(dict)
    reasons, pending = Counter(), Counter()
    rows = []
    for parent, d in edges:
        key = d.assembly, d.owner, d.kind, d.token
        status, token = resolve(d, definitions[d.group], links.pop(key, ""))
        reasons[status] += 1
        if token:
            identity = d.assembly, token
            if identity in matches[d.kind]:
                raise ValueError(f"two native edges selected the same definition {identity}")
            matches[d.kind][identity] = (parent, d.token)
        else:
            pending[d.kind] += 1
        rows.append((d.assembly, d.kind, parent, d.token, d.owner, d.name, d.arity, d.signature, d.header,
                     d.flags, status, token))
    if links:
        raise ValueError(f"{len(links)} application map identities have no matching native owner/handle")

    report = dict(schema=1, assemblies=len(apps), edges=len(edges), decisions=reasons,
                  sharedOccurrences=len(edges) - len({d.token for _, d in edges}),
                  provenance=provenance, pending=sum(pending.values()), sections={})
    out.mkdir(parents=True, exist_ok=False)
    with (out / "edges.tsv").open("x", encoding="utf-8", newline="\n") as f:
        print("assembly\tkind\townerHandle\thandle\tdefinition\tname\tarity\tsignature\theader\tflags\tdecision\ttoken",
              file=f)
        for row in rows:
            print(*row, sep="\t", file=f)
    with (out / "definitions.tsv").open("x", encoding="utf-8", newline="\n") as f:
        print("assembly\tkind\ttoken\twindRows\tscanRows\townerHandle\thandle", file=f)
        for kind, observed in by_kind.items():
            final = matches[kind]
            wind = {k for k, (w, _) in observed.items() if w}
            scan = {k for k, (_, s) in observed.items() if s}
            keys = set(final)
            # An unassigned edge could change either difference. Keep
            # intersections as lower bounds but do not claim absence.
            report["sections"][kind] = dict(
                wind=len(wind), scan=len(scan), finalResolved=len(keys), pending=pending[kind],
                intersection=len(wind & keys), windOnly=None if pending[kind] else len(wind - keys),
                ilcOnly=None if pending[kind] else len(keys - wind),
                scanOnly=None if pending[kind] else len(scan - keys),
                finalOnly=None if pending[kind] else len(keys - scan))
            for identity in sorted(wind | scan | keys):
                print(identity[0], kind, identity[1], *observed.get(identity, (0, 0)),
                      *final.get(identity, ("", "")), sep="\t", file=f)
    (out / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("original", type=Path, help="closure directory from an untrimmed check or export")
    parser.add_argument("observer", type=Path, help="observer output with metadata.log and final.dgml.maps.tsv")
    parser.add_argument("database", type=Path, help="emit comparison sets.sqlite")
    parser.add_argument("out", type=Path, help="new output directory")
    args = parser.parse_args()
    try:
        result = compare(args.original, args.observer, args.database, args.out)
    except (OSError, ValueError, KeyError, sqlite3.Error) as exc:
        sys.exit(f"metadata comparison failed: {exc}")
    print(json.dumps(result, indent=2))
