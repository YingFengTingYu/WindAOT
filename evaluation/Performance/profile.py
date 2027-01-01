"""Reduce a VS CPU Usage session to a histogram for the measured executable only."""
import argparse
from bisect import bisect_right
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess


def link_map(path):
    table = path.read_text(errors="replace")
    base = int(re.search("Preferred load address is ([A-Fa-f0-9]+)", table)[1], 16)
    symbols = {}
    for name, address in re.findall(r"^ 0001:[0-9a-fA-F]{8}\s+(\S+)\s+([0-9a-fA-F]{16}) f\s+", table, re.M):
        plain = re.sub(r"_m\d+$", "", name.split("@@")[0].lstrip("?"))
        symbols.setdefault(int(address, 16) - base, plain)
    if not symbols:
        raise ValueError("No executable addresses in the MSVC link map.")
    return sorted(symbols), symbols, base


def histogram(stream, pid, image):
    filename = image.name.encode("ascii")
    tag = re.compile(re.escape(filename) + rb"\s*\(\s*" + str(pid).encode() + rb"\s*\)")
    samples = Counter()
    base = end = 0
    for raw in stream:
        if filename not in raw:
            continue
        row = raw.split(b",", 9)
        if len(row) < 6 or not tag.fullmatch(row[2].strip()):
            continue
        event = row[0].strip()
        if (event in (b"I-DCStart", b"I-Start") and len(row) > 8
                and row[8].strip().lower().endswith(b'\\' + filename.lower() + b'"')):
            base, end = int(row[3], 16), int(row[4], 16)
        if event == b"SampledProfile":
            samples[int(row[4], 16)] += 1
    if not samples or end <= base:
        raise ValueError("No matching samples or image load event.")
    offsets, names, preferred = link_map(image.parent.parent / "program.map")
    functions, instructions = Counter(), Counter()
    for address, n in samples.items():
        if address < base or address >= end:
            functions["<outside executable>"] += n
            continue
        rva = address - base
        i = bisect_right(offsets, rva) - 1
        if i < 0:
            raise ValueError("Sample precedes the first text symbol.")
        name = names[offsets[i]]
        functions[name] += n
        instructions[f"{name}+{rva-offsets[i]:x} {preferred+rva:016x}"] += n
    return dict(sha256=sha256(image.read_bytes()).hexdigest(), samples=sum(functions.values()),
                symbols=dict(functions.most_common()), addresses=dict(instructions.most_common()))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("pid", type=int)
    parser.add_argument("trace", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--xperf", required=True)
    args = parser.parse_args()
    with subprocess.Popen([args.xperf, "-i", args.trace, "-a", "dumper"], stdout=subprocess.PIPE) as proc:
        data = histogram(proc.stdout, args.pid, args.exe)
        if proc.wait():
            raise RuntimeError("xperf failed")
    args.output.write_text(json.dumps(data, indent=2) + "\n", encoding="utf8")
    print(data["samples"], list(data["symbols"].items())[:6])


if __name__ == "__main__":
    main()
