"""Time clean CoreCLR builds and SDK NativeAOT publishes against a frozen input."""
import argparse
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from time import perf_counter

from measure import digest


def measure(project, properties, key, folder, log, inputs):
    name = project.stem
    managed = key == "coreclr"
    verb = "build" if managed else "publish"
    out = folder / "out"
    artifacts = folder / "obj"
    options = (["--self-contained", "false", "-p:UseAppHost=false"] if managed else [
        "--self-contained", "true", "-p:PublishAot=true", "-p:IlcInstructionSet=x86-64-v2",
        "-p:IlcGenerateMapFile=true"])
    command = ["dotnet", verb, project, "-c", "Release", "-r", "win-x64", "--artifacts-path", artifacts,
               "-p:RuntimeFrameworkVersion=11.0.1", *properties, *options, "-o", out]
    with log.open("wb") as stream:
        start = perf_counter()
        subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT, check=True, timeout=1800)
        seconds = round(perf_counter() - start, 4)

    if managed:
        files = list(out.glob("*.dll"))
        size = sum(f.stat().st_size for f in files)
    else:
        rsp = artifacts / "obj" / name / "release_win-x64/native" / f"{name}.ilc.rsp"
        lines = rsp.read_text(encoding="utf-8-sig").splitlines()
        if not {"-O", "--instruction-set:x86-64-v2", "--targetarch:x64", "--targetos:win"} <= set(lines):
            raise ValueError("Unexpected NativeAOT options")
        files = [Path(lines[0].strip('"'))]
        files.extend(Path(line[3:].strip('"')) for line in lines if line.startswith("-r:")
                     and Path(line[3:].strip('"')).name in inputs)
        size = (out / f"{name}.exe").stat().st_size
    # ILC also lists its entry DLL as a reference. Require every occurrence
    # to match, and every frozen assembly to occur.
    if {p.name for p in files} != inputs.keys() or any(digest(p) != inputs[p.name] for p in files):
        raise ValueError("Managed inputs differ from the frozen IL")
    return dict(engine=key, seconds=seconds, output_bytes=size)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("frozen", type=Path, help="The frozen/ directory produced by Build.ps1")
    parser.add_argument("out", type=Path)
    parser.add_argument("--rounds", type=int, default=4)
    parser.add_argument("--public-inputs", type=Path)
    parser.add_argument("--checks-dir", type=Path)
    parser.add_argument("--game-dir", type=Path)
    parser.add_argument("--simulation-root", type=Path)
    args = parser.parse_args()
    if (args.rounds < 1 or bool(args.game_dir) != bool(args.checks_dir)
            or sum(bool(x) for x in [args.game_dir, args.public_inputs, args.simulation_root]) > 1):
        parser.error("Use positive rounds and choose one input set")
    root = Path(__file__).resolve().parent
    project = root / ("Flipside/Flipside.Checks.csproj" if args.game_dir else "WindPerf.csproj")
    props = []
    if args.game_dir:
        props = [f"-p:GameDir={args.game_dir.resolve()}", f"-p:ChecksDir={args.checks_dir.resolve()}"]
    elif args.public_inputs:
        props = [f"-p:PublicInputs={args.public_inputs.resolve()}"]
    elif args.simulation_root:
        props = [f"-p:SimulationChecks={args.simulation_root.resolve() / 'tests/MoleWorld.Simulation.Tests'}",
                 f"-p:SimulationLibrary={args.frozen.resolve() / 'MoleWorld.Simulation.dll'}"]
    inputs = {p.name: digest(p) for p in sorted(args.frozen.glob("*.dll"))}
    if project.stem + ".dll" not in inputs:
        parser.error("Point at the frozen directory for the selected suite")
    args.out = args.out.resolve()
    args.out.mkdir(parents=True)
    data = dict(inputs=inputs, sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(), samples=[])
    for i in range(args.rounds):
        for key in ["coreclr", "native"][::1 if i % 2 == 0 else -1]:
            with TemporaryDirectory(dir=args.out) as scratch:
                row = measure(project, props, key, Path(scratch), args.out / f"{i+1}-{key}.log", inputs)
            data["samples"].append(dict(round=i+1, **row))
            (args.out / "references.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf8")
            print(i+1, row, flush=True)


if __name__ == "__main__":
    main()
