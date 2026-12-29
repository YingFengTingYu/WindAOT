"""Export just the experimental CoreLib probe. This does not build or run native code."""
import argparse
import csv
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "CoreLib"))

from build import INPUTS, NAME, REV, TARGETS, VMR, sha, write_json


def export(args):
    host, tools, source, out = (p.resolve() for p in (args.dotnet_root, args.tool, args.input, args.out))
    if any(out.is_relative_to(p) for p in (host, tools, source, HERE)):
        raise ValueError("Use a separate new output directory")
    abi = args.abi
    cpu, bits, name, number, isa, fp = TARGETS[abi]
    lock = json.loads((source / "experimental.json").read_text(encoding="utf-8"))
    row, = (r for r in lock["targets"] if r["abi"] == abi)
    probe = source / "LegacyAbiProbe.dll"
    core = source / abi / (NAME + ".dll")
    audit = core.with_name("audit.json")
    if (lock["runtime"] != REV or lock["vmr"] != VMR or row["sources"] != INPUTS[bits] or
            sha(probe) != lock["probe"] or sha(core) != row["sha256"] or sha(audit) != row["audit"] or
            "TARGET_" + cpu.upper() not in row["defines"]):
        raise ValueError("Invalid build.py output or wrong target")
    data = json.loads(audit.read_text(encoding="utf-8"))
    meta = data["metadata"]
    if (data["architecture"] != number or data["pointerBytes"] != bits // 8 or not data["littleEndian"] or
            meta["WindAOT.Architecture"] != name or meta["WindAOT.ISA"] != isa or meta["WindAOT.FloatABI"] != fp):
        raise ValueError("ABI audit mismatch")

    dotnet = host / ("dotnet.exe" if os.name == "nt" else "dotnet")
    csc = host / "sdk/11.0.101/Roslyn/bincore/csc.dll"
    ref = host / "packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0"
    profile = HERE.parents[2] / "src/WindAOT.IL/Targets/TargetProfile.cs"
    out.mkdir(parents=True)
    for sub in ("app", "core", "host", "tmp"):
        (out / sub).mkdir()
    shutil.copyfile(probe, out / "app" / probe.name)
    shutil.copyfile(core, out / "core" / core.name)
    tool = out / "host"
    for file in tools.glob("*.dll"):
        if file.name.startswith(("Dn2Cpp.", "Mono.Cecil", "ILDiet.", "ILCompiler.", "WindAOT.")):
            shutil.copyfile(file, tool / file.name)
    tmp = str(out / "tmp")
    env = dict(os.environ, DOTNET_ROOT=str(host), DOTNET_PROCESSOR_COUNT="1", DOTNET_NOLOGO="1",
               DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_CLI_HOME=tmp, DOTNET_CLI_TELEMETRY_OPTOUT="1",
               TMP=tmp, TEMP=tmp, TMPDIR=tmp)
    refs = [f"-r:{p}" for p in sorted(ref.glob("*.dll"))]
    refs += [f"-r:{tool / (n + '.dll')}" for n in ("Dn2Cpp.Transpiler", "WindAOT.IL", "ILDiet.Core", "Mono.Cecil")]
    driver = tool / "ExportProbe.dll"
    subprocess.run([dotnet, csc, "-nologo", "-noconfig", "-nostdlib", "-parallel-", "-nullable:enable",
                    "-langversion:preview", f"-out:{driver}", *refs, profile, HERE / "ExportProbe.cs"],
                   cwd=out, env=env, check=True)
    write_json(driver.with_suffix(".runtimeconfig.json"), {"runtimeOptions": {
        "tfm": "net11.0", "rollForward": "Disable", "framework": {"name": "Microsoft.NETCore.App", "version": "11.0.1"}}})
    subprocess.run([dotnet, driver, abi, str(number), "raw" if args.no_ildiet else "diet"],
                   cwd=out, env=env, check=True)

    generated = out / "generated"
    with (generated / "closure/modules.tsv").open(encoding="utf-8-sig") as stream:
        modules = {m["assembly"]: m["sha256"] for m in csv.DictReader(stream, delimiter="\t")}
    app = probe if args.no_ildiet else next(out.glob("il/g-*/LegacyAbiProbe.dll"))
    expected = {NAME: row["sha256"], "LegacyAbiProbe": sha(app), "Dn2Cpp.Runtime": sha(tool / "Dn2Cpp.Runtime.dll")}
    if modules != expected:
        raise ValueError(f"Unexpected closure {modules}")
    code = "\n".join(p.read_text(encoding="utf-8-sig") for p in generated.glob("*.cpp"))
    if (code.count("dn2cpp_console_writeline_") != 9 or "dn2cpp_interlocked_cmpxchg_i8" not in code or
            "DN2CPP_PROCESS_ARCHITECTURE_ID" not in code or "DN2CPP_BIG_ENDIAN" not in code):
        raise ValueError("Review probe lowering before relying on this result")
    write_json(out / "export.json", dict(probe=lock["probe"], modules=modules,
               transpiler=sha(tool / "Dn2Cpp.Transpiler.dll"), profile=sha(out / "profile.json"),
               generated={p.name: sha(p) for p in sorted(generated.iterdir()) if p.is_file()}))
    print("CoreLib-only export verified. Check target runtime macros before native use.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("dotnet-root", "tool", "input", "out"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--abi", choices=TARGETS, required=True)
    parser.add_argument("--no-ildiet", action="store_true")
    export(parser.parse_args())
