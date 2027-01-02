"""Match desktop PE imports against a matching, offline directory of OS DLLs."""
import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "src/WindAOT/templates/windows"))
from verify_windows import pe_tables
from windows_tools import digest, require


def imported(path, arch):
    data = path.read_bytes()
    pe, directory, _, wide, read, u32, offset, name = pe_tables(data, arch)
    stride = 8 if wide else 4
    flag = 1 << (stride * 8 - 1)
    for kind, index, step in (("direct", 1, 20), ("delay", 13, 32)):
        rva, size = read("II", directory + index * 8)
        if not rva and not size:
            continue
        start = offset(rva, size)
        for pos in range(start, start + size - step + 1, step):
            if not any(data[pos:pos + step]):
                break
            adjust = 0
            if kind == "direct":
                module = name(u32(pos + 12))
                table = u32(pos) or u32(pos + 16)
            else:
                attributes = u32(pos)
                require(attributes == 1 or (not wide and attributes == 0), "Unknown delay descriptor")
                if not attributes:
                    adjust = u32(pe + 52)  # pre-VC7 x86 delay descriptors use VAs
                module = name(u32(pos + 4) - adjust)
                table = u32(pos + 16) - adjust
            for i in range(65536):
                value, = read("Q" if wide else "I", offset(table + i * stride, stride))
                if not value:
                    break
                if value & flag:
                    require(value & ~65535 == flag, "Invalid import ordinal")
                    entry = "#" + str(value & 65535)
                else:
                    entry = name(value - adjust + 2)
                yield kind, module.lower(), entry
            else:
                raise ValueError("Unterminated import table")
            require(i, "Empty import table")
        else:
            raise ValueError("Unterminated import descriptor list")


def exported(path, arch):
    _, directory, flags, _, read, u32, offset, name = pe_tables(path.read_bytes(), arch)
    require(flags & 0x2000, f"Expected a DLL: {path}")
    rva, size = read("II", directory)
    if not rva and not size:
        return {}
    base, count, named, functions, names, ordinals = read("6I", offset(rva, 40) + 16)
    table = offset(functions, count * 4)
    result = {}
    for index in range(count):
        target = u32(table + index * 4)
        if target:  # holes in the export address table do not resolve
            result["#" + str(base + index)] = name(target) if rva <= target < rva + size else None
    if named:
        strings, indices = offset(names, named * 4), offset(ordinals, named * 2)
        for i in range(named):
            index, = read("H", indices + i * 2)
            ordinal = "#" + str(base + index)
            require(ordinal in result, f"Missing named export slot in {path}")
            result[name(u32(strings + i * 4))] = result[ordinal]
    return result


def resolve(module, entry, lookup, aliases=None, forward_hosts=None):
    chain = []
    while True:
        key = module + "!" + entry
        if key in chain:
            return "cycle", [*chain, key]
        chain.append(key)
        if aliases and module in aliases:
            module = aliases[module]
            continue
        exports = lookup(module)
        if exports is None:
            return "no-reference", chain
        if entry not in exports:
            return "missing", chain
        forward = exports[entry]
        if forward is None:
            return "present", chain
        target, dot, entry = forward.partition(".")
        require(target and dot and entry, f"Invalid forwarder {forward}")
        module = target.lower() + ".dll"
        if forward_hosts and key in forward_hosts:
            # A guest may redirect this edge differently from a standalone
            # load of the contract. Preserve the logical hop as evidence.
            chain.append(module + "!" + entry)
            module = forward_hosts[key]


def audit(arch, references, images):
    # Only read named input files. Never load a DLL, search PATH or fall back
    # to the host System32 (which could silently validate a newer export).
    paths, hashes, cache = {}, {}, {}
    for root in references:
        require(root.is_dir(), f"Missing reference directory: {root}")
        for path in root.iterdir():
            if path.is_file() and path.suffix.lower() == ".dll":
                key = path.name.lower()
                require(key not in paths, f"Ambiguous reference DLL: {key}")
                paths[key] = path

    def lookup(module):
        if module not in paths:
            return None
        if module not in cache:
            hashes[module] = digest(paths[module])
            cache[module] = exported(paths[module], arch)
        return cache[module]

    results, symbols = [], {}
    for path in images:
        records = {"direct": [], "delay": []}
        for kind, module, entry in imported(path, arch):
            key = module + "!" + entry
            if key not in symbols:
                status, chain = resolve(module, entry, lookup)
                symbols[key] = {"status": status, "chain": chain}
            records[kind].append(key)
        results.append({"image": path.name, "sha256": digest(path), **records})
    require(results and symbols, "No image imports to check")
    return {"arch": arch, "references": hashes, "symbols": symbols, "images": results}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reference", required=True, action="append", type=Path)
    parser.add_argument("--arch", required=True, choices=("x86", "x64", "arm32", "arm64"))
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("images", nargs="+", type=Path)
    args = parser.parse_args()
    report = audit(args.arch, args.reference, args.images)
    args.out.write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    unresolved = {key: value for key, value in report["symbols"].items() if value["status"] != "present"}
    print(f"{len(report['images'])} images, {len(report['symbols'])} distinct imports, {len(unresolved)} unresolved")
    for value in unresolved.values():
        print(value["status"], " -> ".join(value["chain"]))
    raise SystemExit(int(bool(unresolved)))
