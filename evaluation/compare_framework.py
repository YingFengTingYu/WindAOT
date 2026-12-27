#!/usr/bin/env python3
"""Compare framework definitions observed by WindAOT and an ILC v3 observer.

Run beside compare_closure.py with WIND_CLOSURE ILC_OBSERVER NEW_DIRECTORY.
Requires Python 3.11+ and trusted local response files. Reuses the application
input and target checks. Application definitions stay in compare_closure.py.

Cross-MVID matches are nominal candidates only. ILC supplies observations, not
an inventory of every definition in its framework. An unobserved declaration
does not imply missing code. Nothing here establishes ABI or behavior.
"""

import argparse
from collections import Counter, defaultdict
from contextlib import ExitStack
import json
from pathlib import Path
import re
import sys
from typing import NamedTuple

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_closure as base


DEFINITIONS = "module token kind definition name arity signature header flags"
TYPES = "id module token definition owner projectedOwner model constructed typeInfo valueType interface sharedOwner"
METHODS = ("id owner module token name arguments projectedArguments hasIL reachable scanned body "
           "canonical sharedOwner sharedImpl entry rgctx synthetic")
MEMBERS = "owner module ownerToken token kind table method direct invoke name flags"
SIDECARS = {"scan": "scan.dgml.ids.tsv", "final": "final.dgml.ids.tsv", "maps": "final.dgml.maps.tsv"}
TOKEN = re.compile("[0-9a-f]{8}")
MODIFIERS = {"volatile", "modreq", "modopt", "pinned", "embedded-signature"}
DECLARATION_FLAGS = MODIFIERS | {"no-il", "abstract", "pinvoke", "unresolved", "fnptr"}


class Definition(NamedTuple):
    assembly: str
    mvid: str
    token: str
    kind: str
    owner: str
    name: str
    arity: str
    signature: str
    header: str
    flags: str

    @property
    def group(self):
        return self.assembly, self.kind, self.owner, self.name

    @property
    def nominal(self):
        # ILC does not emit PropertySig or the event handler type on these nodes.
        if self.kind in ("property", "event"):
            return self.group
        return self.group + (self.arity, self.signature, self.header)

    @property
    def key(self):
        return self.assembly, self.token

    def validate(self):
        if (not self.assembly or not self.mvid or not self.owner or not TOKEN.fullmatch(self.token)
                or self.token[2:] == "000000" or base.TOKEN_KIND.get(self.token[:2]) != self.kind):
            raise ValueError(f"invalid declaration {self.assembly} {self.token} {self.kind}")


def concerns(d):
    flags = set(d.flags.split(","))
    if d.kind in ("property", "event"):
        yield "name-only"
    if flags & MODIFIERS:
        yield "extended-signature"
    if "fnptr" in flags or "fnptr:" in d.signature:
        yield "function-pointer"
    if ("unresolved" in flags or "signature-error=" in d.flags
            or (d.kind in ("field", "method") and not d.signature)
            or (d.kind == "method" and (not d.header or not d.arity))):
        yield "unresolved"


def classify(d, candidates, ilc_count, same_mvid, owner_exists):
    """Resolve once per ILC definition, never by token across different MVIDs."""
    matches = [w for w in candidates if w.nominal == d.nominal]
    possible = set(concerns(d))
    selected = None
    if same_mvid:
        exact = [w for w in candidates if w.token == d.token]
        if not exact:
            raise ValueError(f"same-MVID token conflict for {d.assembly} {d.token}")
        selected = exact[0]
        decision = "mvid-token"
        if selected.nominal != d.nominal:
            possible.add("signature-conflict")
    elif matches and (len(matches) > 1 or ilc_count > 1):
        decision = "ambiguous"
    elif matches:
        selected = matches[0]
        decision = "nominal"
    elif not owner_exists:
        decision = "no-owner"
    elif not candidates:
        decision = "no-name"
    else:
        decision = "signature-differs"
    if any("unresolved" in concerns(w) for w in candidates if w != selected) and not same_mvid:
        possible.add("unresolved-overload")
    if selected:
        possible.update(concerns(selected))
        left, right = set(d.flags.split(",")), set(selected.flags.split(","))
        if ("no-il" in left) != ("no-il" in right):
            possible.add("il-presence-differs")
        if (left ^ right) & {"abstract", "pinvoke"}:
            possible.add("method-kind-differs")
    return decision, selected, len(matches), sorted(possible)


def count(hits, role, witness):
    # Store a multiplicity and first local row/node ID, never the full set of
    # generic instantiations. The source tables carry the remaining witnesses.
    if role in hits:
        hits[role][0] += 1
    else:
        hits[role] = [1, witness]


class Framework:
    def __init__(self, apps):
        self.apps = apps
        self.wind = {}
        self.ilc = {}
        self.modules = {}
        self.excluded_modules = set()
        self.wind_mvid = {}
        self.ilc_mvid = {}
        self.wind_obs = defaultdict(dict)
        self.ilc_obs = defaultdict(dict)
        self.skipped = {}
        self.owners = set()
        self.needed = set()
        self.wind_defs = Counter()
        self.raw = Counter()

    def observer(self, folder, response_hash):
        proof = folder / "sha256.json"
        hashes = base.read_json(proof) if proof.exists() else {}
        if "ilc.rsp" in hashes and hashes["ilc.rsp"].lower() != response_hash:
            raise ValueError("observer response checksum mismatch")
        has_no_il = set()
        for phase, file in SIDECARS.items():
            if file in hashes and base.digest(folder / file) != hashes[file].lower():
                raise ValueError(f"observer checksum mismatch for {file}")
            for i, row in enumerate(base.rows(folder / file, base.ILC_HEADER)):
                node, _, kind, role, asm, mvid, token, owner, _, name, arity, _, sig, header, flags, _ = row
                if int(node) != i:
                    raise ValueError(f"nonsequential {phase} node {node}")
                if not role:
                    continue
                asm = sys.intern(asm)
                mvid = mvid.lower()
                if asm in self.apps:
                    if mvid != self.apps[asm][0]:
                        raise ValueError(f"ILC application MVID mismatch for {asm}")
                    self.raw[phase + ".application"] += 1
                    continue
                if asm in self.excluded_modules:
                    self.raw[phase + ".non-framework"] += 1
                    continue
                tags = set(flags.split(","))
                if not token or "synthetic" in tags or token[:2] not in base.TOKEN_KIND:
                    why = "synthetic" if "synthetic" in tags else "unsupported-token"
                    count(self.skipped, (phase, asm, role, why), node)
                    continue
                # Early observers could name a runtime-determined TKey in a
                # layout vertex without reporting its typical declaring type.
                # This auxiliary vertex is neither a body nor a reflection row.
                if not owner and role == "method-layout-entry" and kind == "WrappedMethodEntryVertexNode":
                    count(self.skipped, (phase, asm, role, "runtime-determined-owner"), node)
                    continue
                identity = self.ilc_mvid.setdefault(asm, mvid)
                if identity != mvid:
                    raise ValueError(f"ambiguous ILC assembly {asm}")
                if "no-il" in tags:
                    has_no_il.add(phase)
                decl = ",".join(sorted(f for f in tags if f in DECLARATION_FLAGS or f.startswith("signature-error=")))
                d = Definition(asm, identity, token, base.TOKEN_KIND[token[:2]], owner, name, arity, sig, header, decl)
                previous = self.ilc.setdefault(d.key, d)
                if d is previous:
                    d.validate()
                    self.needed.add(d.group)
                elif d != previous:
                    raise ValueError(f"conflicting ILC definition for {asm} {token}")
                hits = self.ilc_obs[d.key]
                if role == "shadow":
                    role = {"ShadowConcreteMethodNode": "concrete",
                            "ShadowNonConcreteMethodNode": "nonconcrete"}[kind]
                    if role not in tags:
                        raise ValueError("need v3 shadow flags")
                if role == "body" and any(t.startswith("scan-exception=") for t in tags):
                    role = "throwing-scan"
                if role in ("body", "concrete", "nonconcrete") and "no-il" in tags:
                    role = "no-il-" + role
                count(hits, sys.intern(phase + "." + role), node)
                if phase == "final" and role == "body":
                    count(hits, "final.folded" if "folded" in tags else "final.unfolded", node)
                if role == "invoke-map":
                    if ("entrypoint" in tags) == ("abstract" in tags):
                        raise ValueError("invalid v3 invoke-map flags")
                    if "entrypoint" in tags:
                        count(hits, "maps.entrypoint", node)
        # The v2 sidecars lack this distinction, even on native entrypoints.
        if not {"scan", "final"} <= has_no_il:
            raise ValueError("cannot verify v3 no-il markers in both ILC phases")

    def load_modules(self, folder):
        modules = set()
        for mid, asm, _, mvid, sha, framework, diet in base.rows(
                folder / "modules.tsv", "id assembly version mvid sha256 framework diet"):
            if mid in self.modules or asm in modules or framework not in ("0", "1"):
                raise ValueError(f"ambiguous WindAOT module {mid}, {asm}")
            modules.add(asm)
            self.modules[mid] = asm
            if asm in self.apps:
                # The manifest identifies the original input even after ILDiet.
                if diet == "0" and (mvid.lower(), sha.lower()) != self.apps[asm]:
                    raise ValueError(f"WindAOT application identity changed for {asm}")
            elif framework == "1":
                self.wind_mvid[asm] = mvid.lower()
            else:
                self.excluded_modules.add(asm)
        if not self.apps.keys() <= modules:
            raise ValueError("missing WindAOT application module")

    def wind_row(self, table, row, mid, token, kind, synthetic=False):
        asm = self.modules[mid] if mid != "-1" else ""
        if asm and asm not in self.wind_mvid:
            category = "application" if asm in self.apps else "non-framework"
            self.raw[table + "." + category] += 1
            return None
        if synthetic or not token or not asm:
            count(self.skipped, (table, asm, kind, "synthetic" if synthetic else "no-definition"), row)
            return None
        if base.TOKEN_KIND.get(token[:2]) != kind:
            raise ValueError(f"unexpected {kind} token {token} in {table}")
        return self.wind_obs[asm, token]

    def observations(self, folder, summary):
        emit = summary["stage"] == "emit"
        types = methods = models = allocated = live = scanned = bodies = il = 0
        for types, r in enumerate(base.rows(folder / "types.tsv", TYPES), 1):
            ident, mid, token, _, _, _, model, constructed, info, *_ = r
            if int(ident) != types:
                raise ValueError(f"nonsequential WindAOT type {ident}")
            models += int(model)
            allocated += int(constructed)
            h = self.wind_row("types", ident, mid, token, "type")
            if h is None:
                continue
            if model == "1":
                count(h, "types.model", ident)
            if constructed == "1":
                count(h, "types.constructed", ident)
            if info == "1" and emit:
                count(h, "types.info", ident)
        for methods, r in enumerate(base.rows(folder / "methods.tsv", METHODS), 1):
            ident, mid, token, synth = r[0], r[2], r[3], r[-1]
            has_il, reach, scan, body = r[7:11]
            if int(ident) != methods:
                raise ValueError(f"nonsequential WindAOT method {ident}")
            live += int(reach)
            scanned += int(scan)
            bodies += int(body)
            il += has_il == reach == "1"
            if reach == scan == body == "0":
                continue
            h = self.wind_row("methods", ident, mid, token, "method", synth == "1")
            if h is None:
                continue
            prefix = "methods." if has_il == "1" else "methods.no-il-"
            if reach == "1":
                count(h, prefix + "reachable", ident)
            if scan == "1":
                count(h, prefix + "scanned", ident)
            if body == "1":
                count(h, prefix + ("body" if emit else "planned"), ident)
        dep = summary["dependencies"]
        if (types, models, allocated, methods, live, scanned, bodies, il) != (
                summary["types"], dep["modelTypes"], dep["constructedTypes"], summary["methods"],
                summary["reachable"], dep["scannedMethods"], summary["bodies"], dep["reachableIlMethods"]):
            raise ValueError("WindAOT table totals differ from closure summary")
        if emit:
            n = 0
            for n, r in enumerate(base.rows(folder / "members.tsv", MEMBERS), 1):
                _, mid, _, token, kind, _, method, direct, invoke, _, flags = r
                h = self.wind_row("members", n, mid, token, "method" if kind == "constructor" else kind)
                if h is None:
                    continue
                count(h, "members.metadata", n)
                tags = flags.split(",")
                for tag in ("definition", "diagnostic", "interface-context"):
                    if tag in tags:
                        count(h, "members." + tag, n)
                if direct == "1" and "interface-context" not in tags:
                    count(h, "members.direct", n)
                if invoke == "1" and method != "0" and "diagnostic" not in tags:
                    count(h, "members.invoke", n)
            if n != summary["members"]:
                raise ValueError("WindAOT member count differs from closure summary")

    def declarations(self, folder):
        for mid, token, kind, owner, name, arity, signature, header, flags in base.rows(
                folder / "definitions.tsv", DEFINITIONS):
            asm = self.modules[mid]
            if asm not in self.wind_mvid:
                continue
            self.wind_defs[asm] += 1
            if kind == "type":
                self.owners.add((asm, owner))
            if (asm, token) not in self.wind_obs and (asm, kind, owner, name) not in self.needed:
                continue
            d = Definition(asm, self.wind_mvid[asm], token, kind, owner, name, arity, signature, header, flags)
            d.validate()
            if d.key in self.wind:
                raise ValueError(f"duplicate WindAOT definition {asm} {token}")
            if kind == "method":
                no_il = "no-il" in flags.split(",")
                if any(k.startswith("methods.") and k.startswith("methods.no-il-") != no_il
                       for k in self.wind_obs.get(d.key, ())):
                    raise ValueError(f"inconsistent WindAOT IL flag for {asm} {token}")
            self.wind[d.key] = d
        if not self.wind_obs.keys() <= self.wind.keys():
            raise ValueError("missing observed WindAOT definition")

    def align(self):
        groups = defaultdict(list)
        for w in self.wind.values():
            if w.group in self.needed:
                groups[w.group].append(w)
        duplicates = Counter(i.nominal for i in self.ilc.values())
        selected = set()
        for i in self.ilc.values():
            if i.assembly not in self.wind_mvid:
                yield i, None, "assembly-not-loaded", 0, 0, list(concerns(i))
                continue
            candidates = groups.get(i.group, ())
            status, w, n, warnings = classify(i, candidates, duplicates[i.nominal],
                self.wind_mvid[i.assembly] == i.mvid, (i.assembly, i.owner) in self.owners)
            if w:
                if w.key in selected:
                    raise ValueError(f"two ILC definitions selected {w.key}")
                selected.add(w.key)
            yield i, w, status, len(candidates), n, warnings
        for key, hits in self.wind_obs.items():
            if hits and key not in selected:
                w = self.wind[key]
                status = "unpaired-overload" if w.group in self.needed else "no-ilc-observation"
                yield None, w, status, 0, 0, list(concerns(w))


def sections(emit):
    # Predicates are independent. One definition can have several bodies, both
    # folded and unfolded bodies, and a separate metadata entry.
    yield "scan-reachable", "method", "methods.reachable", "scan.body scan.concrete"
    yield "scan-bodies", "method", "methods.scanned", "scan.body"
    yield "final-reachable", "method", "methods.reachable", "final.body final.concrete"
    yield "scan-model-types", "type", "types.model", "scan.type scan.constructed"
    yield "scan-constructed", "type", "types.constructed", "scan.constructed"
    yield "final-constructed", "type", "types.constructed", "final.constructed"
    if not emit:
        return
    yield "emitted-bodies", "method", "methods.body", "final.body"
    yield "unfolded-bodies", "method", "methods.body", "final.unfolded"
    yield "type-info", "type", "types.info", "final.type final.constructed"
    yield "type-map", "type", "types.info", "maps.type-map"
    yield "available-handles-vs-type-metadata", "type", "types.info", "scan.type-metadata"
    for kind in ("method", "field", "property", "event"):
        yield "metadata-" + kind, kind, "members.metadata", "scan." + kind + "-metadata"
    yield "invoke-candidates", "method", "members.invoke", "maps.invoke-map"
    yield "invoke-entrypoints", "method", "members.invoke", "maps.entrypoint"
    yield "field-map", "field", "members.metadata", "maps.field-map"


COUNTS = ("windDefs ilcDefs both windOnly ilcOnly windReview ilcReview "
          "windUnpaired ilcUnpaired windRows ilcRows").split()


def record(tally, status, wind, ilc):
    tally["windRows"] += wind
    tally["ilcRows"] += ilc
    tally["windDefs"] += bool(wind)
    tally["ilcDefs"] += bool(ilc)
    if status == "unique":
        tally["both" if wind and ilc else "windOnly" if wind else "ilcOnly"] += 1
    else:
        tally["wind" + status.title()] += bool(wind)
        tally["ilc" + status.title()] += bool(ilc)


def report(data, folder, summary, profile):
    counts = {}
    by_kind = defaultdict(list)
    by_assembly = defaultdict(Counter)
    resolution = defaultdict(Counter)
    raw = Counter(data.raw)
    for section, kind, wind, ilc in sections(summary["stage"] == "emit"):
        counts[section] = Counter(dict.fromkeys(COUNTS, 0))
        by_kind[kind].append((section, wind, ilc.split()))

    with ExitStack() as stack:
        def sink(name, header):
            f = stack.enter_context((folder / (name + ".tsv")).open("x", encoding="utf-8", newline="\n"))
            f.write("\t".join(header.split()) + "\n")
            return lambda *row: f.write("\t".join(map(str, row)) + "\n")

        align = sink("alignment", "id assembly kind definition name arity signature header ilcMvid ilcToken "
                     "windMvid windToken decision quality sameName signatureMatches warnings ilcFlags windFlags "
                     "ilcRoles windRoles")
        evidence = sink("evidence", "id phase role rows first")
        possible = sink("wind-candidates", "assembly token kind definition name arity signature header flags")
        excluded = sink("excluded", "phase assembly role reason rows first")
        for key, (n, witness) in sorted(data.skipped.items()):
            excluded(*key, n, witness)
            raw[key[0] + "." + key[3] + "." + key[2]] += n
        for w in data.wind.values():
            possible(w.assembly, w.token, w.kind, w.owner, w.name, w.arity, w.signature, w.header, w.flags)
        for index, (i, w, status, names, matches, warnings) in enumerate(data.align(), 1):
            d = i or w
            quality = "unpaired" if not (i and w) else "review" if warnings else "unique"
            resolution[quality][status] += 1
            wh = data.wind_obs.get(w.key, {}) if w else {}
            ih = data.ilc_obs[i.key] if i else {}
            align(index, d.assembly, d.kind, d.owner, d.name, d.arity, d.signature, d.header,
                  i.mvid if i else "", i.token if i else "", w.mvid if w else "", w.token if w else "",
                  status, quality, names, matches, ",".join(warnings), i.flags if i else "", w.flags if w else "",
                  ",".join(ih), ",".join(wh))
            for hits in (wh, ih):
                for role, (n, first) in hits.items():
                    evidence(index, *role.split(".", 1), n, first)
                    raw[role] += n
            for section, wind, ilc in by_kind[d.kind]:
                wn = wh.get(wind, (0,))[0]
                sn = sum(ih.get(role, (0,))[0] for role in ilc)
                if wn or sn:
                    record(counts[section], quality, wn, sn)
                    record(by_assembly[d.assembly, section], quality, wn, sn)
        overall = sink("counts", "section " + " ".join(COUNTS))
        detail = sink("by-assembly", "assembly section " + " ".join(COUNTS))
        for name, totals in counts.items():
            overall(name, *(totals[k] for k in COUNTS))
        for (asm, name), totals in sorted(by_assembly.items()):
            detail(asm, name, *(totals[k] for k in COUNTS))

    result = dict(schema=1, stage=summary["stage"], applications=profile["assemblies"],
                  target=profile["target"], os=profile["os"], framework=profile["framework"],
                  responseSha256=profile["response"], windModules=data.wind_mvid, ilcModules=data.ilc_mvid,
                  windDefinitionInventory=data.wind_defs, ilcObservedDefinitions=len(data.ilc),
                  alignment=resolution, observations=raw, sections=counts, notes=[
                      "Application IL was checked, then excluded from the comparison sections.",
                      "Unique pairs include nominal matches across builds. They do not establish semantic or ABI equivalence.",
                      "Both and Only count predicates over unique pairs. Review and Unpaired counts are separate.",
                      "An unobserved declaration need not be absent. Wind has a definition inventory and ILC has graph observations.",
                      "Rows count observations. Defs collapse instantiations. Constructed tables describe static evidence.",
                      "No-IL and synthetic methods are excluded from IL body counts. Check mode has no emitted body comparison.",
                      "Evidence.first is a methods/types ID, one-based member data row, or zero-based ILC node/map ID."])
    with (folder / "summary.json").open("x", encoding="utf-8", newline="\n") as f:
        json.dump(result, f, indent=2, ensure_ascii=False)
        f.write("\n")
    return result


def compare(wind, ilc, out):
    summary, job, apps = base.manifest(wind)
    profile = base.verify_inputs(ilc, apps, job)
    data = Framework(apps)
    data.load_modules(wind)
    data.observer(ilc, profile["response"])
    data.observations(wind, summary)
    data.declarations(wind)
    out.mkdir(parents=True, exist_ok=False)
    return report(data, out, summary, profile)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wind", type=Path, help="generated/closure or report/closure directory")
    parser.add_argument("ilc", type=Path, help="ILC observer directory with ilc.rsp and three v3 sidecars")
    parser.add_argument("out", type=Path, help="new output directory")
    args = parser.parse_args()
    try:
        compare(args.wind, args.ilc, args.out)
    except (KeyError, ValueError, OSError) as exc:
        sys.exit(f"framework comparison failed ({exc})")
    print((args.out / "counts.tsv").read_text(encoding="utf-8"), end="")
