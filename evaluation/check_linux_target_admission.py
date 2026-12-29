#!/usr/bin/env python3
"""Report Linux target argument admission independently of compilation/runtime proof.

Run with a trusted, small, framework-dependent IL probe and the actual WindAOT
compiler. Unsupported targets are recorded, not counted as successful exports.
The result is intentionally separate from check_linux_targets.py's ELF and QEMU
checks. A failed conversion is never equated with an unsupported argument.
"""
import argparse
import json
from pathlib import Path
import subprocess


CANDIDATES = (
    "x86", "x64", "arm32", "armv5", "armv6", "armv7", "arm64",
    "riscv32", "riscv64", "loongarch32", "loongarch64", "mips32",
    "mips32le", "mips64", "mips64le", "s390x", "ppc32", "ppc64",
    "ppc64le", "sparc64", "sh4",
)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--target", action="append", help="Repeat to test a subset")
    parser.add_argument("--timeout", type=int, default=180)
    args = parser.parse_args()
    tool = args.tool.resolve(strict=True)
    image = args.input.resolve(strict=True)
    args.out.mkdir(parents=True, exist_ok=False)
    command = ["dotnet", str(tool)] if tool.suffix == ".dll" else [str(tool)]
    version = subprocess.run(command + ["--version"], check=True, text=True,
                             capture_output=True, timeout=args.timeout).stdout.strip()
    results = []
    for target in dict.fromkeys(args.target or CANDIDATES):
        if target not in CANDIDATES:
            parser.error(f"Unknown candidate {target}")
        invocation = command + [str(image), "--platform", "linux", "--target", target,
                                "--invariant-globalization", "true", "--portable-http", "--check"]
        try:
            result = subprocess.run(invocation, capture_output=True, text=True, timeout=args.timeout)
            if f"Unsupported linux target '{target}'." in result.stderr and result.returncode != 0:
                state = "not-admitted"
            elif result.returncode == 0 and "PASS static analysis" in result.stdout:
                state = "analysis-passed"
            else:
                state = "analysis-failed"
            (args.out / f"{target}.stdout.txt").write_text(result.stdout, encoding="utf-8")
            (args.out / f"{target}.stderr.txt").write_text(result.stderr, encoding="utf-8")
            item = {"target": target, "state": state, "exitCode": result.returncode}
        except subprocess.TimeoutExpired:
            item = {"target": target, "state": "timeout", "exitCode": None}
        results.append(item)
        print(f"{target}: {item['state']}", flush=True)
    (args.out / "admission.json").write_text(json.dumps({"compiler": version, "results": results}, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
