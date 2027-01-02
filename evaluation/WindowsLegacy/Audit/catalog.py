"""Read architecture-specific ExportCatalog reports without consulting the host."""
from dataclasses import dataclass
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
        status, chain = resolve(dll(module), entry, self.exports.get)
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


if __name__ == "__main__":
    import argparse
    from collections import Counter
    from verify_exports import exported
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("catalog", type=Path)
    parser.add_argument("--arch", choices=("x86", "x64"), required=True)
    parser.add_argument("--modules", type=Path, default=Path(__file__).with_name("modules.txt"))
    parser.add_argument("--compare", type=Path, help="Optional directory of the same binaries for a cross-check")
    args = parser.parse_args()
    profile = Catalog.read(args.catalog, args.arch, args.modules.read_text(encoding="ascii").splitlines())
    counts = Counter(e["state"] for e in profile.modules.values())
    print(args.arch, dict(counts), sum(len(v) for v in profile.exports.values()), "names and ordinals")
    if args.compare:
        for name, entries in profile.exports.items():
            path = args.compare / name
            require(path.is_file() and path.stat().st_size == profile.modules[name]["size"], f"Wrong file: {path}")
            require(entries == exported(path, args.arch), f"Export reader disagreement: {name}")
        print(f"{len(profile.exports)} tables independently checked")
