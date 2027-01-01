"""Compare generated C++ shadow frame names before and after prefix sharing."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re


def names(project):
    prefix = []
    frames = []
    shared = 0
    # Use translation-unit order even when a smaller data section moves
    # the owner table into an earlier file.
    def order(file):
        index = re.search(r"(\d+)$", file.stem)
        return (int(index.group(1)) if index else -1, file.name)

    for path in sorted((project / "generated").glob("generated*.*"), key=order):
        if path.suffix not in (".h", ".cpp"):
            continue
        text = path.read_text(encoding="utf8")
        _, _, row_source = text.partition("extern const Dn2CppTraceSite dn2cpp_shadow_owners[] = {")
        if row_source:
            for line in row_source.split("};", 1)[0].strip().splitlines():
                match = re.fullmatch(r'\s*\{ nullptr, "(.*)", Dn2CppTraceSite::NamePrefix \},', line)
                if not match:
                    raise ValueError(f"Unknown owner initializer in {path}")
                prefix.append(match[1])
        rows = re.findall(r'    Dn2CppShadowFrame __shadowFrame\("((?:\\.|[^"\\])*)"'
                          r'(?:, &dn2cpp_shadow_owners\[(\d+)\]|, &__traceStart)?\);', text)
        if len(rows) != text.count("Dn2CppShadowFrame __shadowFrame("):
            raise ValueError(f"Unknown frame initializer in {path}")
        frames.extend(rows)
    rendered = []
    for label, index in frames:
        shared += bool(index)
        rendered.append(prefix[int(index)] + label if index else label)
    print(project.name, len(prefix), "owners,", shared, "shared,", len(rendered), "frames,",
          len(set(rendered)), "distinct,", sha256(json.dumps(rendered).encode()).hexdigest())
    return rendered, shared


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path)
    args = parser.parse_args()
    original, _ = names(args.before)
    optimized, shared = names(args.after)
    if not original or original != optimized:
        raise ValueError("Missing or changed shadow frame sequence")
    if not shared:
        raise ValueError("No frame used a shared name in the candidate")
