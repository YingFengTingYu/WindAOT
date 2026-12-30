"""Assemble or independently recheck private Android Mono IL directories, offline."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "CoreLib"))
from build import INPUTS, NAME, PACK_TARGETS, REV, TARGETS, VMR, sha
sys.path.insert(0, str(HERE.parent / "Numerics"))
import numerics

VERSION = "11.0.1"
CORE = NAME + ".dll"
MANIFEST = "windaot-pack.json"
NUMERICS = numerics.NAME + ".dll"
EXCLUDED = ["System.Runtime.InteropServices.JavaScript.dll", NUMERICS]
# SHA-256 over (UTF-8 file name + NUL + raw SHA-256) in ordinal file name order.
# Each control includes all 180 lib DLLs and the native directory's managed CoreLib.
CONTROLS = {
    "android-arm": "efd63eff184a91981bffd4ccb21990883d0542a267881d821ba8951b91a6d365",
    "android-arm64": "5c486fb2f4166dcd1dd2219bf4500543301d10c448f44f0ab8234d76fdb2f00e",
    "android-x86": "e40cff0c1d100824ef7c5fb9c033ac5796ffa8a7f3c8677982676b403f3cebb9",
    "android-x64": "044915512256ce2f5c4f0a3d510820f6175caa1e022ee1cf8e67d71813c1fe2b",
}
DONOR = "android-arm"  # Only after agreement of all four controls. Keep the original PE intact.


def encode(data):
    return (json.dumps(data, indent=2, sort_keys=True) + "\n").encode("utf-8")


def read(path):
    return json.loads(path.read_bytes())


def tools(host, source, tmp):
    dotnet = host / ("dotnet.exe" if os.name == "nt" else "dotnet")
    env = dict(os.environ, DOTNET_ROOT=str(host), DOTNET_PROCESSOR_COUNT="1", DOTNET_NOLOGO="1",
               DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_CLI_HOME=str(tmp), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               TMP=str(tmp), TEMP=str(tmp), TMPDIR=str(tmp))

    def run(*args):
        return subprocess.check_output([dotnet, *args], cwd=tmp, env=env, stderr=subprocess.STDOUT)

    # Recompile the same CoreLib audit, using the pinned ILLink dependency from its build.
    cecil = tmp / "Mono.Cecil.dll"
    shutil.copyfile(source / "tools" / cecil.name, cecil)
    if sha(cecil) != "424817707aeb05e07bd9291218ea1969562c759d0213dcbac29af860c1a718f2":
        raise ValueError("Expected Mono.Cecil from Microsoft.NET.ILLink.Tasks 11.0.1")
    compiler = host / "sdk/11.0.101/Roslyn/bincore/csc.dll"
    refs = sorted((host / "packs/Microsoft.NETCore.App.Ref" / VERSION / "ref/net11.0").glob("*.dll"))
    for src in (HERE / "Inspect.cs", HERE.parent / "CoreLib/CoreLibTools.cs", HERE.parent / "Numerics/NumericsTools.cs"):
        rsp = tmp / "compile.rsp"
        rsp.write_text("".join(f'-r:"{dll}"\n' for dll in [*refs, cecil]), encoding="utf-8")
        run(compiler, "-nologo", "-noconfig", "-nostdlib", "-parallel-", "-nullable:enable",
            "-out:" + src.stem + ".dll", "@" + str(rsp), src)
        (tmp / (src.stem + ".runtimeconfig.json")).write_bytes(encode({"runtimeOptions": {
            "tfm": "net11.0", "rollForward": "Disable", "framework": {
                "name": "Microsoft.NETCore.App", "version": VERSION}}}))
    return run


def classify(rows):
    controls = {}
    for rid, expected in CONTROLS.items():
        table = {row["name"]: row for row in rows[rid]}
        digest = hashlib.sha256()
        for name, row in sorted(table.items()):
            digest.update(name.encode() + b"\0" + bytes.fromhex(row["sha256"]))
        if len(table) != 181 or len(rows[rid]) != 181 or digest.hexdigest() != expected:
            raise ValueError(f"Wrong Mono implementation set or version for {rid}")
        if controls and table.keys() != controls[DONOR].keys():
            raise ValueError(f"Different DLL names for {rid}")
        controls[rid] = table

    common, differences = {}, {}
    for name, row in sorted(controls[DONOR].items()):
        unequal = [key for key in ("metadata", "il", "resources", "fieldData")
                   if len({table[name][key] for table in controls.values()}) != 1]
        if unequal:
            differences[name] = unequal
        else:
            common[name] = row
    if set(differences) != {CORE, *EXCLUDED} or len(common) != 178:
        raise ValueError(f"Review changes in Android Mono IL before packing: {differences}")
    return common, differences


def inspect(packs, run):
    roots = {}
    for rid in CONTROLS:
        base = packs / ("Microsoft.NETCore.App.Runtime.Mono." + rid) / VERSION
        if (base / "Microsoft.NETCore.App.versions.txt").read_text().splitlines() != [VMR, VERSION]:
            raise ValueError(f"Wrong Mono revision for {rid}")
        roots[rid] = base / "runtimes" / rid
    rows = json.loads(run("Inspect.dll", *roots.values()))
    common, differences = classify(rows)
    interop = [n for n, r in common.items() if r["imports"] or r["internalCalls"]]
    missing = {}
    for name, row in common.items():
        for ref in row["references"]:
            if ref != CORE and ref not in common:
                missing.setdefault(ref, []).append(name)
    print(f"{len(common)} common DLLs, {len(interop)} with direct interop. Differences: {differences}")
    print("Missing AssemblyRefs (referrer counts):", {k: len(v) for k, v in missing.items()})
    return roots[DONOR] / "lib/net11.0", dict(controls=rows, differences=differences,
            common=list(common), directInterop=interop, unresolvedReferences=missing), {
                n: r["sha256"] for n, r in common.items()}


def manifest(source, abi, common, run, tmp):
    cpu, bits, name, number, isa, fp = PACK_TARGETS[abi]
    rid = "windaot-experimental-android-" + abi
    lock = read(source / "experimental.json")
    row, = (r for r in lock["targets"] if r["abi"] == abi)
    core = source / abi / CORE
    audit = source / abi / "audit.json"
    if (lock["runtime"] != REV or lock["vmr"] != VMR or lock["delaySigned"] is not True or
            row["sources"] != INPUTS[bits] or sha(core) != row["sha256"] or sha(audit) != row["audit"] or
            "TARGET_" + cpu.upper() not in row["defines"]):
        raise ValueError(f"CoreLib build or hash mismatch for {abi}")
    if abi == "riscv64" and (row["patch"] is not None or "BIGENDIAN" in row["defines"] or
            {s for s in row["defines"] if s.startswith("TARGET_")} !=
            {"TARGET_ANDROID", "TARGET_UNIX", "TARGET_LINUX", "TARGET_64BIT", "TARGET_RISCV64"}):
        raise ValueError("Expected upstream RISC-V CoreLib without a historical overlay")
    run("CoreLibTools.dll", "audit", core, abi, str(number), str(bits // 8))
    data = read(tmp / "audit.json")
    meta = data["metadata"]
    if (data != read(audit) or meta["WindAOT.Architecture"] != name or
            meta["WindAOT.ArchitectureCode"] != str(number) or meta["WindAOT.ISA"] != isa or
            meta["WindAOT.FloatABI"] != fp or meta["WindAOT.RuntimeCommit"] != REV or
            meta["WindAOT.VmrCommit"] != VMR):
        raise ValueError(f"CoreLib target metadata mismatch for {abi}")
    return dict(schemaVersion=1, version=VERSION, targetOS="android", abi=abi, runtimeIdentifier=rid,
                pointerBits=bits, byteOrder="little", architectureCode=number, isa=isa, floatAbi=fp,
                runtimeCommit=REV, vmrCommit=VMR, coreLibDelaySigned=True, commonSource=DONOR,
                controls=CONTROLS, excluded=EXCLUDED, files={**common, CORE: row["sha256"]})


def include_numerics(expected, source, candidate, packs, run):
    abi = expected["abi"]
    core = source / abi / CORE
    digest = expected["files"][CORE]
    lock = read(candidate / "numerics.json")
    row, = (r for r in lock["targets"] if r["abi"] == abi)
    dll = candidate / abi / NUMERICS
    audit = candidate / abi / "audit.json"
    if (lock["runtime"] != REV or lock["vmr"] != VMR or lock["delaySigned"] is not True or
            lock["sources"] != numerics.INPUTS or lock["controls"] != numerics.CONTROLS or
            row["core"] != digest or row["sha256"] != sha(dll) or row["audit"] != sha(audit) or
            any(row[k] != v for k, v in expected.items() if k not in ("files", "commonSource", "controls", "excluded"))):
        raise ValueError(f"Numerics build or CoreLib mismatch for {abi}")
    control = packs / "Microsoft.NETCore.App.Runtime.Mono.android-x86" / VERSION / "runtimes/android-x86/lib/net11.0" / NUMERICS
    # This is the only control with the MONO conversion path. Verify the
    # candidate against it again, including references to the selected CoreLib.
    if (sha(control) != numerics.CONTROLS["android-x86"] or
            json.loads(run("NumericsTools.dll", "audit", control, core, dll, digest)) != read(audit)):
        raise ValueError(f"Numerics audit mismatch for {abi}")
    expected.update(schemaVersion=2, numericsDelaySigned=True, excluded=[n for n in EXCLUDED if n != NUMERICS])
    expected["files"][NUMERICS] = row["sha256"]
    return dll


def verify(folder, expected):
    mismatch = {p.name for p in folder.iterdir()} ^ {*expected["files"], MANIFEST}
    if mismatch:
        raise ValueError(f"Unexpected or missing entries in {folder}: {sorted(mismatch)}")
    if (folder / MANIFEST).read_bytes() != encode(expected):
        raise ValueError(f"Manifest does not match the verified inputs for {expected['abi']}")
    for name, digest in expected["files"].items():
        path = folder / name
        if not path.is_file() or path.is_symlink() or sha(path) != digest:
            raise ValueError(f"File mismatch: {path}")


def process(args):
    host, source, out = (p.resolve() for p in (args.dotnet_root, args.input, args.out))
    packs = (args.packs or host / "packs").resolve()
    candidate = args.numerics.resolve() if args.numerics else None
    if any(out.is_relative_to(p) for p in (host, source, packs, HERE, candidate) if p):
        raise ValueError("Use an output directory outside all inputs")
    building = args.action == "build"
    if building and out.exists():
        raise FileExistsError(f"Use a fresh output directory: {out}")
    if building:
        out.parent.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=out.parent, prefix="pack-") as work:
        tmp = Path(work)
        run = tools(host, source, tmp)
        donor, proof, common = inspect(packs, run)
        result = tmp / "result" if building else out
        if building:
            result.mkdir()
            (result / "comparison.json").write_bytes(encode(proof))
        elif read(result / "comparison.json") != proof:
            raise ValueError("Comparison report differs from the current controls")
        for abi in args.abi:
            expected = manifest(source, abi, common, run, tmp)
            if candidate:
                dll = include_numerics(expected, source, candidate, packs, run)
            folder = result / abi / "framework"
            if building:
                folder.mkdir(parents=True)
                for name in common:
                    shutil.copyfile(donor / name, folder / name)
                shutil.copyfile(source / abi / CORE, folder / CORE)
                if candidate:
                    shutil.copyfile(dll, folder / NUMERICS)
                (folder / MANIFEST).write_bytes(encode(expected))
            for notice in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
                copy = folder.parent / notice
                if building:
                    shutil.copyfile(source / notice, copy)
                if sha(copy) != sha(source / notice):
                    raise ValueError(f"Notice mismatch: {notice}")
            verify(folder, expected)
            print(abi, len(expected["files"]), "files verified. Manifest SHA256:", sha(folder / MANIFEST))
        if building:
            result.rename(out)


def paths(parser):
    for option in ("dotnet-root", "input", "out"):
        parser.add_argument("--" + option, type=Path, required=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("build", "verify"))
    paths(parser)
    parser.add_argument("--packs", type=Path, help="Mono workload pack root (default DOTNET_ROOT/packs)")
    parser.add_argument("--numerics", type=Path, help="Add re-audited private Numerics outputs (schema 2)")
    parser.add_argument("--abi", nargs="+", choices=PACK_TARGETS, default=list(TARGETS))
    try:
        process(parser.parse_args())
    except subprocess.CalledProcessError as ex:
        sys.exit(ex.output.decode(errors="replace").strip() or f"Tool failed with exit code {ex.returncode}")
    except (OSError, KeyError, ValueError) as ex:
        sys.exit(str(ex))
