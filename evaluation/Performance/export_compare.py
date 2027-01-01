"""Compare compiler changes that should leave a directory export byte-identical."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import re
from tempfile import TemporaryDirectory
from time import perf_counter_ns

from measure import digest
from process_metrics import run_process


def compiler_hashes(tool):
    # The CLI itself can be byte-identical after implementation changes
    # in the decoder, graph walker or emitter.
    return {file.name: digest(file) for file in sorted(tool.resolve().parent.glob("*.dll"))}


def check_output(project):
    # Versions differ in windaot.json. Compare its remaining fields and
    # independently check the project manifest, including the runtime files.
    metadata = json.loads((project / "windaot.json").read_bytes())
    version = metadata.pop("version")
    manifest = (project / "SHA256SUMS").read_text(encoding="utf8").splitlines()
    names = []
    output = sha256(json.dumps(metadata, sort_keys=True).encode())
    for line in manifest:
        expected, name = line.split("  ", 1)
        path = (project / name).resolve()
        if not path.is_relative_to(project) or digest(path) != expected:
            raise ValueError(f"Invalid output or checksum for {name}")
        names.append(name)
        if name != "windaot.json":
            output.update((line + "\n").encode())
    actual = {p.relative_to(project).as_posix() for p in project.rglob("*") if p.is_file()}
    if set(names) != actual - {"SHA256SUMS"} or len(set(names)) != len(names):
        raise ValueError("Unexpected or missing files in project manifest")
    return version, metadata, output.hexdigest(), len(names)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("il", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("tools", type=Path, nargs="+")
    parser.add_argument("--rounds", type=int, default=6)
    parser.add_argument("--allocations", type=Path, metavar="CompilerAllocations.dll",
                        help="Observe total managed bytes in each CLI process at exit")
    args = parser.parse_args()
    names = [tool.resolve().parent.name for tool in args.tools]
    if args.rounds < 1 or len(set(x.casefold() for x in names)) != len(names):
        parser.error("Use a positive round count and distinct tool directories")
    args.out = args.out.resolve()
    args.out.mkdir(parents=True)
    data = dict(input=digest(args.il), tools={k: digest(t) for k, t in zip(names, args.tools)}, samples=[])
    data["compiler_files"] = {k: compiler_hashes(t) for k, t in zip(names, args.tools)}
    env = dict(os.environ, DN2CPP_TIME="1")
    if args.allocations:
        hook = args.allocations.resolve(strict=True)
        if not hook.is_file() or hook.name != "CompilerAllocations.dll":
            parser.error("Expected the CompilerAllocations.dll from the performance project")
        env["DOTNET_STARTUP_HOOKS"] = str(hook)
        data["observer"] = digest(hook)
    n = len(names)
    for r in range(args.rounds):
        # Rotate each variant through every position, then reverse the order.
        order = [(i + r) % n for i in range(n)]
        if n > 2 and (r // n) % 2:
            order.reverse()
        for index in order:
            name, tool = names[index], args.tools[index]
            with TemporaryDirectory(dir=args.out) as folder:
                project = Path(folder) / "project"
                start = perf_counter_ns()
                proc, peak = run_process(["dotnet", tool, args.il, "--platform", "windows", "--target", "x64",
                                          "-o", project], env=env, timeout=1800)
                elapsed = (perf_counter_ns() - start) / 1e6
                log = proc.stdout + proc.stderr
                (args.out / f"{r+1}-{name}.log").write_text(log, encoding="utf8")
                proc.check_returncode()
                timings = re.findall(r"dn2cpp-time: ([\w-]+) (\d+) ms total (\d+) ms heap (\d+) MB", log)
                stages = {stage: int(ms) for stage, ms, _, _ in timings}
                counters, = re.findall(r"ILDiet: counters ([^\n]+)", log)
                version, meta, checksum, count = check_output(project)
                if (not {"ildiet", "emit-typeinfos", "write-files"} <= stages.keys()
                        or meta["assemblies"][0]["Sha256"].lower() != data["input"]
                        or meta["runtimePack"]["origin"] != "source" or meta["runtimePack"]["rid"] != "win-x64"
                        or not meta["ilDiet"] or digest(args.il) != data["input"]
                        or digest(tool) != data["tools"][name] or compiler_hashes(tool) != data["compiler_files"][name]
                        or counters != data.setdefault("counters", counters)
                        or checksum != data.setdefault("output", checksum) or count != data.setdefault("files", count)):
                    raise ValueError(f"Changed compiler inputs, graph counters or generated files in {r+1}-{name}")
                total = int(timings[-1][2])
                data["samples"].append(dict(round=r+1, tool=name, version=version, wall_ms=round(elapsed, 2),
                                            transpile_ms=total, stages_ms=stages, peak_bytes=peak))
                if args.allocations:
                    allocated, = re.findall(r"^windperf-compiler-allocated: (\d+)$", log, flags=re.MULTILINE)
                    if int(allocated) <= 0 or digest(hook) != data["observer"]:
                        raise ValueError("Invalid compiler allocation sample")
                    data["samples"][-1]["allocated_bytes"] = int(allocated)
                (args.out / "exports.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf8")
                print(r+1, name, round(elapsed), total, stages["ildiet"], stages["emit-typeinfos"], peak, flush=True)


if __name__ == "__main__":
    main()
