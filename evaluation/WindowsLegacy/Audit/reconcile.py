"""Reconcile desktop framework, source, archive and image evidence with guest exports."""
import argparse
from collections import Counter, defaultdict
import csv
from dataclasses import dataclass, replace
from functools import lru_cache
from itertools import chain
import json
from pathlib import Path
import re
import struct

from catalog import Catalog, digest, dll, require
from verify_exports import exported, imported
from coff import tsv


HERE = Path(__file__).resolve().parent
ARCHES = {"x86", "x64"}
INTERNAL = {"QCall", "System.Globalization.Native", "System.IO.Compression.Native",
            "dn2cpp_http", "dn2cpp_security", "hostpolicy"}
AUTO = {"kernel32.dll", "ntdll.dll", "ole32.dll", "BCrypt.dll", "ws2_32.dll", "advapi32.dll",
        "iphlpapi.dll", "secur32.dll"}
CATEGORIES = {"guarded", "unsupported", "required", "unverified"}
UNKNOWN = {"no-reference", "unverified", "cycle", "contract", "unknown-name", "not-system"}
BCRYPT_ADAPTER = "runtime/core/platform/windows/dn2cpp_desktop_crypto.cpp"
# Only reviewed literal export lookups. A nearby string on its own cannot
# establish which module supplied the handle.
NAMED = {
    ("System.Private.CoreLib", "GetGetTempPathWFunc"): ("kernel32.dll", {"GetTempPathW", "GetTempPath2W"}),
    ("System.Private.CoreLib", "GetGetSystemTimeAsFileTimeFnPtr"):
        ("kernel32.dll", {"GetSystemTimeAsFileTime", "GetSystemTimePreciseAsFileTime"}),
    ("System.Private.CoreLib", "get_OSArchitecture"): ("kernel32.dll", {"IsWow64Process2"}),
    ("System.Net.NameResolution", "<get_SupportsGetAddrInfoAsync>g__Initialize|2_0"):
        ("ws2_32.dll", {"GetAddrInfoExCancel"}),
    ("System.Net.Quic", ".cctor"): ("msquic.dll", {"MsQuicOpenVersion", "MsQuicClose"}),
    ("System.Net.HttpListener", ".cctor"): ("websocket.dll", set()),
    ("System.IO.Pipes", "HandleGetImpersonationUserNameError"): ("sspicli.dll", set()),
}


def rows(path, fields):
    with path.open(encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f, delimiter="\t")
        require(reader.fieldnames and set(fields.split()) <= set(reader.fieldnames) and
                len(set(reader.fieldnames)) == len(reader.fieldnames), f"Missing or repeated columns in {path}")
        for row in reader:
            require(None not in row and None not in row.values(), f"Truncated row in {path}:{reader.line_num}")
            yield row


@lru_cache(maxsize=64)
def version(value):
    require(re.fullmatch(r"\d+\.\d+", value), f"Invalid Windows version: {value}")
    return tuple(map(int, value.split(".")))


def names(entry, spelling):
    require(spelling in ("0", "1", "2"), f"Unknown spelling: {spelling}")
    if not entry or entry.startswith(("#", "@")) or spelling == "0":
        return [entry]
    return [entry + "W", entry] if spelling == "1" else [entry, entry + "A"]


def managed_spelling(row):
    flags = row["flags"]
    if row["kind"] == "LibraryImport" or flags & 1:
        return "0"
    return "1" if flags & 4 else "2"


def binding(row, assembly):
    module, entry = row["library"], row["entry"]
    if module in INTERNAL:
        return "runtime-or-component"
    if row["kind"] == "LibraryImport":
        return "declaration"
    if module == "BCrypt.dll" and assembly == "System.Security.Cryptography" and entry in {
            "BCryptHash", "BCryptEncapsulate", "BCryptDecapsulate"}:
        return "lazy"
    if module == "kernel32.dll" and assembly == "System.Private.CoreLib" and entry in {
            "LCIDToLocaleName", "GetLocaleInfoEx", "ResolveLocaleName", "GetCalendarInfoEx",
            "EnumCalendarInfoExEx", "EnumTimeFormatsEx"}:
        return "calendar-probe-or-adapter"
    if module == "ucrtbase.dll" and entry in {
            "malloc", "calloc", "realloc", "free", "_aligned_malloc", "_aligned_realloc", "_aligned_free"}:
        return "linked-crt"
    if module == "api-ms-win-core-synch-l1-2-0.dll" and entry in {"WaitOnAddress", "WakeByAddressSingle"}:
        return "direct-or-adapter"
    return "direct-or-adapter" if module in AUTO else "lazy"


def load_result(catalog, module):
    chain = []
    while True:
        if module in chain:
            return "cycle", [*chain, module]
        chain.append(module)
        if module not in catalog.aliases:
            break
        module = catalog.aliases[module]
    state = catalog.modules.get(module, {}).get("state")
    if state == "ok":
        return "present", chain
    if state == "absent":
        return ("contract" if module.startswith(("api-", "ext-")) else "no-file"), chain
    return ("unverified" if state else "no-reference"), chain


def resolve(catalog, module, entry, spelling="0", stdcall=""):
    if not module or not entry:
        return "unknown-name", ""
    if module in INTERNAL:
        return "not-system", ""
    module = dll(module)
    attempts = []
    candidates = names(entry, spelling)
    if stdcall and stdcall != "?":
        require(catalog.arch == "x86" and stdcall.isdecimal(), "Invalid x86 stack size")
        candidates = [v for name in candidates for v in (name, f"_{name}@{stdcall}")]
    for candidate in candidates:
        if candidate == "@load":
            status, chain = load_result(catalog, module)
        else:
            status, chain = catalog.lookup(module, candidate)
        if status == "contract":
            host, error = catalog.loader.get(chain[-1].split("!")[0], ("", 0))
            if host == "-" and error:
                # The loader's inability to load this particular contract
                # is distinct from an uncollected API set or export table.
                status = "no-contract" if error == 126 else "contract"
                chain.append(f"loader error {error}")
        attempts.append((status, " -> ".join(chain)))
        if status == "present":
            break
    if status != "present":
        status = next((s for s, _ in attempts if s in UNKNOWN), status)
        if status == "missing" and stdcall == "?":
            host = catalog.aliases.get(module, module)
            available = catalog.exports.get(host, {})
            symbols = {"_" + name for name in candidates}
            if any(prefix in symbols and size.isdecimal() for prefix, _, size in
                   (name.rpartition("@") for name in available if name.startswith("_"))):
                attempts.append(("unverified", "unknown x86 stack size"))
                status = "unverified"
    return status, " | ".join(f"{s}: {chain}" for s, chain in attempts)


@dataclass
class Observation:
    arch: str
    group: str
    kind: str
    module: str
    entry: str
    owner: str
    site: str
    binding: str
    spelling: str = "0"
    sha256: str = ""
    detail: str = ""
    minimum: str = "0.0"
    review: str = ""
    stdcall: str = ""


def verdict(item, status, policy):
    # A source guard cannot rescue a missing direct entry in a linked image.
    if status in UNKNOWN:
        return "unverified"
    if status == "present":
        return "direct"
    if item.kind == "pe-direct":
        return "required"
    if item.kind == "pe-delay":
        return "unverified"
    if policy:
        return policy[0]
    return "unverified"


def json_text(data):
    return json.dumps(data, ensure_ascii=False, sort_keys=True, separators=(",", ":"))


def assemblies(source):
    with source.open(encoding="utf-8") as stream:
        for line in stream:
            yield json.loads(line)


def managed_items(source, arches):
    seen = set()
    for image in assemblies(source):
        assembly, sha = image["assembly"], image["sha256"]
        for arch in sorted(arches):
            if "win-" + arch not in image["targets"] and "adapter" not in image["targets"]:
                continue
            require((arch, assembly) not in seen, f"Duplicate assembly {assembly} for {arch}")
            seen.add((arch, assembly))
            for row in image["imports"]:
                require(row["kind"] in {"ImplMap", "LibraryImport"}, "Unexpected import record")
                yield Observation(arch, "managed", row["kind"], row["library"], row["entry"], assembly,
                                  row["token"] + " " + row["method"], binding(row, assembly),
                                  managed_spelling(row), sha, json_text(row), review="managed")
            for row in image["lookups"]:
                target = row["target"].split("::")[-1]
                caller = row["method"].split("::")[-1]
                module, entry = "", row["literal"] or ""
                provider = NAMED.get((assembly, caller))
                if provider and target in {"TryGetExport", "GetExport"} and entry in provider[1]:
                    module = provider[0]
                elif target in {"LoadLibraryEx", "TryLoad"}:
                    # A unique plausible DLL literal is a candidate. The IL
                    # context in the row is needed to confirm the data flow.
                    candidates = {v for v in row["nearbyLiterals"] if v.lower().endswith(".dll") and len(v) > 4}
                    if len(candidates) == 1:
                        module, entry = candidates.pop(), "@load"
                yield Observation(arch, "managed", "calli" if target == "calli" else "managed-lookup",
                                  module, entry, assembly, f"{row['token']}+{row['offset']} {row['method']}",
                                  target, sha256=sha, detail=json_text(row),
                                  review="managed" if provider and module == provider[0] else "")
    require(arches == {k[0] for k in seen}, "No matching managed inventory for an architecture")


def native_items(path, arch):
    fields = "kind module entry file line conditions expression resolver evidence sha256"
    for row in rows(path, fields):
        kind = row["kind"]
        entry = "@load" if kind == "load" else row["entry"]
        review = kind in {"lookup", "load"} and row["evidence"] not in {"unverified", "handle-candidate"}
        if kind == "load" and row["evidence"] == "dispatch-name":
            review = False
        # Keep reviews of direct source branches distinct from reviews of
        # runtime probes. A single file can have both for the same export.
        direct = kind in {"call", "reference"} and row["evidence"].startswith(("sdk", "coff"))
        yield Observation(arch, "native", "source-" + kind, row["module"], entry, row["file"],
                          row["line"], row["evidence"], sha256=row["sha256"], detail=json_text(row),
                          review="native" if review else "source" if direct else "")


def call_items(path, group):
    fields = "arch module entry assembly hasPath flags spelling cases"
    for row in rows(path, fields):
        require(row["arch"] == group["arch"], f"Wrong emitted architecture in {path}")
        site = row["cases"] + (" " + row["file"] + ":" + row["line"] if "file" in row else "")
        resolver = row.get("resolver", "dn2cpp_pinvoke_resolve")
        stdcall = row.get("stdcall", "?" if row["arch"] == "x86" else "")
        require(not stdcall or row["arch"] == "x86", f"Unexpected x86 call in {path}")
        yield Observation(row["arch"], group["name"], "emitted", row["module"], row["entry"],
                          row["assembly"], site, resolver, row["spelling"],
                          row.get("sha256", ""), json_text(row), group["minimum"],
                          review="emitted" if resolver == "dn2cpp_pinvoke_resolve" else "", stdcall=stdcall)


def archive_items(folder, group):
    def tables(label, fields):
        return rows(folder / (label + ".tsv"), fields)

    archives = {}
    expected = Counter()
    for row in tables("archives", "arch archive sha256 objects imports unverified"):
        require(row["arch"] == group["arch"], f"Wrong archive architecture in {folder}")
        require(row["archive"] not in archives, "Duplicate archive")
        archives[row["archive"]] = row["sha256"]
        for field in ("objects", "imports", "unverified"):
            expected[row["archive"], field] += int(row[field])
    require(archives, "Empty archive input")
    members = set()

    def record(row, kind, module="", entry=""):
        key = (row["archive"], row["index"], row["member"])
        require(key in members, f"Unknown archive member {key}")
        return Observation(group["arch"], group["name"], "coff-" + kind, module, entry, row["archive"],
                           row["index"] + " " + row["member"], "candidate", sha256=archives[row["archive"]],
                           detail=json_text(row), minimum=group.get("minimum", "0.0"))

    actual = Counter()
    for row in tables("objects", "archive index member state detail"):
        key = (row["archive"], row["index"], row["member"])
        require(key not in members and row["archive"] in archives, f"Invalid member {key}")
        members.add(key)
        state = row["state"]
        actual[row["archive"], state + "s" if state in {"object", "import"} else "unverified"] += 1
        if row["state"] not in {"object", "import"}:
            yield record(row, "unknown-member")
    require(actual == expected, f"Incomplete archive members in {folder}")
    for row in tables("candidates", "archive index member kind symbol module entry"):
        yield record(row, row["kind"], row["module"], row["entry"])
    for row in tables("strings", "archive index member kind literal providers"):
        for provider in row["providers"].split(","):
            # Strings in resolver-bearing objects can be data, including
            # unrelated diagnostics and environment variable names.
            module, entry = provider, row["literal"]
            if not provider and re.fullmatch(r"[\w.-]+\.dll", entry, re.I):
                module, entry = entry, "@load"
            yield record(row, row["kind"] + "-string", module, entry)
    for row in tables("directives", "archive index member directive"):
        delay = re.match(r'[-/]delayload:"?([\w.-]+\.dll)"?$', row["directive"], re.I)
        yield record(row, "delay" if delay else "directive", delay[1] if delay else "", "@load" if delay else "")


def read_profiles(spec, base):
    profiles = {}
    for group in spec:
        arch, key = group["arch"], group["name"]
        require(key and key not in profiles and arch in ARCHES, f"Duplicate profile or wrong arch: {key}")
        version(group["version"])
        cat = Catalog.read(base / group["catalog"], arch)
        if "contracts" in group:
            cat.read_contracts(base / group["contracts"])
        if "forwarders" in group:
            cat.read_forwarders(base / group["forwarders"])
        if "winhttp" in group:
            require(arch == "x64" and group["version"] == "5.2", "Expected XP x64 for mapped WinHTTP")
            cat.winhttp_mapping(base / group["winhttp"])
        if "receipt" in group:
            receipt = (base / group["receipt"]).read_text(encoding="ascii").splitlines()
            require(receipt and receipt[0] == group["system"] and receipt[0].startswith("version=" + group["version"] + ".")
                    and "version-api=RtlGetVersion" in receipt and "image=ExportCatalog.exe" in receipt and
                    (arch != "x64" or receipt[0].endswith(" arch=9")) and
                    [s.split()[:2] for s in receipt if s.startswith("gc=")] ==
                    [["gc=0", "exit=0"], ["gc=1", "exit=0"]], f"Wrong guest receipt: {key}")
        profiles[key] = (version(group["version"]), cat)
    require(profiles, "No guest references")
    return profiles


def policies():
    result = {}
    for family, owner in [("managed", "assembly"), ("native", "file"), ("source", "file")]:
        for row in rows(HERE / (family + "-policy.tsv"), f"module entry {owner} category evidence"):
            entries = row["entry"].split(" ") if family == "source" else [row["entry"]]
            for entry in entries:
                key = family, row["module"], entry, row[owner]
                require(entry and key not in result and row["category"] in CATEGORIES and row["evidence"].strip()
                        and row["module"] == dll(row["module"]), f"Invalid review: {key}")
                result[key] = row["category"], row["evidence"]
    return result


def review_key(item, entry):
    return ("managed" if item.review == "emitted" else item.review, dll(item.module), entry, item.owner)


def reviewed(item, rules, approved, imports, helpers=()):
    if (item.kind == "emitted" and item.binding == "dn2cpp_win_require_bcrypt"
            and not item.owner and item.module == "bcrypt.dll" and (item.arch, BCRYPT_ADAPTER) in helpers):
        # These generated thunks report an unavailable provider before
        # invoking it. The same entry can have a separate BCL fallback.
        return "unsupported", "dn2cpp_win_require_bcrypt throws PlatformNotSupportedException if the export is absent."
    if not item.review or not item.module or not item.entry:
        return None
    if item.review == "emitted":
        # Generated lines do not carry a token. Do not apply framework
        # policies to arbitrary user DLL imports with the same entry point.
        data = json.loads(item.detail)
        key = (item.arch, item.owner, item.module, item.entry, item.spelling,
               data["hasPath"], data["flags"])
        if key not in imports:
            return None
    elif (item.review, item.owner, item.sha256) not in approved:
        return None
    matches = {rules[review_key(item, name)] for name in names(item.entry, item.spelling)
               if review_key(item, name) in rules}
    if len(matches) == 1:
        return matches.pop()
    return None


def image_items(group, base):
    arch, minimum = group["arch"], group["minimum"]
    settings = [group, *group.get("companions", [])]
    local = {}
    items = []
    for part in settings:
        path = base / part["path"]
        sha = digest(path)
        require(sha == part["sha256"].lower(), f"Image hash mismatch: {path}")
        if path.suffix.lower() == ".dll":
            name = path.name.lower()
            require(name not in local, f"Duplicate companion: {name}")
            local[name] = exported(path, arch)
        with path.open("rb") as stream:
            stream.seek(0x3c)
            nt, = struct.unpack("<I", stream.read(4))
            stream.seek(nt + 24 + 40)
            major, minor, _, _, sub_major, sub_minor = struct.unpack("<6H", stream.read(12))
        require(max((major, minor), (sub_major, sub_minor)) <= version(minimum),
                f"Image exceeds declared Windows baseline {minimum}: {path}")
        for kind, module, entry in imported(path, arch):
            items.append(Observation(arch, group["name"], "pe-" + kind, module, entry, path.name,
                                     part["path"], "loader" if kind == "direct" else "delay", sha256=sha,
                                     minimum=minimum, detail=f"OS {major}.{minor} subsystem {sub_major}.{sub_minor}"))
    require(items, f"No imports for image group {group['name']}")
    return items, local


def with_local(catalog, local):
    if not local:
        return catalog
    for name in local:
        require(name not in catalog.modules and not name.startswith(("api-", "ext-")),
                f"Refusing companion that masks an OS reference: {name}")
    return Catalog(catalog.arch, catalog.modules | {k: {"state": "ok"} for k in local},
                   catalog.exports | local, catalog.aliases, catalog.loader, catalog.forward_hosts)


def call_batches(items, files):
    """Limit private exports to the image and case which actually ship that DLL."""
    ordinary, paired = [], defaultdict(list)
    for item in items:
        cases = json.loads(item.detail)["cases"].split(",")
        keys = [(item.group + "/" + case, item.arch, item.minimum) for case in cases]
        if item.module and any(dll(item.module) in files.get(key, {}) for key in keys):
            for key, case in zip(keys, cases):
                paired[key].append(replace(item, site=case + item.site[len(",".join(cases)):]))
        else:
            ordinary.append(item)
    yield ordinary, {}
    for key, subset in paired.items():
        yield subset, files.get(key, {})


def suite_groups(spec, base, record):
    """Expand the images and optional resolver index of a completed run.py build."""
    for suite in spec.get("suites", []):
        path = record(base / suite["results"])
        run = json.loads(path.read_bytes())
        name = suite["name"]
        common = dict(arch=run["arch"], minimum=run["minimum"])
        require(run["cases"] and set(run["selected"]) == run["cases"].keys(), f"Incomplete suite {name}")
        for case, row in run["cases"].items():
            require(row.get("image") and row.get("compile") == "pass" and row.get("link") == "pass",
                    f"Missing linked image for {name}/{case}")

            def part(filename, details):
                require(Path(filename).name == filename, f"Invalid suite image name: {filename}")
                return dict(path=(path.parent / "images" / filename).relative_to(base).as_posix(),
                            sha256=details["sha256"])

            companions = [part(k, v) for k, v in row.get("companion", {}).items()]
            yield "image", dict(name=name + "/" + case, **common, **part(row["image"], row), companions=companions)
        if "calls" in suite:
            yield "calls", dict(name=name, path=suite["calls"], **common)


def write_managed_matrix(path, profiles, decisions):
    # A LibraryImport declaration, a generated method and an overload can
    # share a spelling without sharing the same binding or result.
    cells = defaultdict(lambda: defaultdict(set))
    ids = defaultdict(set)
    for item, number, profile, category in decisions:
        if not item.module or not item.entry or item.module in INTERNAL:
            continue
        key = item.owner, dll(item.module), item.entry
        cells[key][profile].add(category)
        ids[key].add(number)
    with path.open("w", encoding="utf-8", newline="") as output:
        writer = csv.writer(output, delimiter="\t", lineterminator="\n")
        writer.writerow(["assembly", "module", "entry", *("profile:" + p for p in profiles), "ids"])
        for key, values in sorted(cells.items()):
            statuses = [",".join(sorted(values.get(p, ()))) for p in profiles]
            writer.writerow([*key, *statuses, ",".join(map(str, sorted(ids[key])))])


def audit(manifest, out):
    base = manifest.resolve().parent
    spec = json.loads(manifest.read_bytes())
    require(spec.get("schema") == 1, "Unexpected input schema")
    profiles = read_profiles(spec["profiles"], base)
    arches = {cat.arch for _, cat in profiles.values()}
    rules = policies()
    approved = {(r["kind"], r["owner"], r["sha256"]) for r in rows(HERE / "reviewed.tsv", "kind owner sha256")}
    out.mkdir(exist_ok=True, parents=True)
    require(not any((out / f).exists() for f in ("inventory.tsv", "resolutions.tsv", "summary.tsv", "managed-matrix.tsv")),
            "Select a fresh output directory")
    observations = []
    managed_decisions = []
    matched_imports = set()
    helpers = set()
    checksums = {}
    counts, totals, problems, gaps, uncovered, pending = Counter(), Counter(), [], set(), set(), set()
    observed = set()
    cache = {}

    def record(file):
        key = file.resolve()
        if key not in checksums:
            checksums[key] = digest(file)
        return file

    def batches():
        record(manifest)
        for name in ("managed-policy.tsv", "native-policy.tsv", "source-policy.tsv", "reviewed.tsv"):
            record(HERE / name)
        for profile in spec["profiles"]:
            for field in ("catalog", "contracts", "forwarders", "winhttp", "receipt"):
                if field in profile:
                    record(base / profile[field])
        if "managed" in spec:
            yield managed_items(record(base / spec["managed"]), arches), {}
        for arch, path in spec.get("native", {}).items():
            require(arch in arches, f"No catalog for {arch}")
            yield native_items(record(base / path), arch), {}
        for group in spec.get("archives", []):
            directory = base / group["directory"]
            for name in ("archives", "candidates", "objects", "directives", "strings"):
                record(directory / (name + ".tsv"))
            yield archive_items(directory, group), {}
        files, suites = {}, defaultdict(list)
        for key, value in suite_groups(spec, base, record):
            suites[key].append(value)
        for group in chain(spec.get("images", []), suites["image"]):
            key = group["name"], group["arch"], group["minimum"]
            require(key not in files, f"Duplicate image group {key}")
            for path in [group, *group.get("companions", [])]:
                record(base / path["path"])
            items, files[key] = image_items(group, base)
            yield items, files[key]
        for group in chain(spec.get("calls", []), suites["calls"]):
            yield from call_batches(call_items(record(base / group["path"]), group), files)

    def results():
        for items, local in batches():
            refs = {key: (ver, with_local(c, local)) for key, (ver, c) in profiles.items()}
            for item in items:
                require(item.arch in arches, f"No matching reference for {item.arch}")
                if item.kind == "ImplMap" and ("managed", item.owner, item.sha256) in approved:
                    path = json.loads(item.detail)["searchPath"]
                    matched_imports.add((item.arch, item.owner, item.module, item.entry, item.spelling,
                                         str(int(path is not None)), str(path or 0)))
                if item.review == "native" and ("native", item.owner, item.sha256) in approved:
                    helpers.add((item.arch, item.owner))
                review = reviewed(item, rules, approved, matched_imports, helpers)
                if item.review in {"native", "managed", "source"} and any(
                        review_key(item, n) in rules for n in names(item.entry, item.spelling)):
                    observed.add((item.review, item.owner, item.sha256))
                number = len(observations) + 1
                observations.append((number, *vars(item).values(), *(review or ("", ""))))
                matched = False
                for key, (ver, cat) in refs.items():
                    if item.arch != cat.arch or ver < version(item.minimum):
                        continue
                    matched = True
                    request = (key, item.module, item.entry, item.spelling, item.stdcall)
                    if local or request not in cache:
                        value = resolve(cat, item.module, item.entry, item.spelling, item.stdcall)
                        if not local:
                            cache[request] = value
                    else:
                        value = cache[request]
                    status, chain = value
                    category = verdict(item, status, review)
                    if item.kind in {"ImplMap", "LibraryImport", "managed-lookup"}:
                        managed_decisions.append((item, number, key, category))
                    counts[key, item.kind, status, category] += 1
                    totals[key, item.group, item.kind, status, category] += 1
                    if item.kind == "pe-direct" and status != "present":
                        problems.append((number, key, item.site, item.module, item.entry, status, chain))
                    if status not in ("present", "not-system") and item.module and item.entry:
                        if item.review in {"managed", "native", "source"} and not review:
                            pending.add((key, item.kind, item.module, item.entry, item.owner, status))
                        gaps.add((key, item.group, item.kind, item.module, item.entry, item.owner, item.binding, status, category,
                                  review[1] if review else ""))
                    yield number, key, item.kind, item.module, item.entry, status, category, chain
                if not matched:
                    uncovered.add((item.arch, item.group, item.minimum))
        require(observations, "No evidence supplied")

    tsv(out / "resolutions.tsv", "id profile kind module entry status category chain", results())
    write_managed_matrix(out / "managed-matrix.tsv", profiles, managed_decisions)
    tsv(out / "inventory.tsv", "id " + " ".join(Observation.__annotations__) + " policy rationale", observations)
    tsv(out / "summary.tsv", "profile kind status category count", ((*key, n) for key, n in sorted(counts.items())))
    tsv(out / "groups.tsv", "profile group kind status category count",
        ((*key, n) for key, n in sorted(totals.items())))
    tsv(out / "gaps.tsv", "profile group kind module entry owner binding status category rationale", sorted(gaps))
    tsv(out / "pending.tsv", "profile kind module entry owner status", sorted(pending))
    tsv(out / "blockers.tsv", "id profile image module entry status chain", problems)
    tsv(out / "uncovered.tsv", "arch group minimum", sorted(uncovered))
    tsv(out / "observed.tsv", "kind owner sha256", sorted(observed))
    tsv(out / "unreviewed.tsv", "kind owner sha256", sorted(observed - approved))
    tsv(out / "inputs.tsv", "sha256 path", ((val, path.as_posix()) for path, val in sorted(checksums.items())))
    print(f"{len(observations)} observations, {sum(counts.values())} comparisons, "
          f"{len(profiles)} profiles, {len(problems)} unresolved direct imports, "
          f"{len(uncovered)} uncovered groups, {len(observed - approved)} changed review inputs, "
          f"{len(pending)} untriaged named gaps")
    return int(bool(problems or uncovered or observed - approved or pending))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    raise SystemExit(audit(args.manifest, args.out))
