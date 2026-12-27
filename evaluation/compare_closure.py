#!/usr/bin/env python3
"""Compare definitions and instantiations only on byte-identical application IL.

The SDK runtime pack and the framework loaded by WindAOT are separate inputs.
Keep their raw census in the report. Do not join unrelated MethodDef tokens.
"""

import argparse
from array import array
from collections import Counter, defaultdict
import hashlib
import json
from pathlib import Path
import re
import sqlite3
import sys


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def rows(path, header):
    expected = header.split()
    with path.open("r", encoding="utf-8-sig") as f:
        if f.readline().rstrip("\n").split("\t") != expected:
            raise ValueError(f"unexpected header in {path.name}")
        for number, line in enumerate(f, 2):
            fields = line.rstrip("\n").split("\t")
            if len(fields) != len(expected):
                raise ValueError(f"wrong column count in {path.name} at {number}")
            yield fields


def manifest(closure):
    summary = read_json(closure / "summary.json")
    if summary.get("schema") != 1 or summary["stage"] not in ("emit", "check"):
        raise ValueError("unknown WindAOT closure schema or stage")
    emit = summary["stage"] == "emit"
    job = read_json(closure.parent.parent / "windaot.json" if emit else closure.parent / "summary.json")
    if not emit and not job["passedStaticAnalysis"]:
        raise ValueError("failed static analysis is not a complete comparison")
    items = job["assemblies" if emit else "inputs"]
    apps = {}
    for item in items:
        fields = {k.lower(): v for k, v in item.items()}
        name = fields["name"]
        if name in apps or not name or len(fields["sha256"]) != 64:
            raise ValueError("ambiguous input assembly")
        apps[name] = (fields["mvid"].lower(), fields["sha256"].lower())
    if not apps:
        raise ValueError("no application assemblies")
    return summary, job, apps


def verify_inputs(ilc, apps, job):
    """Read literal paths from a trusted local ILC response. Never run its arguments."""
    matched = {}
    flags = {}
    knobs = {}
    descriptors = []
    entries = []
    references = {}
    initialization = []
    os_name = arch = ""
    response = ilc / "ilc.rsp"
    for line in response.read_text(encoding="utf-8-sig").splitlines():
        line = line.strip()
        if line.startswith("--feature:") or line.startswith("--runtimeknob:"):
            key, value = line.split(":", 1)[1].split("=", 1)
            target = flags if line.startswith("--feature:") else knobs
            if key in target:
                raise ValueError(f"duplicate ILC setting {key}")
            target[key] = value
        elif line.startswith("--initassembly:"):
            initialization.append(line.split(":", 1)[1])
        elif line.startswith("@"):
            raise ValueError("expand nested ILC response files before comparison")
        elif line.startswith("--targetos:"):
            os_name = line.split(":", 1)[1]
        elif line.startswith("--targetarch:"):
            arch = line.split(":", 1)[1]
        elif line.startswith("--descriptor:"):
            file = Path(line.split(":", 1)[1].strip('"'))
            descriptors.append(digest(file if file.is_absolute() else ilc / file))
        elif line.startswith("-r:") or line.lower().endswith((".dll", '.dll"')) and not line.startswith("-"):
            file = Path(line.removeprefix("-r:").strip('"'))
            if not line.startswith("-r:"):
                entries.append(file.stem)
            else:
                key = file.name
                if key in references:
                    raise ValueError(f"duplicate ILC assembly reference {key}")
                references[key] = digest(file if file.is_absolute() else ilc / file)
            if file.stem in apps:
                name = file.stem
                actual = digest(file if file.is_absolute() else ilc / file)
                if actual != apps[name][1]:
                    raise ValueError(f"different input IL for {name}")
                matched[name] = actual
    if matched.keys() != apps.keys():
        raise ValueError("missing ILC application inputs: " + ", ".join(sorted(apps.keys() - matched.keys())))
    if entries != [next(iter(apps))]:
        raise ValueError("different or ambiguous main assembly")
    if job["platform"] != {"win": "windows", "linux": "linux"}.get(os_name) or job["target"] != arch:
        raise ValueError("different target platform or architecture")
    return dict(assemblies=len(matched), entry=entries[0], response=digest(response), features=flags,
                references=references, initialize=initialization, framework=job["framework"],
                runtimeKnobs=knobs, descriptors=descriptors, windRoots=job["reflectionRoots"],
                windTrim=job["reflectionTrimLevel"], windDiet=job["ilDiet"], target=arch, os=os_name)


# Each bit is a predicate on one observation. Multiple predicates need not
# name distinct entities, e.g. an emitted body can be an ordinary IL root.
W_IL, W_REAL, W_BODY, W_MODEL, W_ALLOC, W_TI, W_METHOD, W_FIELD, W_PROP, W_EVENT, W_INVOKE = (
    1 << i for i in range(11))
S_IL, S_REAL, S_BODY, S_ALLOC, S_TYPE, S_METHOD, S_FIELD, S_PROP, S_EVENT, S_METATYPE = (
    1 << i for i in range(11, 21))
F_IL, F_REAL, F_BODY, F_ALLOC, F_TYPE, F_INVOKE, F_PHYSICAL = (1 << i for i in range(21, 28))
S_ANY, F_ANY, S_ANY_BODY, F_ANY_BODY, S_ALLOC_EXACT, F_ALLOC_EXACT, W_ALLOC_EXACT = (
    1 << i for i in range(28, 35))
TOKEN_KIND = {"02": "type", "04": "field", "06": "method", "14": "event", "17": "property"}
MEMBER = {"method": W_METHOD, "constructor": W_METHOD, "field": W_FIELD,
          "event": W_EVENT, "property": W_PROP}
SCAN_METADATA = {"type-metadata": S_METATYPE, "method-metadata": S_METHOD,
                 "field-metadata": S_FIELD, "property-metadata": S_PROP, "event-metadata": S_EVENT}
ILC_HEADER = "id labelHash kind role assembly mvid token definition owner name arity arguments signature header flags nativeHandle"


def concrete(owner, args=""):
    for s in (owner, args):
        if ("[System.Private.CoreLib]System.__Canon" in s or "[System.Private.CoreLib]System.__UniversalCanon" in s
                or "[<" in s or "fnptr:" in s or re.search(r"!\d", s)):
            return False
    return not re.search(r"`\d+(?:\+[^\[]+)?$", owner)


def ilc_mask(phase, kind, role, owner, args, flags):
    if phase == "maps":
        return F_INVOKE if role == "invoke-map" else 0
    scan = phase == "scan"
    if role == "body" or kind == "ShadowConcreteMethodNode":
        mask = S_ANY if scan else F_ANY
        if role == "body":
            mask |= S_ANY_BODY if scan else F_ANY_BODY
        tags = flags.split(",")
        if "no-il" in tags:
            return mask
        mask |= S_IL if scan else F_IL
        if concrete(owner, args):
            mask |= S_REAL if scan else F_REAL
        if role == "body":
            mask |= S_BODY if scan else F_BODY
            if not scan and "folded" not in tags:
                mask |= F_PHYSICAL
        return mask
    if role == "constructed":
        mask = (S_ALLOC | S_TYPE) if scan else (F_ALLOC | F_TYPE)
        if concrete(owner):
            mask |= S_ALLOC_EXACT if scan else F_ALLOC_EXACT
        return mask
    if role == "type":
        return S_TYPE if scan else F_TYPE
    return SCAN_METADATA.get(role, 0) if scan else 0


class Index:
    def __init__(self, db, apps):
        self.db, self.apps = db, apps
        self.spellings = {"": 0}
        self.defs = {}
        self.tally = defaultdict(Counter)
        self.skips = Counter()
        self.ilc_assemblies = set()
        self.folding = False
        self.il_status = set()
        self.outstanding = []
        db.executescript("""
            PRAGMA journal_mode=DELETE;
            PRAGMA synchronous=NORMAL;
            PRAGMA cache_size=-98304;
            PRAGMA temp_store=FILE;
            CREATE TABLE inputs(assembly TEXT PRIMARY KEY, mvid TEXT, sha256 TEXT);
            CREATE TABLE provenance(file TEXT PRIMARY KEY, sha256 TEXT NOT NULL);
            CREATE TABLE definitions(id INTEGER PRIMARY KEY, assembly TEXT, token TEXT,
                declaringType TEXT, name TEXT, kind TEXT, UNIQUE(assembly,token));
            CREATE TABLE spellings(id INTEGER PRIMARY KEY, text TEXT);
            CREATE TABLE observations(source TEXT, witness INTEGER, mask INTEGER, def INTEGER,
                owner INTEGER, args INTEGER, projectedOwner INTEGER, projectedArgs INTEGER);
            CREATE TABLE causes(method INTEGER PRIMARY KEY, importer INTEGER, reason TEXT, line INTEGER, phase TEXT);
            CREATE TABLE delta(section TEXT, def INTEGER, owner INTEGER, args INTEGER,
                windRows INTEGER, ilcRows INTEGER, windWitness INTEGER, ilcWitness INTEGER);
        """)
        db.executemany("INSERT INTO inputs VALUES(?,?,?)", ((a, *i) for a, i in apps.items()))

    def text(self, name):
        return self.spellings.setdefault(name, len(self.spellings))

    def definition(self, asm, token, declaring, name=""):
        if len(token) != 8 or token[:2] not in TOKEN_KIND or int(token[2:], 16) == 0:
            raise ValueError(f"not a definition token: {token}")
        key = (asm, token)
        existing = self.defs.get(key)
        if existing:
            idx, previous = existing
            if previous and declaring and previous != declaring:
                raise ValueError(f"conflicting declaring types for {asm} {token}")
            if not previous and declaring:
                self.db.execute("UPDATE definitions SET declaringType=? WHERE id=?", (declaring, idx))
                self.defs[key] = idx, declaring
            return idx
        index = len(self.defs) + 1
        self.defs[key] = index, declaring
        self.db.execute("INSERT INTO definitions VALUES(?,?,?,?,?,?)",
                        (index, asm, token, declaring, name, TOKEN_KIND[token[:2]]))
        return index

    def observe(self, source, witness, mask, definition, owner, args, projected_owner, projected_args):
        if mask:
            self.outstanding.append((source, witness, mask, definition, owner, args, projected_owner, projected_args))
            if len(self.outstanding) >= 8192:
                self.flush()

    def flush(self):
        self.db.executemany("INSERT INTO observations VALUES(?,?,?,?,?,?,?,?)", self.outstanding)
        self.outstanding.clear()

    def ilc(self, folder):
        # A later owner/member comparison must decode the exact metadata log
        # that accompanied the graph and its reflection maps.
        if (folder / "metadata.log").is_file():
            self.db.execute("INSERT INTO provenance VALUES(?,?)", ("metadata.log", digest(folder / "metadata.log")))
        for phase, file in (("scan", "scan.dgml.ids.tsv"), ("final", "final.dgml.ids.tsv"),
                            ("maps", "final.dgml.maps.tsv")):
            self.db.execute("INSERT INTO provenance VALUES(?,?)", (file, digest(folder / file)))
            for i, r in enumerate(rows(folder / file, ILC_HEADER)):
                node, _, kind, role, asm, mvid, token, declaring, owner, name, _, args, _, _, flags, _ = r
                if int(node) != i:
                    raise ValueError(f"nonsequential {phase} node ID {node}")
                if not role:
                    continue
                metric = kind if role == "shadow" else role
                self.tally[phase][metric] += 1
                if "no-il" in flags.split(","):
                    self.il_status.add(phase)
                    self.tally[phase + ".noIL"][metric] += 1
                if not token:
                    self.tally[phase + ".noDefinition"][metric] += 1
                    continue
                if phase == "final" and role == "body" and "folded" in flags.split(","):
                    self.folding = True
                if asm not in self.apps:
                    continue
                if self.apps[asm][0] != mvid.lower():
                    raise ValueError(f"ILC MVID mismatch for {asm}")
                self.ilc_assemblies.add(asm)
                self.tally[phase + ".application"][metric] += 1
                mask = ilc_mask(phase, kind, role, owner, args, flags)
                if mask:
                    d = self.definition(asm, token, declaring, name)
                    t, a = self.text(owner), self.text(args)
                    self.observe(phase, i, mask, d, t, a, t, a)
        self.flush()

    def wind(self, folder, summary, job):
        for file in ("admissions.tsv", "methods.tsv", "modules.tsv", "types.tsv", "dispatch.tsv", "members.tsv",
                     "tokens.tsv", "definitions.tsv", "allocations.tsv", "sites.tsv", "summary.json"):
            if (folder / file).is_file():
                self.db.execute("INSERT INTO provenance VALUES(?,?)", (file, digest(folder / file)))
        modules = {}
        for mid, asm, _, mvid, sha, _, rewritten in rows(folder / "modules.tsv", "id assembly version mvid sha256 framework diet"):
            if mid in modules or any(a[0] == asm for a in modules.values()):
                raise ValueError(f"ambiguous loaded module {mid}, {asm}")
            if asm in self.apps and rewritten == "0" and (mvid, sha) != self.apps[asm]:
                raise ValueError(f"untrimmed input identity changed for {asm}")
            modules[mid] = (asm, mvid, rewritten == "1")
        local = {a: m for m, (a, _, _) in modules.items() if a in self.apps}
        if local.keys() != self.apps.keys():
            raise ValueError("wind module set differs from supplied input")
        remap = {}
        covered = set()
        if job["ilDiet"]:
            for asm, src, dst, kind, old, new, action in rows(
                    folder / "tokens.tsv", "assembly inputMvid outputMvid kind inputToken outputToken action"):
                if asm not in local:
                    continue
                mid = local[asm]
                if src != self.apps[asm][0] or dst != modules[mid][1]:
                    raise ValueError("token map MVID mismatch")
                covered.add(asm)
                self.tally["diet"][action] += 1
                if action == "removed":
                    if new != "00000000":
                        raise ValueError("removed row has a new token")
                    continue
                if (mid, new) in remap or old[:2] != new[:2]:
                    raise ValueError("ambiguous ILDiet mapping")
                remap[mid, new] = old, action
        for asm, mid in local.items():
            if modules[mid][2] and asm not in covered:
                raise ValueError(f"no token mapping for rewritten module {asm}")

        def original(mid, token):
            if modules[mid][0] in covered:
                return remap[mid, token]
            return token, "unchanged"

        owners = {}
        closed_owners = set()
        type_count = model_count = allocations = 0
        for r in rows(folder / "types.tsv",
                      "id module token definition owner projectedOwner model constructed typeInfo valueType interface sharedOwner"):
            ident, mid, token, declaring, name, proj, model, allocated, ti, *_ = r
            type_count += 1
            model_count += int(model)
            allocations += int(allocated)
            asm = modules.get(mid, ("",))[0]
            if asm not in local or not token:
                continue
            own, projected = self.text(name), self.text(proj)
            owners[ident] = own, projected, declaring
            if concrete(name):
                closed_owners.add(ident)
            d = self.definition(asm, original(mid, token)[0], declaring)
            mask = int(model) * W_MODEL | int(allocated) * W_ALLOC | (ti == "1") * W_TI
            if allocated == "1" and concrete(name):
                mask |= W_ALLOC_EXACT
            self.observe("type", int(ident), mask, d, own, 0, projected, 0)

        body_ids = set()
        for ident, symbol in rows(folder / "bodies.tsv", "method symbol"):
            if not symbol:
                raise ValueError("empty emitted symbol")
            body_ids.add(int(ident))
        n = summary["methods"] + 1
        projected_args = array("I", [0]) * n
        projected_owners = array("I", [0]) * n
        scanned = logical = reachable = bodies = method_count = 0
        for r in rows(folder / "methods.tsv",
                      "id owner module token name arguments projectedArguments hasIL reachable scanned body canonical sharedOwner sharedImpl entry rgctx synthetic"):
            ident, t, mid, token, name, args, proj, has_il, live, scan, body, canon, _, _, _, _, synthetic = r
            i = int(ident)
            method_count += 1
            if i != method_count or (i in body_ids) != (body == "1"):
                raise ValueError(f"inconsistent method or symbol ID {i}")
            is_il = live == has_il == "1"
            logical += is_il
            reachable += int(live)
            scanned += int(scan)
            bodies += int(body)
            asm = modules.get(mid, ("<synthetic>",))[0]
            if is_il:
                self.tally["wind.logicalByAssembly"][asm] += 1
                self.tally["wind.logicalKind"]["canonical" if canon == "1" else "other"] += 1
            if body == "1":
                self.tally["wind.bodiesByAssembly"][asm] += 1
            if asm not in local or not token or synthetic == "1":
                continue
            if t not in owners:
                self.skips["missing-method-owner"] += 1
                continue
            own, projected, declaring = owners[t]
            old, action = original(mid, token)
            if is_il:
                self.tally["wind.application"][action] += 1
            if not is_il and body == "0" and summary["stage"] == "check":
                continue
            d = self.definition(asm, old, declaring, name)
            a, p = self.text(args), self.text(proj)
            projected_args[i], projected_owners[i] = p, projected
            mask = W_IL * is_il | W_REAL * (is_il and canon == "0" and t in closed_owners and concrete("", args)) | W_BODY * (has_il == body == "1")
            self.observe("method", i, mask, d, own, a, projected, p)
        if (type_count, model_count, allocations, method_count, scanned, logical, reachable, bodies) != (
                summary["types"], summary["dependencies"]["modelTypes"], summary["dependencies"]["constructedTypes"],
                summary["methods"], summary["dependencies"]["scannedMethods"], summary["dependencies"]["reachableIlMethods"],
                summary["reachable"], summary["bodies"]):
            raise ValueError("reported WindAOT model counts do not reconcile")
        self.db.executemany("INSERT OR REPLACE INTO causes VALUES(?,?,?,?,?)",
                            rows(folder / "admissions.tsv", "method importer origin line phase"))
        if summary["stage"] == "emit":
            definitions = folder / "definitions.tsv"
            type_names = {}
            if definitions.is_file():
                for m, tok, k, full, *_ in rows(definitions, "module token kind definition name arity signature header flags"):
                    if k == "type" and modules[m][0] in local:
                        type_names[m, tok] = full
            num = 0
            for num, r in enumerate(rows(folder / "members.tsv",
                    "owner module ownerToken token kind table method direct invoke name flags"), 1):
                t, mid, type_token, token, kind, table, ident, direct, invoke, name, flags = r
                asm = modules.get(mid, ("",))[0]
                self.tally["wind.memberRows"][kind] += 1
                if flags:
                    self.tally["wind.memberFlags"][flags] += 1
                if asm not in local:
                    continue
                if not token:
                    self.skips["member-without-token"] += 1
                    continue
                own, projected, declaring = owners.get(t, (0, 0, type_names.get((mid, type_token), "")))
                d = self.definition(asm, original(mid, token)[0], declaring, name)
                mask = MEMBER[kind]
                i = int(ident)
                if i and invoke == "1" and "diagnostic" not in flags.split(",") and projected_owners[i]:
                    mask |= W_INVOKE
                    projected = projected_owners[i]
                self.observe("member", num, mask, d, own, 0, projected, projected_args[i])
            if num != summary["members"]:
                raise ValueError("member count mismatch")
        self.flush()
        self.db.executemany("INSERT INTO spellings VALUES(?,?)", ((v, k) for k, v in self.spellings.items()))
        self.db.commit()
        self.spellings.clear()

    def pair(self, section, wind, ilc, level):
        # A side may provide several witnesses for one key. Retain their count
        # and a deterministic witness. The raw observations remain queryable.
        fields = {"definition": "0,0", "closed": "owner,args", "representation": "owner,args",
                  "specific": "projectedOwner,projectedArgs"}[level]
        group = "def" if level == "definition" else "def," + fields
        self.db.execute(f"""
            INSERT INTO delta
            SELECT ?,def,{fields},sum((mask & ?) != 0),sum((mask & ?) != 0),
                   min(CASE WHEN mask & ? THEN witness END),min(CASE WHEN mask & ? THEN witness END)
              FROM observations WHERE (mask & ?) != 0
             GROUP BY {group}
        """, (section, wind, ilc, wind, ilc, wind | ilc))
        both, left, right, w, i = self.db.execute("""
            SELECT count(*) FILTER(WHERE windRows>0 AND ilcRows>0),
                   count(*) FILTER(WHERE ilcRows=0), count(*) FILTER(WHERE windRows=0),
                   coalesce(sum(windRows),0),coalesce(sum(ilcRows),0) FROM delta WHERE section=?
        """, (section,)).fetchone()
        return dict(level=level, intersection=both, windOnly=left, ilcOnly=right,
                    windKeys=both + left, ilcKeys=both + right, windRows=w, ilcRows=i)

    def compare(self, emit):
        pairs = [
            ("scan-methods", W_IL, S_IL, "definition"),
            ("scan-exact", W_REAL, S_REAL, "closed"),
            ("scan-canon", W_REAL, S_BODY, "specific"),
            ("final-methods", W_IL, F_IL, "definition"),
            ("final-exact", W_REAL, F_REAL, "closed"),
            ("final-canon", W_REAL, F_BODY, "specific"),
            ("compiled-definitions", W_BODY, F_BODY, "definition"),
            ("compiled-bodies", W_BODY, F_BODY, "representation"),
            ("scan-model-types", W_MODEL, S_TYPE, "definition"),
            ("scan-constructed", W_ALLOC, S_ALLOC, "representation"),
            ("final-constructed", W_ALLOC, F_ALLOC, "representation"),
            ("scan-constructed-exact", W_ALLOC_EXACT, S_ALLOC_EXACT, "closed"),
            ("final-constructed-exact", W_ALLOC_EXACT, F_ALLOC_EXACT, "closed"),
        ]
        if emit:
            pairs += [
                ("type-info", W_TI, F_TYPE, "representation"),
                ("available-handles-vs-type-metadata", W_TI, S_METATYPE, "definition"),
                ("metadata-methods", W_METHOD, S_METHOD, "definition"),
                ("metadata-fields", W_FIELD, S_FIELD, "definition"),
                ("metadata-properties", W_PROP, S_PROP, "definition"),
                ("metadata-events", W_EVENT, S_EVENT, "definition"),
                ("invoke-candidates", W_INVOKE, F_INVOKE, "specific"),
            ]
            if self.folding:
                pairs.append(("retained-bodies", W_BODY, F_PHYSICAL, "representation"))
        if not {"scan", "final"}.issubset(self.il_status):
            raise ValueError("observer does not distinguish methods without IL. Rebuild with Build-Observer.ps1")
        # Keep the comparison including ILC delegate thunks, P/Invokes, etc.
        # explicit. These never imply that WindAOT missed an IL body.
        pairs += [("scan-with-runtime", W_IL, S_ANY, "definition"),
                  ("final-with-runtime", W_IL, F_ANY, "definition"),
                  ("scan-canon-with-runtime", W_REAL, S_ANY_BODY, "specific"),
                  ("final-canon-with-runtime", W_REAL, F_ANY_BODY, "specific")]
        result = {s: self.pair(s, a, b, level) for s, a, b, level in pairs}
        self.db.executescript("""
            CREATE INDEX delta_key ON delta(section,def);
            CREATE INDEX obs_def ON observations(def,owner,args);
            CREATE VIEW comparison AS
            SELECT x.section, d.assembly, d.token, d.declaringType, d.name, d.kind,
                   t.text AS owner, a.text AS arguments, x.windRows, x.ilcRows,
                   x.windWitness, x.ilcWitness,
                   CASE WHEN x.windRows=0 THEN 'ilc' WHEN x.ilcRows=0 THEN 'wind' ELSE 'both' END AS side
              FROM delta x JOIN definitions d ON d.id=x.def
              JOIN spellings t ON x.owner=t.id JOIN spellings a ON x.args=a.id;
        """)
        return result


def compare(wind, ilc, out):
    summary, job, apps = manifest(wind)
    profile = verify_inputs(ilc, apps, job)
    out.mkdir(parents=True, exist_ok=False)
    db = sqlite3.connect(out / "sets.sqlite")
    try:
        ix = Index(db, apps)
        ix.ilc(ilc)
        ix.wind(wind, summary, job)
        pairs = ix.compare(summary["stage"] == "emit")
        provenance = dict(db.execute("SELECT file,sha256 FROM provenance"))
        report = dict(schema=1, wind=summary, profile=profile, provenance=provenance, sections=pairs, raw=ix.tally,
                      withoutILCNodes=sorted(apps.keys() - ix.ilc_assemblies), skipped=ix.skips)
        db.commit()
        if db.execute("PRAGMA quick_check").fetchone() != ("ok",):
            raise ValueError("invalid comparison database")
    finally:
        db.close()
    with (out / "counts.tsv").open("x", encoding="utf-8", newline="\n") as f:
        columns = list(next(iter(pairs.values())))
        print("section", *columns, sep="\t", file=f)
        for key, measures in pairs.items():
            print(key, *(measures[c] for c in columns), sep="\t", file=f)
    (out / "summary.json").write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wind", type=Path, help="generated/closure or report/closure directory")
    parser.add_argument("ilc", type=Path, help="ILC observer directory containing ilc.rsp, *.ids.tsv and *.maps.tsv")
    parser.add_argument("out", type=Path, help="new output directory")
    options = parser.parse_args()
    try:
        compare(options.wind, options.ilc, options.out)
    except (KeyError, ValueError, OSError, sqlite3.Error) as exc:
        sys.exit(f"comparison failed: {exc}")
    print((options.out / "counts.tsv").read_text(encoding="utf-8"), end="")
