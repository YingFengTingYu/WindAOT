"""Read architecture-specific ExportCatalog reports without consulting the host."""
from dataclasses import dataclass, field
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from verify_exports import digest, resolve, require


def dll(name):
    value = name.lower()
    return value if value.endswith(".dll") else value + ".dll"


@dataclass
class Catalog:
    arch: str
    modules: dict
    exports: dict
    aliases: dict = field(default_factory=dict)
    loader: dict = field(default_factory=dict)
    forward_hosts: dict = field(default_factory=dict)

    @classmethod
    def read(cls, path, arch, required=()):
        lines = iter(path.read_text(encoding="ascii").splitlines())
        require(next(lines, "") == "catalog\t1\t" + arch, f"Wrong catalog or architecture: {path}")
        modules, exports = {}, {}
        table = None
        for line in lines:
            if line.startswith("end\t"):
                require(len(modules) > 0 and line == f"end\t{len(modules)}" and next(lines, None) is None,
                        "Invalid catalog length")
                break
            if line.startswith("module\t"):
                _, module, state, detail, size = line.split("\t")
                require(module not in modules and re.fullmatch(r"[\w.-]+\.dll", module, re.ASCII)
                        and module == module.lower(), f"Duplicate or invalid module: {module}")
                require(state in ("ok", "absent", "unverified") and int(size) >= 0, f"Unknown state: {line}")
                modules[module] = dict(state=state, detail=detail, size=int(size))
                table = None
                if state == "ok":
                    require(int(size) > 0 and re.fullmatch(r"[0-9a-fA-F]{8}", detail), f"Bad PE details: {line}")
                    table = exports[module] = {}
                continue
            require(table is not None, "Export row without module")
            ordinal, name, target = line.split("\t")
            require(ordinal.isdigit() and int(ordinal) <= 65535, f"Invalid ordinal: {ordinal}")
            require(not target or re.fullmatch(r"[^.]+\..+", target), f"Bad forwarder: {target}")
            for key in ["#" + ordinal] + ([name] if name else []):
                require(key not in table or table[key] == (target or None), f"Conflicting alias: {key}")
                table[key] = target or None
        else:
            raise ValueError(f"Truncated catalog: {path}")
        missing = set(required) - modules.keys()
        require(not missing, f"Missing input DLL results: {sorted(missing)}")
        return cls(arch, modules, exports)

    def lookup(self, module, entry):
        status, chain = resolve(dll(module), entry, self.exports.get, self.aliases, self.forward_hosts)
        if status == "no-reference":
            last = chain[-1].split("!", 1)[0]
            record = self.modules.get(last, {})
            if record.get("state") == "absent":
                # A logical API-set contract may have no file. Only the target
                # loader can confirm a mapping in that case.
                status = "contract" if last.startswith(("api-", "ext-")) else "no-file"
            elif record.get("state") == "unverified":
                status = "unverified"
        return status, chain

    def read_contracts(self, path):
        lines = iter(path.read_text(encoding="ascii").splitlines())
        require(next(lines, "") == "contracts\t1\t" + self.arch, f"Wrong contract architecture: {path}")
        aliases, results = {}, {}
        for line in lines:
            if line.startswith("end\t"):
                require(results and line == f"end\t{len(results)}" and next(lines, None) is None,
                        "Invalid contract count")
                break
            contract, host, error = line.lower().split("\t")
            require(re.fullmatch(r"(api|ext)-ms-win-[a-z0-9-]+\.dll", contract)
                    and contract not in results, f"Invalid contract: {contract}")
            require(error.isdigit() and (host == "-") == (int(error) != 0), "Inconsistent loader result")
            results[contract] = (host, int(error))
            if host != "-":
                require(re.fullmatch(r"[\w.-]+\.dll", host, re.ASCII), f"Bad host name: {host}")
                if host != contract:
                    aliases[contract] = host
        else:
            raise ValueError("Truncated loader results")
        self.aliases = aliases
        self.loader = results

    def read_forwarders(self, path):
        lines = iter(path.read_text(encoding="ascii").splitlines())
        require(next(lines, "") == "forwarders\t1\t" + self.arch, f"Wrong forwarder architecture: {path}")
        seen, hosts = set(), {}
        for line in lines:
            if line.startswith("end\t"):
                require(seen and line == f"end\t{len(seen)}" and next(lines, None) is None,
                        "Invalid forwarder count")
                break
            key, host, error = line.split("\t")
            module, entry = key.split("!")
            forward = self.exports.get(module, {}).get(entry)
            require(module == "kernel32.dll" and key not in seen and forward and
                    forward.lower().startswith(("api-ms-win-", "ext-ms-win-")) and
                    forward.partition(".")[2] == entry, f"Unexpected forwarder: {key}")
            require(error.isdigit() and (host == "-") == (int(error) != 0), "Inconsistent forwarder result")
            seen.add(key)
            if host == "-":
                continue
            host = host.lower()
            require(re.fullmatch(r"[\w.-]+\.dll", host, re.ASCII) and
                    self.exports.get(host, {}).get(entry, False) is None,
                    f"No matching terminal export: {host}!{entry}")
            hosts[key] = host
        else:
            raise ValueError("Truncated forwarder results")
        self.forward_hosts = hosts

    def winhttp_mapping(self, path):
        """Attach the independent XP x64 mapping only to an absent System32 file."""
        name = "winhttp.dll"
        require(self.modules.get(name, {}).get("state") == "absent", "Unexpected WinHTTP replacement")
        mapped = Catalog.read(path, self.arch, [name])
        require(mapped.exports.get(name), "No mapped WinHTTP table")
        self.modules[name] = dict(mapped.modules[name], source="loader-selected")
        self.exports[name] = mapped.exports[name]


if __name__ == "__main__":
    import argparse
    from collections import Counter
    from verify_exports import exported
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("catalog", type=Path)
    parser.add_argument("--arch", choices=("x86", "x64"), required=True)
    parser.add_argument("--modules", type=Path, default=Path(__file__).with_name("modules.txt"))
    parser.add_argument("--compare", type=Path, help="Optional directory of the same binaries for a cross-check")
    parser.add_argument("--contracts", type=Path, help="Optional ContractHosts output on the same guest")
    parser.add_argument("--forwarders", type=Path, help="Optional SystemLookups output from the same guest")
    parser.add_argument("--queries", type=Path, help="Write named Kernel32 API-set forwarders for SystemLookups")
    parser.add_argument("--winhttp", type=Path, help="Optional WinHTTP mapping on the same guest")
    args = parser.parse_args()
    profile = Catalog.read(args.catalog, args.arch, args.modules.read_text(encoding="ascii").splitlines())
    counts = Counter(e["state"] for e in profile.modules.values())
    print(args.arch, dict(counts), sum(len(v) for v in profile.exports.values()), "names and ordinals")
    if args.contracts:
        profile.read_contracts(args.contracts)
        print(len(profile.aliases), "mappings,", len(profile.loader), "queries")
        print("Uncollected hosts:", sorted(set(profile.aliases.values()) - profile.exports.keys()))
    if args.winhttp:
        profile.winhttp_mapping(args.winhttp)
        print("Loader-selected WinHTTP:", len(profile.exports["winhttp.dll"]), "names and ordinals")
    if args.queries:
        keys = sorted("kernel32.dll!" + name for name, target in profile.exports["kernel32.dll"].items()
                      if target and not name.startswith("#") and target.partition(".")[2] == name
                      and target.lower().startswith(("api-ms-win-", "ext-ms-win-")))
        args.queries.write_text("".join(key + "\n" for key in keys), encoding="ascii")
        print(len(keys), "named forwarder queries")
    if args.forwarders:
        profile.read_forwarders(args.forwarders)
        print(len(profile.forward_hosts), "verified guest forwarder owners")
    if args.compare:
        for name, entries in profile.exports.items():
            path = args.compare / name
            require(path.is_file() and path.stat().st_size == profile.modules[name]["size"], f"Wrong file: {path}")
            require(entries == exported(path, args.arch), f"Export reader disagreement: {name}")
        print(f"{len(profile.exports)} tables independently checked")
