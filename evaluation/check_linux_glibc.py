#!/usr/bin/env python3
"""Check direct GLIBC version requirements without loading or running a Linux ELF.

Example: python3 evaluation/check_linux_glibc.py ./windaot --target x64 --max-glibc 2.28 --out abi.json
The ceiling includes weak symbols and version needs with no matching symbol.
Unrecognized GLIBC tags fail the check. Transitive libraries, dlopen and kernel requirements
need separate checks. Use Python 3.11 or newer and GNU readelf on the inspection host.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys

from check_linux_package import digest, require
from check_linux_targets import TARGETS


ARCH = {name: spec[:3] for name, spec in TARGETS.items()}
ARCH["x64"] = (64, "little", 62)
VERSION = re.compile(r"[0-9]+\.[0-9]+(?:\.[0-9]+)?")


def version_key(text):
    if not VERSION.fullmatch(text):
        raise ValueError(f"Expected a numeric glibc version such as 2.17, got {text!r}")
    major, minor, *patch = map(int, text.split("."))
    return major, minor, patch[0] if patch else 0


def table(text, title):
    blocks = [s for s in text.strip().split("\n\n") if s.startswith(title)]
    require(len(blocks) == 1, f"Expected exactly one {title}")
    lines = blocks[0].splitlines()
    count = re.search(r" contains ([0-9]+) entr(?:y|ies):$", lines[0])
    require(count and len(lines) >= 2, f"Malformed {title}")
    return int(count[1]), lines[2:]  # Skip title and address or column header.


def requirements(text):
    needed = re.findall(r"\(NEEDED\)\s+Shared library: \[(.+?)\]", text)
    require(needed and len(needed) == text.count("(NEEDED)"), "Missing or malformed DT_NEEDED")
    count, rows = table(text, "Version needs section '.gnu.version_r'")
    require(re.findall(r"\(VERNEEDNUM\)\s+([0-9]+)", text) == [str(count)], "Bad DT_VERNEEDNUM")
    # A version name may occur in several libraries. Match version indices, not just names.
    needs = {}
    library = None
    pending = 0
    for row in rows:
        entry = re.fullmatch(r"\s*(?:0x)?[0-9a-fA-F]+:\s+Version: 1\s+File: (.+?)\s+Cnt: ([0-9]+)", row)
        if entry:
            require(not pending and entry[1] in needed and int(entry[2]), f"Unexpected version provider: {row}")
            library, pending = entry[1], int(entry[2])
            count -= 1
            continue
        item = re.fullmatch(r"\s*(?:0x)?[0-9a-fA-F]+:\s+Name: (\S+)\s+Flags: (.+?)\s+Version: ([0-9]+)", row)
        require(item and pending, f"Malformed version need: {row}")
        index = int(item[3])
        require(index > 1 and index not in needs, f"Invalid version index {index}")
        needs[index] = dict(index=index, library=library, version=item[1], flags=item[2], symbols=[])
        pending -= 1
    require(count == pending == 0, "Incomplete .gnu.version_r")
    size, symbols = table(text, "Symbol table '.dynsym'")
    require(len(symbols) == size, "Incomplete dynamic symbol table")
    for number, row in enumerate(symbols):
        fields = row.split()
        require(len(fields) >= 7 and fields[0] == f"{number}:", f"Bad dynamic symbol: {row}")
        if "@GLIBC_" not in row:
            continue
        # GNU readelf appends the provider index to imports. Exports and
        # .gnu.version_d definitions are not requirements of this image.
        symbol = re.search(r"\s([^@\s]+)@(GLIBC_\S+)\s+\(([0-9]+)\)$", row)
        if not symbol and "UND" not in fields:
            continue
        require(symbol, f"Missing version index: {row}")
        need = needs.get(int(symbol[3]))
        require(need and need["version"] == symbol[2], f"Inconsistent version for {symbol[1]}")
        need["symbols"].append(dict(name=symbol[1], binding=fields[4]))
    glibc = [v for v in needs.values() if v["version"].startswith("GLIBC_")]
    require(glibc, "No GLIBC version needs found")
    return needed, glibc


def inspect_elf(image, target=None, max_glibc=None):
    limit = version_key(max_glibc) if max_glibc is not None else None
    image = image.resolve(strict=True)
    require(image.is_file(), f"Expected a regular file: {image}")
    with image.open("rb") as stream:
        header = stream.read(20)
    require(len(header) == 20 and header[:4] == b"\x7fELF" and header[4] in (1, 2)
            and header[5] in (1, 2) and header[6] == 1, f"Not a supported ELF: {image}")
    order = "little" if header[5] == 1 else "big"
    bits = header[4] * 32
    machine = int.from_bytes(header[18:20], order)
    require(int.from_bytes(header[16:18], order) in (2, 3), "Expected an executable or shared object")
    actual = next((k for k, v in ARCH.items() if v == (bits, order, machine)), None)
    require(actual, f"Unsupported ELF machine {machine} ({bits}-bit {order}-endian)")
    sha = digest(image)
    proc = subprocess.run(["readelf", "-W", "-d", "--dyn-syms", "-V", "--", image],
                          env={**os.environ, "LC_ALL": "C"}, capture_output=True, timeout=60,
                          stdin=subprocess.DEVNULL, encoding="utf-8")
    require(proc.returncode == 0 and not proc.stderr, f"readelf exit {proc.returncode}: {proc.stderr.strip()}")
    require(digest(image) == sha, "ELF changed during inspection")
    needed, glibc = requirements(proc.stdout)
    errors = []
    if target and target != actual:
        errors.append(f"Expected {target}, found {actual}")
    versions = []
    # A requirement like GLIBC_ABI_DT_RELR may have no corresponding
    # symbol. Never guess a numeric threshold for a non-numeric tag.
    for row in glibc:
        suffix = row["version"][len("GLIBC_"):]
        row["exceedsLimit"] = None
        if not VERSION.fullmatch(suffix):
            errors.append(f"Non-numeric GLIBC requirement {row['version']} from {row['library']}")
            continue
        versions.append(suffix)
        if limit:
            row["exceedsLimit"] = version_key(suffix) > limit
        if row["exceedsLimit"]:
            names = ", ".join(sym["name"] for sym in row["symbols"]) or "version need only"
            errors.append(f"{row['library']} {row['version']} exceeds {max_glibc}: {names}")
    return dict(image=str(image), sha256=sha, target=actual, bits=bits, byteOrder=order, machine=machine,
                needed=needed, glibcNeeds=glibc, highestNumericGlibc=max(versions, key=version_key, default=None),
                maxGlibc=max_glibc, errors=errors, passed=not errors)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image", type=Path)
    parser.add_argument("--target", choices=ARCH)
    parser.add_argument("--max-glibc", help="Inclusive numeric ceiling, e.g. 2.17 or 2.28")
    parser.add_argument("--out", type=Path, help="New JSON file (default stdout)")
    args = parser.parse_args(argv)
    try:
        report = inspect_elf(args.image, args.target, args.max_glibc)
        status = 0 if report["passed"] else 1
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError) as exc:
        report = dict(image=str(args.image), passed=False, errors=[str(exc)])
        status = 2
    data = json.dumps(report, indent=2) + "\n"
    if args.out:
        try:
            with args.out.open("x", encoding="utf-8") as output:
                output.write(data)
        except OSError as exc:
            parser.error(str(exc))
    else:
        sys.stdout.write(data)
    for reason in report["errors"]:
        print(reason, file=sys.stderr)
    return status


if __name__ == "__main__":
    sys.exit(main())
