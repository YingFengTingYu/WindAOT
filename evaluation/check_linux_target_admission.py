#!/usr/bin/env python3
"""Run the Linux target matrix through --check on one trusted IL input.

This is an argument and static-analysis check only. For generated projects,
native compilation and guest execution use check_linux_targets.py separately.
"""
import argparse
import json
from pathlib import Path
import subprocess

from check_linux import digest, require
from check_linux_targets import TARGETS


CANDIDATES = ("x64", *TARGETS)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--runtime-pack", type=Path, help="Use the same locked bundle for the entire matrix")
    parser.add_argument("--target", action="append", choices=CANDIDATES, help="Repeat to test a subset")
    parser.add_argument("--min-os", help="Optional glibc version passed to WindAOT")
    parser.add_argument("--timeout", type=int, default=180)
    args = parser.parse_args()
    tool = args.tool.resolve(strict=True)
    image = args.input.resolve(strict=True)
    args.out.mkdir(parents=True)
    command = ["dotnet", tool] if tool.suffix == ".dll" else [tool]
    flags = ["--invariant-globalization", "true", "--portable-http", "--check"]
    pack = ["--runtime-pack", args.runtime_pack.resolve(strict=True)] if args.runtime_pack else []
    if args.min_os:
        flags.extend(["--min-os", args.min_os])
    before, compiler = digest(image), digest(tool)
    version = subprocess.check_output([*command, "--version"], timeout=args.timeout, text=True).strip()
    results = []
    for target in dict.fromkeys(args.target or CANDIDATES):
        invocation = [*command, image, "--platform", "linux", "--target", target, *flags, *pack, "--report",
                      (args.out / target).resolve()]
        try:
            result = subprocess.run(invocation, capture_output=True, timeout=args.timeout, cwd=args.out,
                                    stdin=subprocess.DEVNULL)
            stdout, stderr, code = result.stdout, result.stderr, result.returncode
            if code and f"Unsupported linux target '{target}'.".encode() in stderr:
                state = "not-admitted"
            elif code == 0 and b"PASS static analysis" in stdout.splitlines():
                state = "analysis-passed"
            else:
                state = "analysis-failed"
        except subprocess.TimeoutExpired as error:
            stdout, stderr, code, state = error.stdout or b"", error.stderr or b"", None, "timeout"
        (args.out / f"{target}.stdout.txt").write_bytes(stdout)
        (args.out / f"{target}.stderr.txt").write_bytes(stderr)
        item = {"target": target, "state": state, "exitCode": code}
        if state == "analysis-passed":
            report = json.loads((args.out / target / "summary.json").read_bytes())
            rid = "linux-" + ("x64" if target == "x64" else TARGETS[target][-1])
            item["runtimePack"] = report["runtimePack"]
            require(item["runtimePack"]["rid"] == rid and report["targetProfile"]["runtimeIdentifier"] == rid,
                    f"Wrong implementation for {rid}")
        results.append(item)
        print(f"{target}: {state}", flush=True)
        require(digest(image) == before and digest(tool) == compiler, "Tool or IL input changed during check")
    report = {"compiler": version, "tool": compiler, "input": before, "flags": flags, "results": results}
    (args.out / "admission.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return int(any(item["state"] != "analysis-passed" for item in results))


if __name__ == "__main__":
    raise SystemExit(main())
