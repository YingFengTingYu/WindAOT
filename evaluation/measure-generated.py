"""Read source sizes and optional Ninja timings without launching a build."""
import argparse
from collections import Counter, defaultdict
import csv
import hashlib
import json
from pathlib import Path
import re
from statistics import median


def assembly_id(entry):
    value = entry.get("Sha256", entry.get("sha256"))
    if not isinstance(value, str) or len(value) != 64 or len(bytes.fromhex(value)) != 32:
        raise ValueError("Invalid assembly SHA-256")
    return value.lower()


def input_id(entries):
    hashes = sorted(assembly_id(item) for item in entries)
    if not hashes:
        raise ValueError("No application input")
    return hashlib.sha256("\n".join(hashes).encode("ascii")).hexdigest()


def category(name):
    if name == "generated.h":
        return "header"
    if name == "generated.cpp":
        return "primary"
    for prefix, group in (("generated_b", "body"), ("generated_m", "metadata"),
                          ("generated_data_", "data")):
        if name.startswith(prefix) and name[len(prefix):-4].isdigit():
            return group
    return "other"


def measure_sources(project, manifest):
    generated = project / "generated"
    files = [generated / "generated.h", *generated.glob("generated*.cpp")]
    if len(files) - 1 != manifest["translationUnits"] or not (generated / "generated.cpp").is_file():
        raise ValueError("Generated source count does not match windaot.json")
    groups = defaultdict(list)
    for path in files:
        groups[category(path.name)].append(path.stat().st_size)
    return {key: dict(files=len(v), bytes=sum(v), largestBytes=max(v))
            for key, v in sorted(groups.items())}


def measure_ninja(project, build):
    cache = (build / "CMakeCache.txt").read_text(encoding="utf-8-sig", errors="replace")
    home = next((line.split("=", 1)[1] for line in cache.splitlines()
                 if line.startswith("CMAKE_HOME_DIRECTORY:INTERNAL=")), None)
    if not home or Path(home).resolve() != project.resolve():
        raise ValueError("Build directory belongs to another project")
    sources = {p.name for p in (project / "generated").glob("generated*.cpp")}
    # Incremental builds can record an output more than once. Count the last
    # successful compile of each object. Parallel task durations overlap.
    latest = {}
    compiled = set()
    with (build / ".ninja_log").open(encoding="utf-8-sig", errors="replace") as log:
        if not log.readline().startswith("# ninja log v"):
            raise ValueError("Not a Ninja build log")
        for line in log:
            columns = line.rstrip("\n").split("\t")
            if len(columns) < 5:
                continue
            output = columns[3].replace("\\", "/")
            name = output.rsplit("/", 1)[-1]
            if name.startswith("cmake_pch.") and name.endswith((".obj", ".gch", ".pch")):
                # MSVC emits a .pch and an object from one action.
                output, group = output.rsplit(".", 1)[0], "pch"
            elif name.endswith((".cpp.obj", ".cpp.o")) and name.rsplit(".", 1)[0] in sources:
                source = name.rsplit(".", 1)[0]
                compiled.add(source)
                group = category(source)
            else:
                continue
            latest[output] = group, int(columns[1]) - int(columns[0])
    groups = defaultdict(list)
    for key, elapsed in latest.values():
        groups[key].append(elapsed)
    return ({key: dict(tasks=len(v), sumTaskMs=sum(v), medianTaskMs=median(v), maxTaskMs=max(v))
             for key, v in sorted(groups.items())}, len(compiled))


def measure_bodies(report, manifest):
    info = json.loads((report / "summary.json").read_bytes())
    if input_id(info["inputs"]) != input_id(manifest["assemblies"]):
        raise ValueError("Inspection uses different input assemblies")
    # Both writers put the entry point first. Sorting makes the set digest
    # independent of reference order, but it cannot detect a different entry.
    if assembly_id(info["inputs"][0]) != assembly_id(manifest["assemblies"][0]):
        raise ValueError("Inspection uses a different entry assembly")
    settings = ("framework", "platform", "target", "ilDiet", "reflectionTrimLevel",
                "reflectionRoots", "compactConsole")
    differences = [key for key in settings if info.get(key) != manifest.get(key)]
    if info.get("compactTypeof", False) != manifest.get("compactTypeof", False):
        differences.append("compactTypeof")
    if info["tool"] != manifest["version"]:
        differences.append("tool")
    counts = Counter()
    total = 0
    with_il = 0
    with (report / "s0-bodies.tsv").open(encoding="utf-8-sig", newline="") as table:
        for row in csv.DictReader(table, delimiter="\t", quoting=csv.QUOTE_NONE):
            total += 1
            if row["hasIL"] not in ("0", "1"):
                raise ValueError("Invalid body kind")
            if row["hasIL"] == "1":
                with_il += 1
            if row["hasIL"] == "1" and row["token"] != "06000000":
                counts[row["assembly"], row["token"], row["method"]] += 1
    if total != int(info["measurement"]["successfulBodyCount"]):
        raise ValueError("Incomplete body report")
    return dict(tool=info["tool"], ilDiet=info["ilDiet"], target=info["target"],
                differentSettings=differences, bodiesWithIl=with_il, bodiesWithoutIl=total - with_il,
                passed=info["passedStaticAnalysis"], reportedBodies=total,
                repeatedDefinitions=[dict(assembly=key[0], token=key[1], method=key[2], bodies=count)
                                     for key, count in counts.most_common(10) if count > 1])


def measure_sharing(table, expected_shared):
    """Count assignments once at their candidate, then follow the recorded blocking edge."""
    nodes = {}
    users = bound = hidden = 0
    with table.open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE):
            number, total, assigned, extra, parent = (int(row[k]) for k in
                                                      ("id", "users", "bound", "hidden", "dependency"))
            reason = row["reason"]
            if number <= 0 or number in nodes or not 0 <= extra <= assigned <= total:
                raise ValueError("Invalid generic sharing counts")
            if not reason or parent < 0 or (reason == "cascade") != bool(parent):
                raise ValueError("Invalid generic sharing dependency")
            if (assigned != 0) != (reason == "shared") or assigned and assigned != total:
                raise ValueError("Inconsistent generic sharing decision")
            nodes[number] = (parent, reason, total, row["owner"], row["name"], row["arguments"])
            users += total
            bound += assigned
            hidden += extra
    if bound != expected_shared:
        raise ValueError("Generic sharing total differs from the closure")
    roots = {}
    affected = Counter()
    reasons = Counter()
    for number, (_, reason, count, *_) in nodes.items():
        if reason == "shared":
            continue
        path = set()
        current = number
        while current not in roots:
            if current in path or current not in nodes:
                raise ValueError("Cyclic or missing generic sharing dependency")
            path.add(current)
            parent, cause = nodes[current][:2]
            if cause == "shared":
                raise ValueError("A successful candidate cannot block a caller")
            if not parent:
                roots[current] = current
                break
            current = parent
        root = roots[current]
        for step in path:
            roots[step] = root
        if count:
            affected[root] += count
            reasons[nodes[root][1]] += count
    top = [dict(id=number, owner=nodes[number][3], name=nodes[number][4],
                arguments=nodes[number][5], reason=nodes[number][1], affectedUsers=count)
           for number, count in affected.most_common(10)]
    sites = table.with_name("sharing-sites.tsv")
    if sites.is_file():
        by_id = {entry["id"]: entry for entry in top}
        seen = set()
        with sites.open(encoding="utf-8-sig", newline="") as stream:
            for row in csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE):
                number = int(row["id"])
                offset = int(row["ilOffset"])
                if (number in seen or number not in nodes or offset < 0 or nodes[number][0] != 0
                        or nodes[number][1] != row["reason"] or row["reason"] == "shared"):
                    raise ValueError("Invalid generic sharing site")
                seen.add(number)
                if number in by_id:
                    by_id[number].update(ilOffset=offset, site=row["site"])
    return dict(candidates=len(nodes), users=users, sharedUsers=bound, hiddenArgumentUsers=hidden,
                fallbackUsers=users-bound, fallbackReasons=dict(reasons.most_common()), largestBlockers=top)


def measure_reflection(folder, expected_members):
    """Measure retention decisions separately from the rows emitted under those owners."""
    owners = {}
    counts = Counter()
    flags = ("members", "constructors", "root", "delegateType", "selectedOwner",
             "selectedOnlyMembers", "selectedOnlyCtors")
    with (folder / "reflection-roots.tsv").open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE):
            number = int(row["type"])
            if number <= 0 or number in owners or any(row[k] not in ("0", "1") for k in flags):
                raise ValueError("Invalid reflection owner")
            members, ctors, root, delegate, selected, only_members, only_ctors = (
                row[k] == "1" for k in flags)
            if (not (members or ctors) or (only_members or selected or root or delegate) and not members
                    or (root or delegate) and only_members or only_ctors and not ctors):
                raise ValueError("Inconsistent reflection decision")
            owners[number] = (only_members, only_ctors)
            counts.update(k for k in flags if row[k] == "1")
    rows = Counter()
    selected_rows = Counter()
    with (folder / "members.tsv").open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE):
            kind = row["kind"]
            rows[kind] += 1
            owner = owners.get(int(row["owner"]))
            if owner and (owner[1] if kind == "constructor" else owner[0]):
                selected_rows[kind] += 1
    if sum(rows.values()) != expected_members:
        raise ValueError("Incomplete reflection rows")
    return dict(owners=len(owners), decisions={key: counts[key] for key in flags},
                memberRows=dict(rows), rowsUnderSelectedOnlyOwners=dict(selected_rows))


def check_type_tables(generated):
    """Cross-check the logical catalog against declarations and actual initializers."""
    counts = Counter()
    symbols = set()
    with (generated / "closure" / "type-layout.tsv").open(encoding="utf-8-sig", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t", quoting=csv.QUOTE_NONE):
            table = row["table"].encode("ascii")
            symbol = row["symbol"]
            if (not re.fullmatch(rb"dn2cpp_type_rows_[0-9]+", table) or int(row["row"]) != counts[table]
                    or counts[table] >= 512 or not symbol.startswith("ti_") or symbol in symbols):
                raise ValueError("Invalid type table position or duplicate logical symbol")
            symbols.add(symbol)
            counts[table] += 1
    if not symbols:
        raise ValueError("No type table entries")

    decl = re.compile(rb"extern const Dn2CppTypeInfo (dn2cpp_type_rows_\d+)\[(\d+)\];")
    definition = re.compile(rb"const Dn2CppTypeInfo (dn2cpp_type_rows_\d+)\[(\d+)\] = \{")
    declared, defined, units = set(), set(), set()
    with (generated / "generated.h").open("rb") as header:
        for line in header:
            if not line.startswith(b"extern const Dn2CppTypeInfo dn2cpp_type_rows_"):
                continue
            match = decl.fullmatch(line.rstrip())
            if not match or match[1] in declared or counts.get(match[1]) != int(match[2]):
                raise ValueError("Invalid type table declaration")
            declared.add(match[1])
    for path in generated.glob("generated_m*.cpp"):
        with path.open("rb") as stream:
            for line in stream:
                if not line.startswith(b"const Dn2CppTypeInfo dn2cpp_type_rows_"):
                    continue
                match = definition.fullmatch(line.rstrip())
                if not match or match[1] in defined or counts.get(match[1]) != int(match[2]):
                    raise ValueError("Invalid type table definition")
                name = match[1]
                defined.add(name)
                units.add(path.name)
                for index in range(counts[name]):
                    initializer = stream.readline().strip()
                    # C++ implicitly zero-fills a short array. Count initializers
                    # and also require each embedded Type to point to its own row.
                    expected = b"Dn2CppTypeObjectSlot::baked(&%s[%d])" % (name, index)
                    if (not initializer.startswith(b"{ ") or not initializer.endswith(b" },")
                            or initializer.count(expected) != 1):
                        raise ValueError(f"Missing or mismatched type table row in {path.name} at index {index}")
                if stream.readline().strip() != b"};":
                    raise ValueError("Extra type table row or missing terminator")
    if set(counts) != declared or declared != defined:
        raise ValueError("Incomplete type table coverage")
    return dict(rows=len(symbols), tables=len(counts), units=len(units),
                smallestTable=min(counts.values()), largestTable=max(counts.values()))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="Directory containing windaot.json")
    parser.add_argument("--build", type=Path, help="Ninja build directory")
    parser.add_argument("--report", type=Path, help="Optional --check report for the same assemblies")
    parser.add_argument("--verify-type-tables", action="store_true",
                        help="Check a split --closure export containing type-layout.tsv")
    args = parser.parse_args()
    manifest = json.loads((args.project / "windaot.json").read_bytes())
    digest = input_id(manifest["assemblies"])
    groups = measure_sources(args.project, manifest)
    result = dict(tool=manifest["version"], framework=manifest.get("framework"),
                  platform=manifest["platform"], target=manifest["target"],
                  ilDiet=manifest["ilDiet"], reflectionTrimLevel=manifest["reflectionTrimLevel"],
                  entrySha256=assembly_id(manifest["assemblies"][0]), cppUnitKiB=manifest.get("cppUnitKiB"),
                  inputs=digest, sourceBytes=sum(v["bytes"] for v in groups.values()), sources=groups)
    if args.build:
        result["compile"], result["compiledUnits"] = measure_ninja(args.project, args.build)
        result["allUnitsInLog"] = result["compiledUnits"] == manifest["translationUnits"]
    if args.report:
        result["inspection"] = measure_bodies(args.report, manifest)
    if args.verify_type_tables:
        result["typeTables"] = check_type_tables(args.project / "generated")
    sharing = args.project / "generated" / "closure" / "sharing.tsv"
    if sharing.is_file():
        closure = json.loads(sharing.with_name("summary.json").read_bytes())
        result["sharing"] = measure_sharing(sharing, closure["dependencies"]["sharedBodies"])
    if sharing.with_name("reflection-roots.tsv").is_file():
        closure = json.loads(sharing.with_name("summary.json").read_bytes())
        result["reflection"] = measure_reflection(sharing.parent, closure["members"])
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    try:
        main()
    except (OSError, KeyError, ValueError) as error:
        raise SystemExit(f"Cannot measure generated output: {error}") from error
